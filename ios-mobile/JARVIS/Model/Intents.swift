import AppIntents

/// The Action Button, Back Tap and Siri all start here: JARVIS opens and listens.
struct TalkToJarvis: AppIntent {
    static let title: LocalizedStringResource = "Talk to JARVIS"
    static let description = IntentDescription("Opens JARVIS listening, ready for what you say.")
    static let openAppWhenRun: Bool = true

    @MainActor
    func perform() async throws -> some IntentResult {
        Assistant.shared.listenSoon()
        return .result()
    }
}

/// For Shortcuts: send JARVIS a request in words, like "set an alarm for 7".
struct AskJarvis: AppIntent {
    static let title: LocalizedStringResource = "Ask JARVIS"
    static let description = IntentDescription("Sends JARVIS a request in words, like \"set an alarm for 7 am\".")
    static let openAppWhenRun: Bool = true

    @Parameter(title: "Request")
    var request: String

    @MainActor
    func perform() async throws -> some IntentResult {
        Assistant.shared.askSoon(request)
        return .result()
    }
}

/// Shows "Talk to JARVIS" in Shortcuts, Spotlight, Siri and the Action Button's list, with no setup.
struct JarvisShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(
            intent: TalkToJarvis(),
            phrases: ["Talk to \(.applicationName)", "Hey \(.applicationName)", "Open \(.applicationName) listening"],
            shortTitle: "Talk to JARVIS",
            systemImageName: "waveform.circle"
        )
    }
}
