import Foundation

/// Which day someone means.
public enum Day: Equatable, Sendable {
    case unspecified
    /// 0 today, 1 tomorrow, 2 the day after.
    case offset(Int)
    /// 1 Sunday ... 7 Saturday, like Calendar's weekday.
    case weekday(Int)
}

public enum Meridiem: Equatable, Sendable {
    case am, pm, unknown
}

/// A time as said: "7:30 am tomorrow", "on Friday", "in 10 minutes".
public enum When: Equatable, Sendable {
    case clock(Day, hour: Int, minute: Int, meridiem: Meridiem)
    case day(Day)
    case after(seconds: Int)

    public var isDay: Bool {
        if case .day = self { return true }
        return false
    }

    public var day: Day {
        switch self {
        case .clock(let day, _, _, _), .day(let day): return day
        case .after: return .unspecified
        }
    }
}

public enum TimeParser {
    static let unit = "(hours?|hrs?|minutes?|mins?|seconds?|secs?)"
    static let lead = "(?:at|for|to|by|around|from)"

    /// Finds a time in what was said and returns it with the other words ("call mom at 5 pm" -> 5 pm, "call mom").
    public static func find(_ text: String) -> (when: When, rest: String)? {
        var work = normalize(text)

        if let found = span(work, prefix: "(?:in|after)\\s+") {
            return (.after(seconds: found.0), clean(found.1))
        }

        var day = Day.unspecified
        var hint = Meridiem.unknown
        if let match = Rx.first("\\b(?:the\\s+)?day\\s+after\\s+tomorrow\\b", in: work) {
            day = .offset(2)
            work = Rx.cut(match.range, from: work)
        } else if let match = Rx.first("\\b(today|tonight|tomorrow)(?:\\s+(morning|afternoon|evening|night))?\\b", in: work) {
            let word = match[1]!.lowercased()
            day = .offset(word == "tomorrow" ? 1 : 0)
            if word == "tonight" { hint = .pm }
            if let part = match[2] { hint = partOfDay(part) }
            work = Rx.cut(match.range, from: work)
        } else if let match = Rx.first("\\b(?:on\\s+|next\\s+|this\\s+(?:coming\\s+)?|coming\\s+)?"
                                        + "(sunday|monday|tuesday|wednesday|thursday|friday|saturday)"
                                        + "(?:\\s+(morning|afternoon|evening|night))?\\b", in: work) {
            day = .weekday(weekday(match[1]!))
            if let part = match[2] { hint = partOfDay(part) }
            work = Rx.cut(match.range, from: work)
        }
        if let match = Rx.first("\\b(?:in\\s+the|this)\\s+(morning|afternoon|evening)\\b|\\bat\\s+(night)\\b", in: work) {
            hint = partOfDay(match[1] ?? match[2] ?? "")
            work = Rx.cut(match.range, from: work)
        }

        if let time = clock(work) {
            let (hour, minute, meridiem, range) = time
            work = Rx.cut(range, from: work)
            let said = (meridiem == .unknown && (1...12).contains(hour)) ? hint : meridiem
            guard valid(hour, minute, said) else { return nil }
            return (.clock(day, hour: hour, minute: minute, meridiem: said), clean(work))
        }
        if day != .unspecified { return (.day(day), clean(work)) }
        return nil
    }

    /// A length of time: "10 minutes", "for an hour and a half", "half an hour", "10-minute".
    public static func duration(_ text: String) -> (seconds: Int, rest: String)? {
        guard let found = span(normalize(text), prefix: "(?:for\\s+)?") else { return nil }
        return (found.0, clean(found.1))
    }

