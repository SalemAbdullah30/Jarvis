import JarvisMobileCore
import SwiftUI
import UIKit

/// What came of one request: what JARVIS says, and anything the phone does after (open an app, go home).
struct Outcome {
    var say: String
    /// Links to try in order; the first one iOS opens wins.
    var open: [URL] = []
    var ifOpenFails = "That didn't open."
    var goHome = false
    var failed = false

    static func fail(_ text: String) -> Outcome { Outcome(say: text, failed: true) }
}

struct Turn: Identifiable {
    let id = UUID()
    let you: String
    var jarvis: String?
    var failed = false
}

/// The listen -> understand -> act -> answer loop. Clear requests go straight to the parser; the rest go to Apple's
/// on-device model, which acts through the same commands.
@MainActor
final class Assistant: ObservableObject {
    static let shared = Assistant()

    enum Phase { case idle, listening, thinking }

    @Published private(set) var phase = Phase.idle
    @Published private(set) var turns: [Turn] = []
    @Published private(set) var problem: String?

    let listener = Listener()
    let voice = Voice()
    let actions = Actions()
    let brain = Brain()
    private var silenceWatch: Task<Void, Never>?

    var busy: Bool { phase == .thinking }

    func tapOrb() {
        switch phase {
        case .idle: startListening()
        case .listening: finishListening()
        case .thinking: break
        }
    }

    /// From the Action Button, Back Tap or Siri: wait until the app is on screen, then listen.
    func listenSoon() {
        Task {
            for _ in 0..<20 where UIApplication.shared.applicationState != .active {
                try? await Task.sleep(nanoseconds: 100_000_000)
            }
            startListening()
        }
    }

    func askSoon(_ text: String) {
        Task {
            for _ in 0..<20 where UIApplication.shared.applicationState != .active {
                try? await Task.sleep(nanoseconds: 100_000_000)
            }
            await handle(text)
        }
    }

    /// jarvismobile://listen and jarvismobile://ask?text=..., for Shortcuts and Back Tap.
    func handleLink(_ url: URL) {
        switch url.host?.lowercased() {
        case "ask":
            let text = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == "text" }?.value
            if let text, !text.isEmpty { askSoon(text) } else { listenSoon() }
        default:
            listenSoon()
        }
    }

    func startListening() {
        guard phase == .idle else { return }
        voice.stop()
        problem = nil
        brain.prepare(actions: actions)
        Task {
            if let problem = await listener.permissions() {
                self.problem = problem
                return
            }
            do {
                try listener.start()
            } catch {
                problem = error.localizedDescription
                return
            }
            phase = .listening
            watchForSilence()
        }
    }

    func finishListening() {
        guard phase == .listening else { return }
        silenceWatch?.cancel()
        phase = .thinking
        Task {
            let words = await listener.finish()
            if words.isEmpty {
                phase = .idle
                problem = "I didn't hear anything. Tap the ring and try again."
                return
            }
            await handle(words)
        }
    }

    func cancelListening() {
        silenceWatch?.cancel()
        listener.cancel()
        phase = .idle
    }

    /// Stops listening on its own once you've stopped talking (or after 20 seconds).
    private func watchForSilence() {
        silenceWatch?.cancel()
        silenceWatch = Task { [weak self] in
            var last = ""
            var changed = Date()
            let started = Date()
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 200_000_000)
                guard let self, self.phase == .listening else { return }
                let words = self.listener.words
                if words != last {
                    last = words
                    changed = Date()
                }
                let quiet = Date().timeIntervalSince(changed)
                if (!words.isEmpty && quiet > 1.4) || (words.isEmpty && quiet > 7) || Date().timeIntervalSince(started) > 20 {
                    self.finishListening()
                    return
                }
            }
        }
    }

    func handle(_ text: String) async {
        let said = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !said.isEmpty else { return }
        if phase == .listening { cancelListening() }
        phase = .thinking
        problem = nil
        turns.append(Turn(you: said))
        let outcome = await understand(said)
        await finish(outcome)
    }

    private func understand(_ text: String) async -> Outcome {
        if let command = CommandParser.parse(text) {
            return await actions.run(command)
        }
        if brain.available {
            return await brain.answer(text, actions: actions)
        }
        if let command = CommandParser.parseLoose(text) {
            return await actions.run(command)
        }
        return .fail("I didn't understand that, and Apple Intelligence is off, so I only know set phrases. Say \"help\" to hear some.")
    }

    private func finish(_ outcome: Outcome) async {
        var said = outcome.say
        var failed = outcome.failed
        var leftApp = false
        if !outcome.open.isEmpty {
            var opened = false
            for url in outcome.open where !opened {
                opened = await UIApplication.shared.open(url, options: [:])
            }
            if opened {
                leftApp = true
            } else {
                said = outcome.ifOpenFails
                failed = true
            }
        }
        if let last = turns.indices.last {
            turns[last].jarvis = said.isEmpty ? "OK." : said
            turns[last].failed = failed
        }
        phase = .idle
        // Opening another app takes JARVIS off screen, so he doesn't talk over it.
        if !leftApp && !said.isEmpty && Settings.speak { voice.speak(said) }
        if outcome.goHome && !failed {
            let wait = said.isEmpty || !Settings.speak ? 0.2 : min(4.0, 0.9 + Double(said.count) * 0.06)
            try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
            actions.goHome()
        }
    }

    func clearHistory() { turns.removeAll() }
}
