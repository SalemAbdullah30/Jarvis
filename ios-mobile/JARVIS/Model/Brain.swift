import FoundationModels
import JarvisMobileCore

/// Apple's on-device model (Apple Intelligence, iOS 26): understands requests the parser doesn't, writes messages,
/// and acts through tools that run the same commands. Nothing leaves the phone. What JARVIS says after a tool ran is
/// the tool's real result, not the model's guess.
@MainActor
final class Brain {
    private var session: LanguageModelSession?
    private var collector: Collector?

    var available: Bool { SystemLanguageModel.default.isAvailable }

    /// For settings: whether the model can be used, and if not, why.
    var status: String {
        switch SystemLanguageModel.default.availability {
        case .available:
            return "Ready (on this iPhone)"
        case .unavailable(.deviceNotEligible):
            return "This iPhone can't run Apple Intelligence. JARVIS uses set phrases only."
        case .unavailable(.appleIntelligenceNotEnabled):
            return "Off. Turn on Apple Intelligence in Settings so JARVIS understands anything you say."
        case .unavailable(.modelNotReady):
            return "Apple's model is still downloading. Set phrases work meanwhile."
        case .unavailable:
            return "Not available right now. Set phrases still work."
        }
    }

    static let instructions = """
        You are JARVIS, Salem's assistant on his iPhone. Do what he asks by calling the tools, then reply in one \
        short sentence, like a calm British butler. iOS does not let you close other apps, press buttons inside \
        other apps, or type into other apps. To "type" or "write" something, write the words yourself and use \
        typeText, or the message tool for WhatsApp or Messages. When he asks you to write or reply to someone, \
        write the message in his voice, in first person, ready to send. Times are passed as words like "7:30 am \
        tomorrow" or "in 10 minutes". If no tool fits, answer briefly. Never say something is done unless a tool \
        said so.
        """

    /// Called when listening starts, so the model is warm by the time you stop talking.
    func prepare(actions: Actions) {
        guard available else { return }
        let collector = Collector(actions: actions)
        let session = LanguageModelSession(tools: Self.tools(collector), instructions: Self.instructions)
        session.prewarm()
        self.session = session
        self.collector = collector
    }

    func answer(_ text: String, actions: Actions) async -> Outcome {
        if session == nil { prepare(actions: actions) }
        guard let session, let collector else { return .fail("Apple's model isn't available right now.") }
        self.session = nil
        self.collector = nil
        do {
            let response = try await session.respond(to: text)
            let reply = response.content.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !collector.outcomes.isEmpty else {
                return Outcome(say: reply.isEmpty ? "I'm not sure how to do that." : reply)
            }
            return collector.merged()
        } catch {
            if !collector.outcomes.isEmpty { return collector.merged() }
            return .fail("I couldn't work that out (\(error.localizedDescription)). Try saying it another way.")
        }
    }

    static func tools(_ collector: Collector) -> [any Tool] {
        [
            OpenAppTool(collector: collector), MessageTool(collector: collector), TypeTextTool(collector: collector),
            SetAlarmTool(collector: collector), TimerTool(collector: collector), AlarmsTool(collector: collector),
            AddEventTool(collector: collector), CalendarTool(collector: collector), ReminderTool(collector: collector),
            CallTool(collector: collector), FlashlightTool(collector: collector), ShortcutTool(collector: collector),
        ]
    }
}

/// Runs the commands the model asks for and keeps their real outcomes.
@MainActor
final class Collector {
    let actions: Actions
    private(set) var outcomes: [Outcome] = []

    init(actions: Actions) { self.actions = actions }

    func run(_ command: Command) async -> String {
        let outcome = await actions.run(command)
        outcomes.append(outcome)
        return outcome.say.isEmpty ? "Done." : outcome.say
    }

    func note(_ text: String) -> String {
        outcomes.append(.fail(text))
        return text
    }

    /// One answer from several tool calls; the last app to open wins.
    func merged() -> Outcome {
        var result = Outcome(say: outcomes.map(\.say).filter { !$0.isEmpty }.joined(separator: " "))
        result.failed = outcomes.contains { $0.failed }
        if let opener = outcomes.last(where: { !$0.open.isEmpty }) {
            result.open = opener.open
            result.ifOpenFails = opener.ifOpenFails
        }
        result.goHome = outcomes.contains { $0.goHome }
        return result
    }

    func when(_ text: String?) -> When? {
        guard let text, !text.isEmpty else { return nil }
        return TimeParser.find(text)?.when
    }
}

// MARK: - Tools

struct OpenAppTool: Tool {
    let collector: Collector
    let name = "openApp"
    let description = "Open or switch to an app on the iPhone."

    @Generable
    struct Arguments {
        @Guide(description: "The app's name, like WhatsApp, Settings or YouTube")
        var app: String
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.openApp(arguments.app))
    }
}

struct MessageTool: Tool {
    let collector: Collector
    let name = "sendMessage"
    let description = "Open WhatsApp or Messages with a message written and ready to send. Salem taps Send himself."

    @Generable
    struct Arguments {
        @Guide(description: "Who it's for, as named in his contacts. Leave empty to pick the chat in WhatsApp.")
        var contact: String?
        @Guide(description: "The exact message to send, written in first person")
        var text: String
        @Guide(description: "true for WhatsApp, false for the Messages app")
        var whatsapp: Bool
    }

