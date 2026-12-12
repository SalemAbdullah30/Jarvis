import AVFoundation
import JarvisMobileCore
import UIKit

/// Does each command on the phone and says what really happened. iOS keeps every app in its own box: JARVIS can open
/// apps by their links, fill in a WhatsApp or Messages draft, use the clipboard, and use the calendar, reminders,
/// contacts and his own alarms. He can't press buttons or type inside other apps, or close them.
@MainActor
final class Actions {
    let alarms = Alarms()
    let calendar = CalendarActions()
    let contacts = People()

    func run(_ command: Command) async -> Outcome {
        switch command {
        case .openApp(let name): return openApp(name)
        case .closeApp(let name):
            return Outcome(say: "Apple doesn't let any app close another one, so I can't close \(name). Taking you to the home screen.",
                           goHome: true)
        case .goHome: return Outcome(say: "", goHome: true)
        case .appSwitcher:
            return .fail("Apple doesn't let apps open the app switcher. Swipe up from the bottom and pause, or tell me which app to switch to.")
        case .setAlarm(let when, let label): return await alarms.set(when, label: label)
        case .timer(let seconds): return await alarms.timer(seconds)
        case .stopAlarm: return alarms.stop()
        case .deleteAlarm(let when): return alarms.delete(when)
        case .cancelTimer: return alarms.cancelTimers()
        case .deleteAllAlarms: return alarms.deleteAll()
        case .listAlarms: return alarms.list()
        case .addEvent(let title, let when, let minutes): return await calendar.add(title, when: when, minutes: minutes)
        case .listEvents(let day): return await calendar.list(day)
        case .deleteEvent(let words, let day): return await calendar.delete(words, day: day)
        case .newCalendar(let name): return await calendar.newCalendar(name)
        case .reminder(let text, let when): return await calendar.remind(text, when: when)
        case .message(let to, let text, let via): return await message(to: to, text: text, via: via)
        case .type(let text): return copy(text)
        case .call(let name): return await call(name)
        case .torch(let on): return torch(on)
        case .brightness(let percent): return brightness(Double(percent) / 100)
        case .brighter(let up):
            guard let screen = screen() else { return .fail("I can't reach the screen settings right now.") }
            return brightness(Double(screen.brightness) + (up ? 0.25 : -0.25))
        case .runShortcut(let name): return shortcut(name)
        case .search(let query):
            guard let url = URL(string: "https://www.google.com/search?q=" + Self.encode(query)) else { return .fail("I couldn't search for that.") }
            return Outcome(say: "Searching for \(query).", open: [url])
        case .help: return Outcome(say: Self.help)
        case .nevermind: return Outcome(say: "")
        }
    }

    static let help = """
        Try: "open WhatsApp", "message Ahmed on WhatsApp saying I'm on my way", "type see you at 5", \
        "set an alarm for 7 AM", "delete my 7 AM alarm", "set a timer for 10 minutes", \
        "what's on my calendar tomorrow", "add dentist on Friday at 10", "remind me to call Mom at 5", \
        "flashlight on", or "run shortcut Good Night".
        """

    // MARK: - Apps

    func openApp(_ name: String) -> Outcome {
        guard let app = AppCatalog.find(name, extra: AppCatalog.parseCustom(Settings.customApps)) else {
            return .fail("I don't have a link for \(name). Add it in my settings under My apps, or make a Shortcut that opens it and say \"run shortcut\" and its name.")
        }
        return Outcome(say: "Opening \(app.name).", open: app.urls.compactMap(URL.init(string:)),
                       ifOpenFails: "\(app.name) didn't open. Is it installed?")
    }

