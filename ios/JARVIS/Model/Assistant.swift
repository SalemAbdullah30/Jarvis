import SwiftUI
import UIKit

/// One exchange on the phone: what you said, and his answer when it comes.
struct Turn: Identifiable {
    let id = UUID()
    let you: String
    var jarvis: String?
    var failed = false
}

/// The app's brain: the pairing, the connection to the PC, talking and typing, and his answers.
@MainActor
final class Assistant: ObservableObject {
    @Published var pairing: PairInfo? = PairStore.load()
    @Published private(set) var connected = false
    @Published private(set) var pcState = "unknown"
    @Published private(set) var turns: [Turn] = []
    @Published private(set) var busy = false
    @Published var problem: String?
    /// On: the phone reads his answers out and the PC stays quiet. Off: he answers out loud on the PC.
    @Published var answerOnPhone: Bool = UserDefaults.standard.object(forKey: "answerOnPhone") as? Bool ?? true {
        didSet { UserDefaults.standard.set(answerOnPhone, forKey: "answerOnPhone") }
    }

    let listener = Listener()
    private let link = JarvisLink()
    private let voice = Voice()
    private var poller: Task<Void, Never>?

    init() {
        if pairing != nil { startPolling() }
    }

    // MARK: pairing

    func pair(address: String, code: String) async {
        problem = nil
        guard let (host, port) = JarvisLink.parseAddress(address) else {
            problem = "Type the address the PC shows, like 192.168.1.23:47830."
            return
        }
        let digits = code.filter(\.isNumber)
        guard digits.count == 6 else {
            problem = "The code is the 6 numbers the PC shows."
            return
        }
        do {
            let result = try await link.pair(host: host, port: port, code: digits, name: UIDevice.current.name)
            PairStore.save(result)
            pairing = result
            startPolling()
        } catch {
            problem = error.localizedDescription
        }
    }

    func forgetPC() {
        poller?.cancel()
        PairStore.clear()
        pairing = nil
        connected = false
        turns = []
    }

    // MARK: the connection

    func startPolling() {
        poller?.cancel()
        poller = Task { [weak self] in
            while !Task.isCancelled {
                await self?.refresh()
                try? await Task.sleep(nanoseconds: 3_000_000_000)
            }
        }
    }

    func refresh() async {
        guard let pairing else { return }
        do {
            let state = try await link.state(pairing)
            pcState = state.state
            connected = true
            if !busy { problem = nil }
        } catch {
            connected = false
            if !busy { problem = error.localizedDescription }
        }
    }

    // MARK: talking

    func pressTalk() {
        guard !busy, !listener.listening else { return }
        voice.stop()
        Task {
            if let reason = await listener.permissions() {
                problem = reason
                return
            }
            do {
                try listener.start()
                UIImpactFeedbackGenerator(style: .medium).impactOccurred()
            } catch {
                problem = error.localizedDescription
            }
        }
    }

    func releaseTalk() {
        guard listener.listening else { return }
        Task {
            let words = await listener.finish()
            if words.isEmpty {
                problem = "I didn't catch anything. Hold the button while you talk."
            } else {
                await send(words)
            }
        }
    }

    func send(_ text: String) async {
        let words = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !words.isEmpty, !busy, let pairing else { return }
        busy = true
        problem = nil
        turns.append(Turn(you: words))
        let index = turns.count - 1
        defer { busy = false }
        do {
            let after = try await link.ask(pairing, text: words, pcQuiet: answerOnPhone)
            // His answer is the first turn after `after`: checked twice a second, for up to a minute.
            for _ in 0..<120 {
                try await Task.sleep(nanoseconds: 500_000_000)
                let state = try await link.state(pairing)
                pcState = state.state
                connected = true
                if state.turn > after {
                    guard index < turns.count else { return } // the PC was forgotten meanwhile
                    let failed = state.last.problem != nil
                    let reply = state.last.problem ?? state.last.reply ?? "Done."
                    turns[index].jarvis = reply
                    turns[index].failed = failed
                    if answerOnPhone { voice.speak(reply) }
                    UINotificationFeedbackGenerator().notificationOccurred(failed ? .error : .success)
                    return
                }
            }
            if index < turns.count { turns[index].jarvis = "He's still working on it. The answer will show on your PC." }
        } catch {
            guard index < turns.count else { return }
            turns[index].jarvis = error.localizedDescription
            turns[index].failed = true
        }
    }

    func stopSpeaking() {
        voice.stop()
        guard let pairing else { return }
        Task { await link.stopSpeaking(pairing) }
    }
}
