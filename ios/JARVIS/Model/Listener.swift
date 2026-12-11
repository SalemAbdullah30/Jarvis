import AVFoundation
import Speech

/// Hold-to-talk: the iPhone's own speech recognition, on the phone itself when it can (no Apple servers), while the
/// talk button is held. Only the words go to the PC, never the recording.
@MainActor
final class Listener: ObservableObject {
    @Published private(set) var words = ""
    @Published private(set) var listening = false
    @Published private(set) var level: Float = 0

    private let engine = AVAudioEngine()
    private var request: SFSpeechAudioBufferRecognitionRequest?
    private var task: SFSpeechRecognitionTask?
    private let recognizer = SFSpeechRecognizer(locale: Locale(identifier: "en-US"))

    /// Nil when the microphone and speech recognition are allowed; otherwise what to do in Settings.
    func permissions() async -> String? {
        let speech = await withCheckedContinuation { (done: CheckedContinuation<SFSpeechRecognizerAuthorizationStatus, Never>) in
            SFSpeechRecognizer.requestAuthorization { done.resume(returning: $0) }
        }
        guard speech == .authorized else {
            return "Speech recognition is off for JARVIS. Turn it on in Settings > JARVIS."
        }
        let mic = await withCheckedContinuation { (done: CheckedContinuation<Bool, Never>) in
            AVAudioSession.sharedInstance().requestRecordPermission { done.resume(returning: $0) }
        }
        return mic ? nil : "The microphone is off for JARVIS. Turn it on in Settings > JARVIS."
    }

    func start() throws {
        cancel()
        guard let recognizer, recognizer.isAvailable else {
            throw LinkError.network("Speech recognition isn't available on this iPhone right now. Type instead.")
        }
        let session = AVAudioSession.sharedInstance()
        try session.setCategory(.playAndRecord, mode: .measurement, options: [.duckOthers, .defaultToSpeaker, .allowBluetooth])
        try session.setActive(true, options: .notifyOthersOnDeactivation)

        let request = SFSpeechAudioBufferRecognitionRequest()
        request.shouldReportPartialResults = true
        if recognizer.supportsOnDeviceRecognition { request.requiresOnDeviceRecognition = true }
        self.request = request

        let input = engine.inputNode
        let format = input.outputFormat(forBus: 0)
        input.removeTap(onBus: 0)
        input.installTap(onBus: 0, bufferSize: 1024, format: format) { [weak self] buffer, _ in
            request.append(buffer)
            let level = Listener.rms(buffer)
            Task { @MainActor in self?.level = level }
        }
        engine.prepare()
        try engine.start()
        words = ""
        listening = true
        task = recognizer.recognitionTask(with: request) { [weak self] result, _ in
            guard let text = result?.bestTranscription.formattedString else { return }
            Task { @MainActor in self?.words = text }
        }
    }

    /// Lets go of the talk button: stops the mic, waits a moment for the last words, and returns what was heard.
    func finish() async -> String {
        guard listening else { return words }
        stopAudio()
        request?.endAudio()
        try? await Task.sleep(nanoseconds: 700_000_000)
        task?.finish()
        task = nil
        request = nil
        listening = false
        level = 0
        try? AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation)
        return words.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    func cancel() {
        stopAudio()
        task?.cancel()
        task = nil
        request = nil
        listening = false
        level = 0
    }

    private func stopAudio() {
        if engine.isRunning { engine.stop() }
        engine.inputNode.removeTap(onBus: 0)
    }

    nonisolated static func rms(_ buffer: AVAudioPCMBuffer) -> Float {
        guard let channel = buffer.floatChannelData?[0] else { return 0 }
        let count = Int(buffer.frameLength)
        guard count > 0 else { return 0 }
        var sum: Float = 0
        for index in 0..<count { sum += channel[index] * channel[index] }
        return (sum / Float(count)).squareRoot()
    }
}