    /// Back to the home screen (JARVIS steps out of the way, like pressing Home).
    func goHome() {
        UIControl().sendAction(#selector(URLSessionTask.suspend), to: UIApplication.shared, for: nil)
    }

    func shortcut(_ name: String) -> Outcome {
        guard let url = URL(string: "shortcuts://run-shortcut?name=" + Self.encode(name)) else {
            return .fail("I couldn't run that shortcut.")
        }
        return Outcome(say: "Running your \(name) shortcut.", open: [url],
                       ifOpenFails: "The Shortcuts app didn't open. Is it installed?")
    }

    // MARK: - Messages and calls

    func message(to name: String?, text: String, via channel: Channel) async -> Outcome {
        var number: String?
        var who = ""
        if let name {
            switch await contacts.find(name) {
            case .found(let display, let phone):
                number = phone
                who = display
            case .missing(let reason):
                return .fail(reason)
            }
        }
        switch channel {
        case .whatsapp:
            var link = "whatsapp://send?"
            if let number, let international = PhoneNumbers.international(number, defaultCountryCode: Settings.countryCode) {
                link += "phone=" + international + "&"
            }
            link += "text=" + Self.encode(text)
            guard let url = URL(string: link) else { return .fail("I couldn't write that message.") }
            let say = name == nil
                ? "WhatsApp has your message ready. Pick the chat and tap Send."
                : "WhatsApp is open on \(who) with your message written. Tap Send."
            return Outcome(say: say, open: [url], ifOpenFails: "WhatsApp didn't open. Is it installed?")
        case .messages:
            guard let number else { return .fail("Who should I text? Say their name.") }
            let digits = number.filter { $0.isNumber || $0 == "+" }
            guard let url = URL(string: "sms:" + digits + "&body=" + Self.encode(text)) else {
                return .fail("I couldn't write that message.")
            }
            return Outcome(say: "Messages is open to \(who) with your text written. Tap Send.", open: [url],
                           ifOpenFails: "Messages didn't open.")
        }
    }

    func call(_ name: String) async -> Outcome {
        switch await contacts.find(name) {
        case .missing(let reason):
            return .fail(reason)
        case .found(let display, let phone):
            let digits = phone.filter { $0.isNumber || $0 == "+" }
            guard let url = URL(string: "tel://" + digits) else { return .fail("That number doesn't look right.") }
            return Outcome(say: "Calling \(display).", open: [url], ifOpenFails: "The call didn't start.")
        }
    }

    /// iOS doesn't let any app type into another one, so the words go on the clipboard for one tap of Paste.
    func copy(_ text: String) -> Outcome {
        let before = UIPasteboard.general.changeCount
        UIPasteboard.general.string = text
        guard UIPasteboard.general.changeCount != before else { return .fail("I couldn't put that on the clipboard.") }
        return Outcome(say: "Copied \"\(text)\". In any app, tap the text box and choose Paste.")
    }

    // MARK: - Phone bits

    func torch(_ on: Bool) -> Outcome {
        guard let device = AVCaptureDevice.default(for: .video), device.hasTorch, device.isTorchAvailable else {
            return .fail("The flashlight isn't available right now.")
        }
        do {
            try device.lockForConfiguration()
            if on {
                try device.setTorchModeOn(level: AVCaptureDevice.maxAvailableTorchLevel)
            } else {
                device.torchMode = .off
            }
            device.unlockForConfiguration()
        } catch {
            return .fail("The flashlight didn't respond: \(error.localizedDescription)")
        }
        guard (device.torchMode == .on) == on else { return .fail("The flashlight didn't change.") }
        return Outcome(say: on ? "Flashlight on." : "Flashlight off.")
    }

    func screen() -> UIScreen? {
        UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first?.screen
    }

    func brightness(_ level: Double) -> Outcome {
        guard let screen = screen() else { return .fail("I can't reach the screen settings right now.") }
        let value = min(1, max(0.02, level))
        screen.brightness = CGFloat(value)
        return Outcome(say: "Brightness \(Int((Double(screen.brightness) * 100).rounded())) percent.")
    }

    /// Percent-encodes everything but letters, digits and -._~ (so &, + and = in a message stay in the message).
    static func encode(_ text: String) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return text.addingPercentEncoding(withAllowedCharacters: allowed) ?? text
    }
}