    /// The actual date. With no am/pm, alarms lean to the morning and events to working hours; with no day, the
    /// next time it comes round. Nil when the time asked for today has already passed.
    public static func resolve(_ when: When, now: Date, calendar: Calendar = .current, preferMorning: Bool) -> Date? {
        let today = calendar.startOfDay(for: now)
        func dayStart(_ offset: Int) -> Date? { calendar.date(byAdding: .day, value: offset, to: today) }
        func daysAhead(_ weekday: Int) -> Int { (weekday - calendar.component(.weekday, from: now) + 7) % 7 }

        switch when {
        case .after(let seconds):
            return now.addingTimeInterval(TimeInterval(seconds))
        case .day(let day):
            switch day {
            case .unspecified: return today
            case .offset(let offset): return dayStart(offset)
            case .weekday(let weekday): return dayStart(daysAhead(weekday))
            }
        case .clock(let day, let hour, let minute, let meridiem):
            let hours = candidates(hour, meridiem, preferMorning: preferMorning)
            func at(_ offset: Int, _ hour: Int) -> Date? {
                guard let start = dayStart(offset) else { return nil }
                return calendar.date(bySettingHour: hour, minute: minute, second: 0, of: start)
            }
            func nextToday() -> Date? {
                for hour in hours { if let date = at(0, hour), date > now { return date } }
                return nil
            }
            switch day {
            case .unspecified:
                return nextToday() ?? at(1, hours[0])
            case .offset(let offset):
                return offset == 0 ? nextToday() : at(offset, hours[0])
            case .weekday(let weekday):
                let ahead = daysAhead(weekday)
                if ahead == 0, let date = nextToday() { return date }
                return at(ahead == 0 ? 7 : ahead, hours[0])
            }
        }
    }

    /// Whether a date fits what was said: "the 7 am alarm" fits 7:00 on any day, "tomorrow's" fits any time tomorrow,
    /// "7" with no am/pm fits 7:00 and 19:00.
    public static func matches(_ when: When, _ date: Date, now: Date, calendar: Calendar = .current) -> Bool {
        func sameDay(_ day: Day) -> Bool {
            guard day != .unspecified, let start = resolve(.day(day), now: now, calendar: calendar, preferMorning: true) else {
                return true
            }
            if case .weekday(let weekday) = day { return calendar.component(.weekday, from: date) == weekday }
            return calendar.isDate(date, inSameDayAs: start)
        }
        switch when {
        case .after(let seconds):
            return abs(date.timeIntervalSince(now.addingTimeInterval(TimeInterval(seconds)))) < 90
        case .day(let day):
            return sameDay(day)
        case .clock(let day, let hour, let minute, let meridiem):
            let parts = calendar.dateComponents([.hour, .minute], from: date)
            let hours = meridiem == .unknown && (1...11).contains(hour) ? [hour, hour + 12]
                : candidates(hour, meridiem, preferMorning: true)
            return parts.minute == minute && hours.contains(parts.hour ?? -1) && sameDay(day)
        }
    }

    // MARK: - Pieces

    static func normalize(_ text: String) -> String {
        let quotes = text.replacingOccurrences(of: "’", with: "'")
        return Rx.replace("(\\d)\\s*([ap])\\.\\s?m\\.?", in: quotes, with: "$1 $2m")
    }

    /// "10 minutes", "an hour and a half", "1 hour and 20 minutes", "half an hour", after the given words.
    static func span(_ text: String, prefix: String) -> (Int, String)? {
        let number = Numbers.pattern
        let pattern = "\\b" + prefix + "(" + number + ")[\\s-]+" + unit
            + "(?:\\s+and\\s+(?:(a\\s+half)|(" + number + ")\\s+" + unit + "))?\\b"
        if let match = Rx.first(pattern, in: text), let amount = Numbers.value(match[1]!) {
            var total = Numbers.seconds(amount, unit: match[2]!)
            if match[3] != nil { total += Numbers.seconds(1, unit: match[2]!) / 2 }
            if let extra = match[4], let extraUnit = match[5], let value = Numbers.value(extra) {
                total += Numbers.seconds(value, unit: extraUnit)
            }
            return total > 0 ? (total, Rx.cut(match.range, from: text)) : nil
        }
        if let match = Rx.first("\\b" + prefix + "(?:an?\\s+)?half\\s+(?:an?\\s+)?hour\\b", in: text) {
            return (1800, Rx.cut(match.range, from: text))
        }
        return nil
    }

