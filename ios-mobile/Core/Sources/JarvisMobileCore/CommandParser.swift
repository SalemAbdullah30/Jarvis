import Foundation

public enum Channel: String, Equatable, Sendable {
    case whatsapp, messages
}

/// Everything JARVIS Mobile can be asked to do. The parser turns clear requests into one of these straight away; the
/// on-device model turns the rest into the same commands through its tools.
public enum Command: Equatable, Sendable {
    case openApp(String)
    /// iOS lets no app close another one; JARVIS says so and goes to the home screen.
    case closeApp(String)
    case goHome
    case appSwitcher
    case setAlarm(When?, label: String?)
    case timer(seconds: Int)
    case stopAlarm
    case deleteAlarm(When?)
    case cancelTimer
    case deleteAllAlarms
    case listAlarms
    case addEvent(title: String, when: When, minutes: Int?)
    case listEvents(Day)
    case deleteEvent(words: String, day: Day)
    case newCalendar(String)
    case reminder(String, When?)
    case message(to: String?, text: String, via: Channel)
    /// Puts the text on the clipboard so it can be pasted into any app.
    case type(String)
    case call(String)
    case torch(Bool)
    case brightness(Int)
    case brighter(Bool)
    case runShortcut(String)
    case search(String)
    case help
    case nevermind
}

public enum CommandParser {
    /// A command for clear requests; nil when it isn't sure (the on-device model gets those).
    public static func parse(_ raw: String) -> Command? {
        let said = stripLead(raw)
        guard !said.isEmpty else { return nil }
        let plain = stripTail(said)
        let rules: [(String, String) -> Command?] = [
            quiet, help, message, typing, reminder, timer, alarm, calendar, torch, brightness, call, shortcut, leave,
            opening, search,
        ]
        for rule in rules {
            if let command = rule(said, plain) { return command }
        }
        return nil
    }

    /// Extra guesses for when there's no on-device model: "write ..." is typed out as said.
    public static func parseLoose(_ raw: String) -> Command? {
        if let command = parse(raw) { return command }
        let said = stripLead(raw)
        if let match = Rx.whole("write(?:\\s+down)?(?:\\s+(?:this|that))?\\s*[:,]?\\s+(.+)", said) {
            return .type(Rx.unquote(match[1]!))
        }
        return nil
    }

    // MARK: - Cleaning up

    static func stripLead(_ raw: String) -> String {
        var text = Rx.squash(raw.replacingOccurrences(of: "’", with: "'"))
        while true {
            let before = text
            text = Rx.replace("^(?:(?:hey|hi|ok|okay|yo)\\s+)?jarvis\\b[\\s,.!:]*", in: text, with: "")
            text = Rx.replace("^(?:please|kindly|can you|could you|would you|will you|i want you to|i need you to"
                              + "|i'd like you to|go ahead and|just|now|and)\\s+", in: text, with: "")
            text = Rx.squash(text)
            if text == before { return text }
        }
    }

    static func stripTail(_ said: String) -> String {
        Rx.tidy(Rx.replace("[\\s,]+(?:please|for me|thanks|thank you|now|right now)[.!?]*$", in: Rx.tidy(said), with: ""))
    }

    /// A person's name as said: "my mom" -> "mom". Nil for "me", "him" and the like.
    static func person(_ raw: String) -> String? {
        var name = Rx.tidy(raw)
        name = Rx.replace("^(?:my|our|to)\\s+", in: name, with: "")
        name = Rx.tidy(Rx.replace("'s\\s+(?:phone|number|mobile|cell)$", in: name, with: ""))
        let blocked: Set<String> = ["me", "you", "it", "him", "her", "them", "us", "everyone", "someone", "somebody"]
        guard !name.isEmpty, !blocked.contains(name.lowercased()), name.split(separator: " ").count <= 4 else {
            return nil
        }
        return name
    }

    // MARK: - Rules (each gets what was said, and the same without "please" at the end)

    static func quiet(_ said: String, _ text: String) -> Command? {
        Rx.whole("never\\s?mind|cancel|stop|nothing|forget it|stop talking|shut up|be quiet|quiet|that's all|no", text)
            != nil ? .nevermind : nil
    }

    static func help(_ said: String, _ text: String) -> Command? {
        Rx.whole("help|help me|what can you do|what do you do|what can i say|how do i use you|commands", text)
            != nil ? .help : nil
    }

