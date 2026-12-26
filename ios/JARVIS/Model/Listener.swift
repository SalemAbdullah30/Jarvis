import AVFoundation
import Observation
import Speech

struct ListenError: LocalizedError { let errorDescription: String? }

/// The microphone and iOS's own speech recognition, on this iPhone. Only the words go to Server 2, never the recording.
@MainActor @Observable
final class Listener {
    private(set) var words = ""
    private(set) var listening = false
    private(set) var level: Float = 0

    @ObservationIgnored private let engine = AVAudioEngine()
    @ObservationIgnored private var request: SFSpeechAudioBufferRecognitionRequest?
    @ObservationIgnored private var task: SFSpeechRecognitionTask?
    @ObservationIgnored private var changed = Date()
    @ObservationIgnored private var failure: String?

    private static let names = ["Jarvis", "Salem", "Server One", "Server Two", "KuwaitGates", "Canvas", "n8n", "Docker"]

    func permissions() async throws {
        let speech = await withCheckedContinuation { (done: CheckedContinuation<SFSpeechRecognizerAuthorizationStatus, Never>) in
            SFSpeechRecognizer.requestAuthorization { done.resume(returning: $0) }
        }
        guard speech == .authorized else { throw ListenError(errorDescription: "Speech recognition is off for Jarvis. Turn it on in iOS Settings > Apps > Jarvis.") }
        guard await AVAudioApplication.requestRecordPermission() else { throw ListenError(errorDescription: "The microphone is off for Jarvis. Turn it on in iOS Settings > Apps > Jarvis.") }
    }

    func start(_ language: String) throws {
        cancel()
        guard let recognizer = SFSpeechRecognizer(locale: Locale(identifier: language == "ar" ? "ar-SA" : "en-US")), recognizer.isAvailable else {
            throw ListenError(errorDescription: "Speech recognition isn't available right now. You can type instead.")
        }
        // On this iPhone only: the owner's words don't go to Apple's servers unless he chose that.
        let onDevice = recognizer.supportsOnDeviceRecognition
        guard onDevice || UserDefaults.standard.bool(forKey: "appleSpeech") else {
            throw ListenError(errorDescription: "This iPhone can't recognise \(language == "ar" ? "Arabic" : "English") by itself yet. Add it in iOS Settings > General > Keyboard > Dictation Languages, or allow Apple's speech service in Jarvis > Settings.")
        }
        let audio = AVAudioSession.sharedInstance()
        try audio.setCategory(.playAndRecord, mode: .default, options: [.duckOthers, .defaultToSpeaker, .allowBluetoothHFP, .allowBluetoothA2DP])
        try audio.setActive(true, options: .notifyOthersOnDeactivation)

        let new = SFSpeechAudioBufferRecognitionRequest()
        new.shouldReportPartialResults = true
        new.requiresOnDeviceRecognition = onDevice
        new.addsPunctuation = true
        new.contextualStrings = Self.names
        let input = engine.inputNode
        let format = input.outputFormat(forBus: 0)
        guard format.sampleRate > 0, format.channelCount > 0 else { throw ListenError(errorDescription: "The microphone isn't available. Another app may be using it.") }
        input.removeTap(onBus: 0)
        Self.tap(input, format, new) { [weak self] value in Task { @MainActor in self?.level = value } }
        engine.prepare()
        try engine.start()
        (request, words, failure, changed, listening) = (new, "", nil, Date(), true)
        task = Self.recognise(recognizer, new) { [weak self] text, problem in
            Task { @MainActor in
                guard let self, self.request === new else { return }
                if let text, text != self.words { self.words = text; self.changed = Date() }
                if let problem, self.words.isEmpty { self.failure = problem }
            }
        }
    }

    // Both run on audio threads, so they're made outside the main actor.
    nonisolated private static func tap(_ input: AVAudioInputNode, _ format: AVAudioFormat, _ request: SFSpeechAudioBufferRecognitionRequest, _ level: @escaping @Sendable (Float) -> Void) {
        input.installTap(onBus: 0, bufferSize: 1024, format: format) { buffer, _ in
            request.append(buffer)
            level(rms(buffer))
        }
    }

    nonisolated private static func recognise(_ recognizer: SFSpeechRecognizer, _ request: SFSpeechAudioBufferRecognitionRequest, _ heard: @escaping @Sendable (String?, String?) -> Void) -> SFSpeechRecognitionTask {
        recognizer.recognitionTask(with: request) { result, error in heard(result?.bestTranscription.formattedString, error?.localizedDescription) }
    }

    /// Listens until he pauses. Empty when he said nothing for `patience` seconds.
    func untilPause(_ pause: TimeInterval, patience: TimeInterval) async throws -> String {
        let began = Date()
        while listening {
            try await Task.sleep(for: .milliseconds(80))
            if let failure, Date().timeIntervalSince(began) < 1 { cancel(); throw ListenError(errorDescription: failure) }
            if !words.isEmpty, Date().timeIntervalSince(changed) > pause { return await finish() }
            if words.isEmpty, Date().timeIntervalSince(began) > patience || failure != nil { cancel(); return "" }
        }
        return words.trimmed
    }

    /// The microphone goes off at once; the last words get a moment to arrive.
    func finish() async -> String {
        guard listening else { return words.trimmed }
        stopAudio()
        request?.endAudio()
        listening = false
        level = 0
        let before = Date()
        while Date().timeIntervalSince(before) < 0.9, Date().timeIntervalSince(changed) < 0.45 || Date().timeIntervalSince(before) < 0.35 { try? await Task.sleep(for: .milliseconds(50)) }
        let heard = words.trimmed
        task?.cancel()
        (task, request) = (nil, nil)
        return heard
    }

    func cancel() {
        stopAudio()
        task?.cancel()
        (task, request, listening, level) = (nil, nil, false, 0)
    }

    private func stopAudio() {
        if engine.isRunning { engine.stop() }
        engine.inputNode.removeTap(onBus: 0)
    }

    nonisolated private static func rms(_ buffer: AVAudioPCMBuffer) -> Float {
        guard let channel = buffer.floatChannelData?[0], buffer.frameLength > 0 else { return 0 }
        var sum: Float = 0
        for i in 0..<Int(buffer.frameLength) { sum += channel[i] * channel[i] }
        return min(1, (sum / Float(buffer.frameLength)).squareRoot() * 9)
    }
}