    static func clock(_ text: String) -> (Int, Int, Meridiem, NSRange)? {
        let from = "\\b(?:" + lead + "\\s+)?"
        if let match = Rx.first(from + "(\\d{1,2})(?:[:.\\s](\\d{2}))?\\s*(am|pm)\\b", in: text), let hour = Int(match[1]!) {
            return (hour, Int(match[2] ?? "0") ?? 0, match[3]!.lowercased() == "am" ? .am : .pm, match.range)
        }
        if let match = Rx.first(from + "(\\d{1,2}):(\\d{2})\\b", in: text), let hour = Int(match[1]!),
           let minute = Int(match[2]!) {
            return (hour, minute, .unknown, match.range)
        }
        if let match = Rx.first("\\b(?:at\\s+)?(noon|midday|midnight)\\b", in: text) {
            let midnight = match[1]!.lowercased() == "midnight"
            return (midnight ? 0 : 12, 0, midnight ? .unknown : .pm, match.range)
        }
        let words = "(one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)"
        if let match = Rx.first("\\b(" + lead + "\\s+)?" + words
                                + "(?:\\s+(o'?\\s?clock|fifteen|thirty|forty[ -]five))?(?:\\s*(am|pm))?\\b", in: text),
           match[1] != nil || match[3] != nil || match[4] != nil, let hour = Numbers.value(match[2]!) {
            var minute = 0
            if let extra = match[3], !extra.lowercased().hasPrefix("o") { minute = Numbers.value(extra) ?? 0 }
            let meridiem: Meridiem = match[4].map { $0.lowercased() == "am" ? Meridiem.am : Meridiem.pm } ?? .unknown
            return (hour, minute, meridiem, match.range)
        }
        if let match = Rx.first("\\b" + lead + "\\s+(\\d{1,2})\\b(?!\\s*(?:%|percent|" + unit + "|people|of|days?|weeks?))",
                                in: text), let hour = Int(match[1]!) {
            return (hour, 0, .unknown, match.range)
        }
        return nil
    }

    static func valid(_ hour: Int, _ minute: Int, _ meridiem: Meridiem) -> Bool {
        guard (0...59).contains(minute) else { return false }
        return meridiem == .unknown ? (0...23).contains(hour) : (1...12).contains(hour)
    }

    static func candidates(_ hour: Int, _ meridiem: Meridiem, preferMorning: Bool) -> [Int] {
        switch meridiem {
        case .am: return [hour == 12 ? 0 : hour]
        case .pm: return [hour == 12 ? 12 : hour + 12]
        case .unknown:
            if hour == 0 || hour > 12 { return [hour] }
            if hour == 12 { return [12, 0] }
            if preferMorning || hour >= 7 { return [hour, hour + 12] }
            return [hour + 12, hour]
        }
    }

    static func partOfDay(_ word: String) -> Meridiem {
        word.lowercased() == "morning" ? .am : .pm
    }

    static func weekday(_ name: String) -> Int {
        let names = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"]
        return (names.firstIndex(of: name.lowercased()) ?? 0) + 1
    }

    /// The words left once the time is taken out, without "at" or "on" hanging off either end.
    static func clean(_ text: String) -> String {
        var out = Rx.tidy(text)
        for _ in 0..<3 {
            out = Rx.tidy(Rx.replace("\\s+(?:at|on|for|to|by|around|from|this|next|in)$", in: out, with: ""))
            out = Rx.tidy(Rx.replace("^(?:at|on|for|by|around|from|this|next|in)(?:\\s+|$)", in: out, with: ""))
        }
        return out
    }
}

/// Dates said out loud: "7 AM", "tomorrow at 7:30 AM", "Friday at 3 PM".
public enum Spoken {
    public static func time(_ date: Date, now: Date, calendar: Calendar = .current) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = calendar.timeZone
        formatter.dateFormat = calendar.component(.minute, from: date) == 0 ? "h a" : "h:mm a"
        let clock = formatter.string(from: date)
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: now),
                                           to: calendar.startOfDay(for: date)).day ?? 0
        if days == 0 { return clock }
        return day(date, now: now, calendar: calendar) + " at " + clock
    }

    public static func day(_ date: Date, now: Date, calendar: Calendar = .current) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = calendar.timeZone
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: now),
                                           to: calendar.startOfDay(for: date)).day ?? 0
        switch days {
        case 0: return "today"
        case 1: return "tomorrow"
        case -1: return "yesterday"
        case 2...6: formatter.dateFormat = "EEEE"
        default: formatter.dateFormat = "MMMM d"
        }
        return formatter.string(from: date)
    }

    /// "a", "a and b", "a, b and c".
    public static func list(_ items: [String]) -> String {
        guard items.count > 1 else { return items.first ?? "" }
        return items.dropLast().joined(separator: ", ") + " and " + items.last!
    }
}