    static func message(_ said: String, _ text: String) -> Command? {
        let wa = "(?:whats\\s?app|what'?s\\s?app)"
        let via = "\\s+(?:on|in|via|through|using|over|with)\\s+" + wa + "(?:\\s+message)?"
        let sep = "(?:\\s+(?:saying|that\\s+says|and\\s+say|and\\s+tell\\s+(?:him|her|them)|telling\\s+(?:him|her|them)|that)\\s+"
            + "|\\s*[:,]\\s*|\\s+-\\s+)"
        let note = "(?:(?:send|write)\\s+)?(?:an?\\s+)?"
        let named: [(String, Channel)] = [
            (note + "(?:message|text|msg)\\s+to\\s+(.+?)" + via + "(?:" + sep + "|\\s+)(.+)", .whatsapp),
            (note + wa + "(?:\\s+(?:message|text))?\\s+to\\s+(.+?)" + sep + "(.+)", .whatsapp),
            ("(?:message|text|tell|msg|send|write|ask)\\s+(.+?)" + via + "(?:" + sep + "|\\s+)(.+)", .whatsapp),
            (wa + "\\s+(.+?)" + sep + "(.+)", .whatsapp),
            (note + "(?:message|text|msg|imessage|sms)\\s+to\\s+(.+?)" + sep + "(.+)", .messages),
            ("(?:message|text|tell|msg|ask)\\s+(.+?)" + sep + "(.+)", .messages),
        ]
        for (pattern, channel) in named {
            guard let match = Rx.whole(pattern, said) else { continue }
            let words = Rx.unquote(match[2]!)
            guard let name = person(match[1]!), !words.isEmpty else { return nil }
            return .message(to: name, text: words, via: channel)
        }
        let unnamed = [
            "(?:type|write|send|put|say)\\s+(?:this\\s+|it\\s+|that\\s+)?(?:in|on|into|to|via)\\s+" + wa + "(?:" + sep + "|\\s+)(.+)",
            wa + "\\s*[:,]\\s*(.+)",
        ]
        for pattern in unnamed {
            guard let match = Rx.whole(pattern, said) else { continue }
            let words = Rx.unquote(match[1]!)
            return words.isEmpty ? nil : .message(to: nil, text: words, via: .whatsapp)
        }
        return nil
    }

    static func typing(_ said: String, _ text: String) -> Command? {
        guard let match = Rx.whole("(?:type|copy)(?:\\s+(?:this|that|it|out|down|in))?(?:\\s+for\\s+me)?(?:\\s*[:,-]\\s*|\\s+)(.+)",
                                   said) else { return nil }
        let words = Rx.unquote(match[1]!)
        return words.isEmpty ? nil : .type(words)
    }

    static func reminder(_ said: String, _ text: String) -> Command? {
        guard let match = Rx.whole("(?:remind\\s+me|(?:set|add|create|make|new)\\s+(?:a\\s+)?reminder)"
                                   + "\\s*(?:to\\s+|about\\s+|that\\s+|of\\s+|for\\s+|called\\s+|:\\s*)?(.+)", text) else {
            return nil
        }
        let words = match[1]!
        if let found = TimeParser.find(words) {
            let rest = Rx.tidy(Rx.replace("^(?:to|about|that)\\s+", in: found.rest, with: ""))
            if !rest.isEmpty { return .reminder(Rx.capitalFirst(rest), found.when) }
        }
        let rest = Rx.tidy(words)
        return rest.isEmpty ? nil : .reminder(Rx.capitalFirst(rest), nil)
    }

    static func timer(_ said: String, _ text: String) -> Command? {
        let verb = "(?:(?:set|start|make|create|put\\s+on|give\\s+me)\\s+)?(?:an?\\s+)?"
        let forms = [verb + "timer\\s+(?:for\\s+|of\\s+)?(.+)", verb + "(.+?)\\s+timer", "time\\s+me\\s+for\\s+(.+)"]
        for form in forms {
            if let match = Rx.whole(form, text), let found = TimeParser.duration(match[1]!), found.rest.isEmpty {
                return .timer(seconds: found.seconds)
            }
        }
        return nil
    }

