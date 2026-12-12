import EventKit
import JarvisMobileCore

/// The iPhone's Calendar and Reminders, through EventKit.
@MainActor
final class CalendarActions {
    private let store = EKEventStore()

    private func eventsAllowed() async -> Bool {
        switch EKEventStore.authorizationStatus(for: .event) {
        case .fullAccess: return true
        case .notDetermined: return (try? await store.requestFullAccessToEvents()) ?? false
        default: return false
        }
    }

    private func remindersAllowed() async -> Bool {
        switch EKEventStore.authorizationStatus(for: .reminder) {
        case .fullAccess: return true
        case .notDetermined: return (try? await store.requestFullAccessToReminders()) ?? false
        default: return false
        }
    }

    private static let noCalendar = "I can't use your calendar. Allow Full Access for JARVIS in Settings > Apps > JARVIS > Calendars."

    // MARK: - Events

    func add(_ title: String, when: When, minutes: Int?) async -> Outcome {
        guard await eventsAllowed() else { return .fail(Self.noCalendar) }
        guard let start = TimeParser.resolve(when, now: Date(), preferMorning: false) else {
            return .fail("That time has already passed today. Say which day too.")
        }
        let event = EKEvent(eventStore: store)
        event.title = title
        event.calendar = store.defaultCalendarForNewEvents
        event.startDate = start
        if when.isDay {
            event.isAllDay = true
            event.endDate = start
        } else {
            event.endDate = start.addingTimeInterval(TimeInterval((minutes ?? 60) * 60))
        }
        do {
            try store.save(event, span: .thisEvent, commit: true)
        } catch {
            return .fail("The event didn't save: \(error.localizedDescription)")
        }
        guard let id = event.eventIdentifier, store.event(withIdentifier: id) != nil else {
            return .fail("The event didn't show up in your calendar.")
        }
        let time = when.isDay ? Spoken.day(start, now: Date()) : Spoken.time(start, now: Date())
        return Outcome(say: "Added \(title), \(time).")
    }

    func list(_ day: Day) async -> Outcome {
        guard await eventsAllowed() else { return .fail(Self.noCalendar) }
        let now = Date()
        guard let start = TimeParser.resolve(.day(day), now: now, preferMorning: false),
              let end = Calendar.current.date(byAdding: .day, value: 1, to: start) else {
            return .fail("I couldn't work out which day.")
        }
        let events = store.events(matching: store.predicateForEvents(withStart: start, end: end, calendars: nil))
            .sorted { $0.startDate < $1.startDate }
        let dayName = Spoken.day(start, now: now)
        let label = dayName == "today" || dayName == "tomorrow" ? dayName : "on \(dayName)"
        guard !events.isEmpty else { return Outcome(say: "Nothing on your calendar \(label).") }
        let items = events.prefix(6).map { event -> String in
            let title = event.title ?? "Untitled"
            if event.isAllDay { return "\(title) (all day)" }
            return "\(title) at \(Spoken.time(event.startDate, now: event.startDate))"
        }
        let more = events.count > 6 ? ", and \(events.count - 6) more" : ""
        let count = events.count == 1 ? "one thing" : "\(events.count) things"
        return Outcome(say: "\(Rx2.capital(label)) you have \(count): \(Spoken.list(Array(items)))\(more).")
    }

