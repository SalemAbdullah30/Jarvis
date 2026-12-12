import Foundation

/// One regular-expression match: the whole match and its groups (nil where a group didn't take part).
struct RxMatch {
    let range: NSRange
    let groups: [String?]

    subscript(_ index: Int) -> String? { index < groups.count ? groups[index] : nil }
}

/// Small helpers around NSRegularExpression. Every pattern is case-insensitive.
enum Rx {
    static func first(_ pattern: String, in text: String) -> RxMatch? {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else {
            assertionFailure("bad pattern: \(pattern)")
            return nil
        }
        let ns = text as NSString
        guard let match = regex.firstMatch(in: text, options: [], range: NSRange(location: 0, length: ns.length)) else {
            return nil
        }
        var groups: [String?] = []
        for index in 0..<match.numberOfRanges {
            let range = match.range(at: index)
            groups.append(range.location == NSNotFound ? nil : ns.substring(with: range))
        }
        return RxMatch(range: match.range, groups: groups)
    }

    /// The pattern must match all of the text.
    static func whole(_ pattern: String, _ text: String) -> RxMatch? {
        first("^(?:" + pattern + ")$", in: text)
    }

    static func has(_ pattern: String, _ text: String) -> Bool {
        first(pattern, in: text) != nil
    }

    static func replace(_ pattern: String, in text: String, with template: String) -> String {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else {
            assertionFailure("bad pattern: \(pattern)")
            return text
        }
        let ns = text as NSString
        return regex.stringByReplacingMatches(in: text, options: [], range: NSRange(location: 0, length: ns.length),
                                              withTemplate: template)
    }

    /// Takes the matched words out, leaving a space so the words either side don't join.
    static func cut(_ range: NSRange, from text: String) -> String {
        (text as NSString).replacingCharacters(in: range, with: " ")
    }

    /// One space between words and none at the ends.
    static func squash(_ text: String) -> String {
        replace("\\s+", in: text, with: " ").trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Like squash, and also drops stray punctuation at the ends.
    static func tidy(_ text: String) -> String {
        squash(text).trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ",.;:!?-–—")))
    }

    /// Drops quotes wrapped around dictated text.
    static func unquote(_ text: String) -> String {
        let quotes = CharacterSet(charactersIn: "\"“”'‘’")
        return text.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: quotes)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    static func capitalFirst(_ text: String) -> String {
        guard let first = text.first else { return text }
        return String(first).uppercased() + text.dropFirst()
    }
}

/// Numbers as people say them: "10", "ten", "twenty five", "an".
enum Numbers {
    static let values: [String: Int] = [
        "zero": 0, "a": 1, "an": 1, "one": 1, "two": 2, "three": 3, "four": 4, "five": 5, "six": 6, "seven": 7,
        "eight": 8, "nine": 9, "ten": 10, "eleven": 11, "twelve": 12, "thirteen": 13, "fourteen": 14, "fifteen": 15,
        "sixteen": 16, "seventeen": 17, "eighteen": 18, "nineteen": 19, "twenty": 20, "thirty": 30, "forty": 40,
        "fifty": 50, "sixty": 60, "ninety": 90,
    ]

    /// Matches one number, in digits or words. No capture groups inside.
    static let pattern = "(?:\\d+|(?:twenty|thirty|forty|fifty)(?:[ -](?:one|two|three|four|five|six|seven|eight|nine))?"
        + "|zero|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen"
        + "|sixteen|seventeen|eighteen|nineteen|sixty|ninety)"

    static func value(_ text: String) -> Int? {
        let lower = text.lowercased().trimmingCharacters(in: .whitespaces)
        if let number = Int(lower) { return number }
        var total = 0
        for part in lower.split(whereSeparator: { $0 == " " || $0 == "-" }) {
            guard let value = values[String(part)] else { return nil }
            total += value
        }
        return total
    }

    static func seconds(_ amount: Int, unit: String) -> Int {
        let lower = unit.lowercased()
        if lower.hasPrefix("h") { return amount * 3600 }
        if lower.hasPrefix("m") { return amount * 60 }
        return amount
    }
}