    static func alarm(_ said: String, _ text: String) -> Command? {
        let wake = Rx.first("^wake\\s+me(?:\\s+up)?\\b(.*)$", in: text)
        let timerWord = Rx.whole("(?:stop|cancel|delete|remove|clear|end|silence|turn\\s+off)\\s+(?:the\\s+|my\\s+|this\\s+)?timers?", text)
        guard Rx.has("\\balarms?\\b", text) || wake != nil || timerWord != nil else { return nil }

        if let wake {
            return .setAlarm(TimeParser.find(wake[1] ?? "").flatMap { $0.when.isDay ? nil : $0.when }, label: nil)
        }
        if Rx.whole("(?:stop|silence|dismiss|shut\\s+up|shut\\s+off|turn\\s+off|switch\\s+off|close|end|kill)\\s+"
                    + "(?:the\\s+|my\\s+|this\\s+|that\\s+)?(?:alarm|timer)", text) != nil {
            return .stopAlarm
        }
        if timerWord != nil { return .cancelTimer }
        if Rx.has("^(?:what|what's|whats|which|when|show|list|read|tell\\s+me|do\\s+i\\s+have|did\\s+i\\s+set|check"
                  + "|how\\s+many|any|are\\s+there|is\\s+there)\\b", text)
            || Rx.whole("(?:my\\s+|the\\s+)?alarms", text) != nil {
            return .listAlarms
        }
        if let verb = Rx.first("^(?:delete|remove|cancel|clear|turn\\s+off|switch\\s+off|close|disable|get\\s+rid\\s+of"
                               + "|kill|stop|erase)\\b", in: text) {
            let rest = Rx.cut(verb.range, from: text)
            let found = TimeParser.find(rest)
            if Rx.has("\\b(?:all|every|both)\\b", rest) || (Rx.has("\\balarms\\b", rest) && found == nil) {
                return .deleteAllAlarms
            }
            return .deleteAlarm(found?.when)
        }
        var body = text
        var label: String? = nil
        if let match = Rx.first("\\s+(?:called|named|labell?ed|titled|that\\s+says|saying)\\s+(.+)$", in: body) {
            label = Rx.capitalFirst(Rx.tidy(match[1]!))
            body = Rx.cut(match.range, from: body)
        }
        let when = TimeParser.find(body).flatMap { $0.when.isDay ? nil : $0.when }
        return .setAlarm(when, label: label)
    }

    static func calendar(_ said: String, _ text: String) -> Command? {
        if let match = Rx.whole("(?:make|create|add|new|start)\\s+(?:a\\s+)?(?:new\\s+)?calendar\\s+(?:called\\s+|named\\s+|for\\s+)?(.+)", text),
           !Rx.has("^(?:event|entry|appointment|meeting)\\b", match[1]!) {
            return .newCalendar(Rx.tidy(match[1]!))
        }

        let asks = Rx.has("^(?:what|what's|whats|show|read|list|check|tell\\s+me|do\\s+i\\s+have|have\\s+i\\s+got|am\\s+i"
                          + "|any|is\\s+there|are\\s+there|how)\\b", text)
        let about = Rx.has("\\b(?:events?|meetings?|appointments?|calendar|schedule|agenda|plans|busy|free)\\b", text)
            || Rx.has("^what(?:'s|\\s+is|s)?\\s+on\\b", text)
        if asks && about {
            let day = TimeParser.find(text)?.when.day ?? .unspecified
            return .listEvents(day == .unspecified ? .offset(0) : day)
        }

        let events = "\\b(?:events?|meetings?|appointments?|calendar)\\b"
        if let verb = Rx.first("^(?:delete|remove|cancel|clear|erase|get\\s+rid\\s+of)\\b", in: text), Rx.has(events, text) {
            var rest = Rx.cut(verb.range, from: text)
            var day = Day.unspecified
            if let found = TimeParser.find(rest) {
                rest = found.rest
                day = found.when.day
            }
            rest = Rx.replace("\\b(?:the|my|a|an|called|named|titled|about|from|in|on|calendar|events?|meetings?|appointments?)\\b",
                              in: rest, with: " ")
            return .deleteEvent(words: Rx.tidy(rest), day: day)
        }

        guard let verb = Rx.first("^(?:add|create|make|schedule|put|set\\s+up|book|plan|new)\\b", in: text),
              Rx.has(events, text) || Rx.has("^schedule\\b", text),
              let found = TimeParser.find(Rx.cut(verb.range, from: text)) else { return nil }
        var rest = found.rest
        var minutes: Int? = nil
        if let length = TimeParser.duration(rest) {
            minutes = max(1, length.seconds / 60)
            rest = length.rest
        }
        rest = Rx.replace("\\b(?:to|on|in|into)\\s+(?:my\\s+|the\\s+)?calendar\\b", in: rest, with: " ")
        rest = Rx.replace("^\\s*(?:an?\\s+)?(?:new\\s+)?(?:calendar\\s+)?(?:event|entry)\\b\\s*(?:called|named|titled|for|about|:)?",
                          in: rest, with: " ")
        rest = Rx.replace("^\\s*(?:called|named|titled)\\s+", in: rest, with: " ")
        rest = Rx.replace("^\\s*an?\\s+", in: rest, with: " ")
        let title = TimeParser.clean(rest)
        return .addEvent(title: title.isEmpty ? "Event" : Rx.capitalFirst(title), when: found.when, minutes: minutes)
    }