    func delete(_ words: String, day: Day) async -> Outcome {
        guard await eventsAllowed() else { return .fail(Self.noCalendar) }
        let now = Date()
        let start: Date
        let end: Date
        if day == .unspecified {
            start = now.addingTimeInterval(-3600)
            end = now.addingTimeInterval(31 * 86400)
        } else {
            guard let first = TimeParser.resolve(.day(day), now: now, preferMorning: false),
                  let last = Calendar.current.date(byAdding: .day, value: 1, to: first) else {
                return .fail("I couldn't work out which day.")
            }
            start = first
            end = last
        }
        let skip: Set<String> = ["the", "my", "a", "an", "with", "called", "named", "for", "about", "event", "meeting",
                                 "appointment", "on", "at", "to", "of"]
        let wanted = words.lowercased().split(separator: " ").map(String.init).filter { !skip.contains($0) }
        let events = store.events(matching: store.predicateForEvents(withStart: start, end: end, calendars: nil))
            .filter { event in
                let title = (event.title ?? "").lowercased()
                return event.calendar.allowsContentModifications && wanted.allSatisfy { title.contains($0) }
            }
            .sorted { $0.startDate < $1.startDate }
        guard !events.isEmpty else {
            return .fail(wanted.isEmpty ? "I didn't find an event to delete." : "I didn't find \"\(words)\" on your calendar.")
        }
        guard events.count == 1, let event = events.first else {
            let names = events.prefix(3).map { "\($0.title ?? "Untitled") \(Spoken.time($0.startDate, now: now))" }
            return .fail("I found \(events.count): \(Spoken.list(Array(names))). Say which one.")
        }
        let title = event.title ?? "the event"
        let when = Spoken.time(event.startDate, now: now)
        let id = event.eventIdentifier
        do {
            try store.remove(event, span: .thisEvent, commit: true)
        } catch {
            return .fail("It didn't delete: \(error.localizedDescription)")
        }
        if let id, let still = store.event(withIdentifier: id), still.startDate == event.startDate {
            return .fail("\(title) is still on your calendar.")
        }
        return Outcome(say: "Deleted \(title), \(when).")
    }

    func newCalendar(_ name: String) async -> Outcome {
        guard await eventsAllowed() else { return .fail(Self.noCalendar) }
        let calendar = EKCalendar(for: .event, eventStore: store)
        calendar.title = name
        guard let source = store.defaultCalendarForNewEvents?.source ?? store.sources.first(where: { $0.sourceType == .local }) else {
            return .fail("I couldn't find where to keep a new calendar.")
        }
        calendar.source = source
        do {
            try store.saveCalendar(calendar, commit: true)
        } catch {
            return .fail("The calendar wasn't made: \(error.localizedDescription)")
        }
        guard store.calendar(withIdentifier: calendar.calendarIdentifier) != nil else {
            return .fail("The calendar didn't show up.")
        }
        return Outcome(say: "Made a calendar called \(name).")
    }

    // MARK: - Reminders

    func remind(_ text: String, when: When?) async -> Outcome {
        guard await remindersAllowed() else {
            return .fail("I can't use Reminders. Allow Full Access for JARVIS in Settings > Apps > JARVIS > Reminders.")
        }
        let reminder = EKReminder(eventStore: store)
        reminder.title = text
        reminder.calendar = store.defaultCalendarForNewReminders()
        var due: Date?
        if let when {
            guard let date = TimeParser.resolve(when, now: Date(), preferMorning: false) else {
                return .fail("That time has already passed today. Say which day too.")
            }
            due = date
            reminder.dueDateComponents = Calendar.current.dateComponents([.year, .month, .day, .hour, .minute], from: date)
            if !when.isDay { reminder.addAlarm(EKAlarm(absoluteDate: date)) }
        }
        do {
            try store.save(reminder, commit: true)
        } catch {
            return .fail("The reminder didn't save: \(error.localizedDescription)")
        }
        guard store.calendarItem(withIdentifier: reminder.calendarItemIdentifier) != nil else {
            return .fail("The reminder didn't show up in Reminders.")
        }
        guard let due, let when else { return Outcome(say: "Added to Reminders: \(text).") }
        let time = when.isDay ? Spoken.day(due, now: Date()) : Spoken.time(due, now: Date())
        return Outcome(say: "I'll remind you: \(text), \(time).")
    }
}

enum Rx2 {
    static func capital(_ text: String) -> String {
        guard let first = text.first else { return text }
        return String(first).uppercased() + text.dropFirst()
    }
}