    func call(arguments: Arguments) async throws -> String {
        let contact = arguments.contact?.trimmingCharacters(in: .whitespaces)
        return await collector.run(.message(to: (contact?.isEmpty ?? true) ? nil : contact, text: arguments.text,
                                            via: arguments.whatsapp ? .whatsapp : .messages))
    }
}

struct TypeTextTool: Tool {
    let collector: Collector
    let name = "typeText"
    let description = "Put text on the clipboard so Salem can paste it into any app's text box."

    @Generable
    struct Arguments {
        @Guide(description: "The exact text to type")
        var text: String
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.type(arguments.text))
    }
}

struct SetAlarmTool: Tool {
    let collector: Collector
    let name = "setAlarm"
    let description = "Set an alarm."

    @Generable
    struct Arguments {
        @Guide(description: "When, in words, like \"7 am\" or \"6:30 tomorrow\"")
        var time: String
        @Guide(description: "A short name for the alarm, if he gave one")
        var label: String?
    }

    func call(arguments: Arguments) async throws -> String {
        guard let when = await collector.when(arguments.time) else {
            return await collector.note("I couldn't read the time \"\(arguments.time)\".")
        }
        return await collector.run(.setAlarm(when, label: arguments.label))
    }
}

struct TimerTool: Tool {
    let collector: Collector
    let name = "startTimer"
    let description = "Start a countdown timer."

    @Generable
    struct Arguments {
        @Guide(description: "How many minutes")
        var minutes: Int
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.timer(seconds: max(1, arguments.minutes) * 60))
    }
}

@Generable
enum AlarmAction {
    case list, stopRinging, delete, deleteAll, cancelTimer
}

struct AlarmsTool: Tool {
    let collector: Collector
    let name = "manageAlarms"
    let description = "List alarms, stop a ringing alarm, delete an alarm, delete all alarms, or cancel a timer."

    @Generable
    struct Arguments {
        var action: AlarmAction
        @Guide(description: "For delete: the alarm's time in words, like \"7 am\". Empty if not said.")
        var time: String?
    }

    func call(arguments: Arguments) async throws -> String {
        switch arguments.action {
        case .list: return await collector.run(.listAlarms)
        case .stopRinging: return await collector.run(.stopAlarm)
        case .delete: return await collector.run(.deleteAlarm(collector.when(arguments.time)))
        case .deleteAll: return await collector.run(.deleteAllAlarms)
        case .cancelTimer: return await collector.run(.cancelTimer)
        }
    }
}

struct AddEventTool: Tool {
    let collector: Collector
    let name = "addEvent"
    let description = "Add an event to the calendar."

    @Generable
    struct Arguments {
        @Guide(description: "The event's title, like \"Dentist\"")
        var title: String
        @Guide(description: "When, in words, like \"Friday at 3 pm\" or \"tomorrow\" for all day")
        var time: String
        @Guide(description: "How long in minutes, if he said")
        var minutes: Int?
    }

    func call(arguments: Arguments) async throws -> String {
        guard let when = await collector.when(arguments.time) else {
            return await collector.note("I couldn't read the time \"\(arguments.time)\".")
        }
        return await collector.run(.addEvent(title: arguments.title, when: when, minutes: arguments.minutes))
    }
}

struct CalendarTool: Tool {
    let collector: Collector
    let name = "calendar"
    let description = "Read what's on the calendar for a day, or delete an event."

    @Generable
    struct Arguments {
        @Guide(description: "true to delete an event, false to read the day's events")
        var delete: Bool
        @Guide(description: "The day in words, like \"today\", \"tomorrow\" or \"Friday\"")
        var day: String?
        @Guide(description: "For delete: words from the event's title")
        var title: String?
    }

    func call(arguments: Arguments) async throws -> String {
        let day = await collector.when(arguments.day)?.day ?? .unspecified
        if arguments.delete {
            return await collector.run(.deleteEvent(words: arguments.title ?? "", day: day))
        }
        return await collector.run(.listEvents(day == .unspecified ? .offset(0) : day))
    }
}

struct ReminderTool: Tool {
    let collector: Collector
    let name = "addReminder"
    let description = "Add a reminder to the Reminders app."

    @Generable
    struct Arguments {
        @Guide(description: "What to remind him about, like \"Call Mom\"")
        var text: String
        @Guide(description: "When, in words, if he said")
        var time: String?
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.reminder(arguments.text, collector.when(arguments.time)))
    }
}

struct CallTool: Tool {
    let collector: Collector
    let name = "call"
    let description = "Phone someone from his contacts."

    @Generable
    struct Arguments {
        @Guide(description: "The person's name as in his contacts")
        var contact: String
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.call(arguments.contact))
    }
}

struct FlashlightTool: Tool {
    let collector: Collector
    let name = "flashlight"
    let description = "Turn the flashlight on or off."

    @Generable
    struct Arguments {
        var on: Bool
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.torch(arguments.on))
    }
}

struct ShortcutTool: Tool {
    let collector: Collector
    let name = "runShortcut"
    let description = "Run one of his Shortcuts by name (for things JARVIS can't do himself, like Wi-Fi or Clock alarms)."

    @Generable
    struct Arguments {
        @Guide(description: "The shortcut's name")
        var name: String
    }

    func call(arguments: Arguments) async throws -> String {
        await collector.run(.runShortcut(arguments.name))
    }
}