    static func torch(_ said: String, _ text: String) -> Command? {
        let light = "(?:the\\s+|my\\s+)?(?:flash\\s?light|torch|lights?)"
        let verb = "(?:turn|switch|put|flip)"
        if let match = Rx.whole(verb + "\\s+(on|off)\\s+" + light, text)
            ?? Rx.whole(verb + "\\s+" + light + "\\s+(on|off)", text)
            ?? Rx.whole(light + "\\s+(on|off)", text) {
            return .torch(match[1]!.lowercased() == "on")
        }
        if Rx.whole("lumos", text) != nil { return .torch(true) }
        if Rx.whole("nox", text) != nil { return .torch(false) }
        return nil
    }

    static func brightness(_ said: String, _ text: String) -> Command? {
        if let match = Rx.whole("(?:(?:set|turn|change|put|make)\\s+)?(?:the\\s+)?(?:screen\\s+)?brightness\\s+"
                                + "(?:to\\s+|at\\s+|up\\s+to\\s+|down\\s+to\\s+)?(\\d{1,3})\\s*(?:%|percent)?", text),
           let value = Int(match[1]!) {
            return .brightness(min(100, value))
        }
        let mentions = Rx.has("\\bbrightness\\b", text)
        if mentions && Rx.has("\\b(?:full|max|maximum|all\\s+the\\s+way\\s+up)\\b", text) { return .brightness(100) }
        if Rx.has("\\b(?:brighter|brighten)\\b", text) || (mentions && Rx.has("\\b(?:up|increase|raise|more|higher)\\b", text)) {
            return .brighter(true)
        }
        if (Rx.has("\\b(?:dimmer|dim|darker)\\b", text) && Rx.has("\\b(?:screen|display|it|brightness|phone)\\b", text))
            || (mentions && Rx.has("\\b(?:down|decrease|lower|less)\\b", text)) {
            return .brighter(false)
        }
        return nil
    }

    static func call(_ said: String, _ text: String) -> Command? {
        guard let match = Rx.whole("(?:call|ring|phone|dial)\\s+(?:up\\s+)?(.+)", text), let name = person(match[1]!) else {
            return nil
        }
        return .call(name)
    }

    static func shortcut(_ said: String, _ text: String) -> Command? {
        guard let match = Rx.whole("(?:run|start|do|launch|open|play)\\s+(?:the\\s+|my\\s+)?shortcut\\s+(?:called\\s+|named\\s+)?(.+)", text)
            ?? Rx.whole("(?:run|start|do|launch)\\s+(?:the\\s+|my\\s+)?(.+?)\\s+shortcut", text) else { return nil }
        return .runShortcut(Rx.tidy(match[1]!))
    }

    static func leave(_ said: String, _ text: String) -> Command? {
        if Rx.whole("go\\s+(?:back\\s+)?(?:to\\s+(?:the\\s+)?)?home(?:\\s+screen)?|home\\s+screen|minimi[sz]e(?:\\s+yourself)?"
                    + "|go\\s+away|exit|close|quit|(?:close|exit|quit)\\s+(?:this|yourself|jarvis|the\\s+app)", text) != nil {
            return .goHome
        }
        if Rx.has("\\b(?:app\\s+switcher|recent\\s+apps|multitask(?:ing)?)\\b", text)
            || Rx.whole("switch\\s+(?:between\\s+)?apps", text) != nil {
            return .appSwitcher
        }
        if let match = Rx.whole("(?:close|exit|quit|kill|shut\\s+down|shut|force\\s+(?:close|quit)|get\\s+out\\s+of|leave)\\s+"
                                + "(?:out\\s+of\\s+)?(?:the\\s+|my\\s+)?(.+?)(?:\\s+app(?:lication)?s?)?", text) {
            return .closeApp(Rx.tidy(match[1]!))
        }
        return nil
    }

    static func opening(_ said: String, _ text: String) -> Command? {
        guard let match = Rx.whole("(?:open(?:\\s+up)?|launch|start|run|switch\\s+(?:over\\s+|back\\s+)?to|go\\s+(?:back\\s+)?to"
                                   + "|back\\s+to|take\\s+me\\s+(?:back\\s+)?to|bring\\s+up|pull\\s+up|show\\s+me|jump\\s+to|load"
                                   + "|fire\\s+up)\\s+(?:the\\s+|my\\s+|up\\s+)?(.+?)(?:\\s+app(?:lication)?)?", text) else {
            return nil
        }
        let name = Rx.tidy(match[1]!)
        guard !name.isEmpty, !Rx.has("\\s(?:and|then)\\s", " " + name + " "), name.split(separator: " ").count <= 4 else {
            return nil
        }
        return .openApp(name)
    }

    static func search(_ said: String, _ text: String) -> Command? {
        guard let match = Rx.whole("(?:search(?:\\s+the\\s+web|\\s+google|\\s+online)?(?:\\s+for)?|google|look\\s+up|look\\s+for)\\s+(.+)",
                                   text) else { return nil }
        return .search(Rx.tidy(match[1]!))
    }
}
