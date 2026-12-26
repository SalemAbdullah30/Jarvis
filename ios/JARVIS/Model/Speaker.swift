import AVFoundation
import Observation

/// Reads his answers out on this iPhone: in Jarvis's own voice, made on Server 2, or in iOS's voice for Arabic and when the server's isn't there.
@MainActor @Observable
final class Speaker: NSObject, AVAudioPlayerDelegate, AVSpeechSynthesizerDelegate {
    private(set) var speaking = false
    private(set) var level: Float = 0
    /// Why the last answer wasn't in Jarvis's own voice.
    private(set) var note: String?

    @ObservationIgnored private let synthesizer = AVSpeechSynthesizer()
    @ObservationIgnored private var player: AVAudioPlayer?
    @ObservationIgnored private var done: CheckedContinuation<Void, Never>?
    @ObservationIgnored private var meter: Task<Void, Never>?
    @ObservationIgnored private var run = 0

    override init() {
        super.init()
        synthesizer.delegate = self
    }

    /// Where the sound really comes out now, as iOS says it: "iPhone speaker", "AirPods Pro", a TV over AirPlay.
    static var route: String {
        guard let out = AVAudioSession.sharedInstance().currentRoute.outputs.first else { return "iPhone" }
        switch out.portType {
        case .builtInSpeaker: return "iPhone speaker"
        case .builtInReceiver: return "iPhone earpiece"
        default: return out.portName
        }
    }

    /// Returns when it has been said, or when it was stopped. `keepMic`: a hands-free conversation goes on afterwards.
    func say(_ text: String, keepMic: Bool, render: ((String) async throws -> Data)?) async {
        stop()
        run += 1
        let mine = run
        note = nil
        let audio = AVAudioSession.sharedInstance()
        if !keepMic { try? audio.setCategory(.playback, mode: .spokenAudio, options: [.duckOthers]) }
        try? audio.setActive(true)
        speaking = true
        var parts = Self.parts(text)
        if let render, !text.isArabic {
            var next = Task { try await render(parts[0]) }
            while !parts.isEmpty {
                do {
                    let wav = try await next.value
                    guard mine == run else { next.cancel(); return }
                    let after = parts.count > 1 ? parts[1] : nil
                    if let after { next = Task { try await render(after) } }
                    try await play(wav)
                    guard mine == run else { next.cancel(); return }
                    parts.removeFirst()
                } catch {
                    guard mine == run else { return }
                    note = "iPhone voice: \(error.localizedDescription)"
                    break
                }
            }
        }
        if !parts.isEmpty { await read(parts.joined(separator: " ")) }
        guard mine == run else { return }
        (speaking, level) = (false, 0)
        if !keepMic { try? audio.setActive(false, options: .notifyOthersOnDeactivation) }
    }

    func stop() {
        run += 1
        meter?.cancel()
        player?.stop()
        player = nil
        if synthesizer.isSpeaking { synthesizer.stopSpeaking(at: .immediate) }
        (speaking, level) = (false, 0)
        finished()
    }

    private func play(_ wav: Data) async throws {
        let player = try AVAudioPlayer(data: wav)
        player.delegate = self
        player.isMeteringEnabled = true
        self.player = player
        guard player.play() else { throw ListenError(errorDescription: "the sound couldn't be played") }
        meter = Task { [weak self] in
            while !Task.isCancelled, let self, let player = self.player {
                player.updateMeters()
                self.level = max(0, min(1, (player.averagePower(forChannel: 0) + 45) / 40))
                try? await Task.sleep(for: .milliseconds(50))
            }
        }
        await withCheckedContinuation { done = $0 }
        meter?.cancel()
    }

    private func read(_ text: String) async {
        let words = AVSpeechUtterance(string: text)
        words.voice = text.isArabic ? AVSpeechSynthesisVoice(language: "ar-SA") ?? AVSpeechSynthesisVoice(language: "ar-001") : AVSpeechSynthesisVoice(language: "en-GB")
        level = 0.35
        synthesizer.speak(words)
        await withCheckedContinuation { done = $0 }
    }

    private func finished() {
        done?.resume()
        done = nil
    }

    /// Sentences, short ones together: the first is heard while the next is made.
    nonisolated static func parts(_ text: String) -> [String] {
        var all: [String] = []
        text.enumerateSubstrings(in: text.startIndex..., options: .bySentences) { sentence, _, _, _ in
            guard let sentence = sentence?.trimmed, !sentence.isEmpty else { return }
            if let last = all.last, last.count < 40 { all[all.count - 1] = "\(last) \(sentence)" } else { all.append(sentence) }
        }
        return all.isEmpty ? [text] : all
    }

    nonisolated func audioPlayerDidFinishPlaying(_ player: AVAudioPlayer, successfully flag: Bool) { Task { @MainActor in if player === self.player { self.finished() } } }
    nonisolated func audioPlayerDecodeErrorDidOccur(_ player: AVAudioPlayer, error: Error?) { Task { @MainActor in self.finished() } }
    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didFinish utterance: AVSpeechUtterance) { Task { @MainActor in self.finished() } }
}
