import AppIntents

// For Siri, the Shortcuts app and the Action Button (Settings, Action Button, Shortcut).

struct TalkIntent: AppIntent {
    static let title: LocalizedStringResource = "Talk to Jarvis"
    static let description = IntentDescription("Opens Jarvis and starts listening.")
    static let openAppWhenRun = true
    @MainActor func perform() async throws -> some IntentResult { AppModel.shared.open("talk"); return .result() }
}

struct CamerasIntent: AppIntent {
    static let title: LocalizedStringResource = "Open Jarvis cameras"
    static let description = IntentDescription("Opens the camera previews. Nothing is recorded.")
    static let openAppWhenRun = true
    @MainActor func perform() async throws -> some IntentResult { AppModel.shared.open("cameras"); return .result() }
}

struct ServersIntent: AppIntent {
    static let title: LocalizedStringResource = "Check my servers"
    static let description = IntentDescription("Measures both servers now and says how they are.")
    @MainActor func perform() async throws -> some IntentResult & ProvidesDialog {
        let answer = try await AppModel.shared.ask("how are both servers", aloudOnServer: false)
        return .result(dialog: "\(answer.reply)")
    }
}

struct AskIntent: AppIntent {
    static let title: LocalizedStringResource = "Ask Jarvis"
    static let description = IntentDescription("Asks Jarvis something and gives his answer.")
    @Parameter(title: "Question", requestValueDialog: "What should I ask Jarvis?") var question: String
    @MainActor func perform() async throws -> some IntentResult & ProvidesDialog & ReturnsValue<String> {
        let answer = try await AppModel.shared.ask(question, aloudOnServer: false)
        return .result(value: answer.reply, dialog: "\(answer.reply)")
    }
}

struct JarvisShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(intent: TalkIntent(), phrases: ["Talk to \(.applicationName)", "Start \(.applicationName)"], shortTitle: "Talk", systemImageName: "waveform")
        AppShortcut(intent: ServersIntent(), phrases: ["Check my servers with \(.applicationName)", "How are my servers in \(.applicationName)"], shortTitle: "Check servers", systemImageName: "server.rack")
        AppShortcut(intent: AskIntent(), phrases: ["Ask \(.applicationName) something"], shortTitle: "Ask", systemImageName: "text.bubble")
        AppShortcut(intent: CamerasIntent(), phrases: ["Open \(.applicationName) cameras"], shortTitle: "Cameras", systemImageName: "eye")
    }
}
