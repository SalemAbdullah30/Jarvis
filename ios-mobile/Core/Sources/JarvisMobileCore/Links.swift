import Foundation

/// How to open an app: the links it answers to, tried in order.
public struct AppLink: Equatable, Sendable {
    public let name: String
    public let urls: [String]
    public let aliases: [String]

    public init(name: String, urls: [String], aliases: [String] = []) {
        self.name = name
        self.urls = urls
        self.aliases = aliases
    }
}

/// Apps JARVIS knows how to open by name. iOS opens apps only through their links (URL schemes); anything not here
/// can be added in JARVIS's settings, or opened by a Shortcut.
public enum AppCatalog {
    public static let apps: [AppLink] = [
        // Apple's own
        AppLink(name: "Calendar", urls: ["calshow://"], aliases: ["calender", "my calendar"]),
        AppLink(name: "Clock", urls: ["clock-alarm://"], aliases: ["alarm clock", "clock app"]),
        AppLink(name: "Photos", urls: ["photos-redirect://"], aliases: ["gallery", "pictures", "camera roll", "my photos"]),
        AppLink(name: "Messages", urls: ["sms:"], aliases: ["imessage", "texts", "text messages", "message"]),
        AppLink(name: "Mail", urls: ["message://"], aliases: ["email", "e-mail", "apple mail", "emails"]),
        AppLink(name: "Phone", urls: ["mobilephone://"], aliases: ["dialer", "calls", "recents", "phone app"]),
        AppLink(name: "Maps", urls: ["maps://"], aliases: ["apple maps", "map"]),
        AppLink(name: "Music", urls: ["music://"], aliases: ["apple music"]),
        AppLink(name: "Notes", urls: ["mobilenotes://"], aliases: ["note", "apple notes"]),
        AppLink(name: "Reminders", urls: ["x-apple-reminderkit://"], aliases: ["reminder", "my reminders"]),
        AppLink(name: "Safari", urls: ["x-safari-https://www.google.com", "https://www.google.com"], aliases: ["browser", "internet", "the web"]),
        AppLink(name: "Settings", urls: ["App-prefs:", "app-settings:"], aliases: ["setting", "preferences", "iphone settings"]),
        AppLink(name: "App Store", urls: ["itms-apps://"], aliases: ["appstore"]),
        AppLink(name: "FaceTime", urls: ["facetime://"], aliases: ["face time"]),
        AppLink(name: "Weather", urls: ["weather://"]),
        AppLink(name: "Wallet", urls: ["shoebox://"], aliases: ["apple pay", "apple wallet"]),
        AppLink(name: "Files", urls: ["shareddocuments://"], aliases: ["my files"]),
        AppLink(name: "Shortcuts", urls: ["shortcuts://"]),
        AppLink(name: "Health", urls: ["x-apple-health://"], aliases: ["apple health"]),
        AppLink(name: "Podcasts", urls: ["podcasts://"]),
        AppLink(name: "Books", urls: ["ibooks://"], aliases: ["apple books", "ibooks"]),
        AppLink(name: "Home", urls: ["com.apple.home://"], aliases: ["home app", "smart home"]),
        AppLink(name: "Find My", urls: ["findmy://"], aliases: ["find my iphone", "findmy"]),
        AppLink(name: "TV", urls: ["videos://"], aliases: ["apple tv"]),
        AppLink(name: "News", urls: ["applenews://"], aliases: ["apple news"]),
        // Others
        AppLink(name: "WhatsApp", urls: ["whatsapp://"], aliases: ["whats app", "what's app"]),
        AppLink(name: "Instagram", urls: ["instagram://app"], aliases: ["insta", "ig"]),
        AppLink(name: "YouTube", urls: ["youtube://"], aliases: ["you tube"]),
        AppLink(name: "YouTube Music", urls: ["youtubemusic://"], aliases: ["yt music"]),
        AppLink(name: "Spotify", urls: ["spotify://"]),
        AppLink(name: "Snapchat", urls: ["snapchat://"], aliases: ["snap"]),
        AppLink(name: "TikTok", urls: ["snssdk1233://", "tiktok://"], aliases: ["tik tok"]),
        AppLink(name: "Telegram", urls: ["tg://"]),
        AppLink(name: "X", urls: ["twitter://"], aliases: ["twitter"]),
        AppLink(name: "Facebook", urls: ["fb://"], aliases: ["fb"]),
        AppLink(name: "Messenger", urls: ["fb-messenger://"], aliases: ["facebook messenger"]),
        AppLink(name: "Threads", urls: ["barcelona://"]),
        AppLink(name: "Gmail", urls: ["googlegmail://"], aliases: ["google mail"]),
        AppLink(name: "Google Maps", urls: ["comgooglemaps://"]),
        AppLink(name: "Google", urls: ["google://"], aliases: ["google app"]),
        AppLink(name: "Chrome", urls: ["googlechrome://"], aliases: ["google chrome"]),
        AppLink(name: "Google Drive", urls: ["googledrive://"], aliases: ["drive"]),
        AppLink(name: "Netflix", urls: ["nflx://"]),
        AppLink(name: "Discord", urls: ["discord://"]),
        AppLink(name: "Signal", urls: ["sgnl://"]),
        AppLink(name: "Slack", urls: ["slack://"]),
        AppLink(name: "Reddit", urls: ["reddit://"]),
        AppLink(name: "Pinterest", urls: ["pinterest://"]),
        AppLink(name: "LinkedIn", urls: ["linkedin://"], aliases: ["linked in"]),
        AppLink(name: "Twitch", urls: ["twitch://"]),
        AppLink(name: "Uber", urls: ["uber://"]),
        AppLink(name: "Waze", urls: ["waze://"]),
        AppLink(name: "Shazam", urls: ["shazam://"]),
        AppLink(name: "Outlook", urls: ["ms-outlook://"]),
        AppLink(name: "Teams", urls: ["msteams://"], aliases: ["microsoft teams"]),
        AppLink(name: "Zoom", urls: ["zoomus://"]),
        AppLink(name: "Amazon", urls: ["com.amazon.mobile.shopping://"]),
        AppLink(name: "ChatGPT", urls: ["chatgpt://"], aliases: ["chat gpt"]),
        AppLink(name: "Claude", urls: ["claude://"]),
        AppLink(name: "PayPal", urls: ["paypal://"]),
        AppLink(name: "Venmo", urls: ["venmo://"]),
        AppLink(name: "Duolingo", urls: ["duolingo://"]),
    ]

    /// "The WhatsApp app" -> "whatsapp".
    public static func key(_ name: String) -> String {
        var text = name.lowercased().replacingOccurrences(of: "’", with: "'")
        text = Rx.replace("^(?:the|my)\\s+", in: text, with: "")
        text = Rx.replace("\\s+(?:app|application|apps)$", in: text, with: "")
        return text.filter { $0.isLetter || $0.isNumber }
    }

    /// The app for a spoken name; the owner's own links (from settings) win over the built-in ones.
    public static func find(_ spoken: String, extra: [AppLink] = []) -> AppLink? {
        let wanted = key(spoken)
        guard !wanted.isEmpty else { return nil }
        let all = extra + apps
        if let exact = all.first(where: { link in ([link.name] + link.aliases).contains { key($0) == wanted } }) {
            return exact
        }
        guard wanted.count >= 4 else { return nil }
        return all.first(where: { link in
            ([link.name] + link.aliases).contains { name in
                let known = key(name)
                return known.count >= 4 && (known.hasPrefix(wanted) || wanted.hasPrefix(known))
            }
        })
    }

    /// The owner's own apps from settings, one per line: "Canvas = canvas-student://".
    public static func parseCustom(_ text: String) -> [AppLink] {
        text.split(whereSeparator: \.isNewline).compactMap { line in
            let parts = line.split(separator: "=", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
            guard parts.count == 2, !parts[0].isEmpty, parts[1].contains(":") else { return nil }
            return AppLink(name: parts[0], urls: [parts[1]])
        }
    }
}

/// Phone numbers for WhatsApp links, which need the country code and nothing else ("96599991234").
public enum PhoneNumbers {
    public static func international(_ raw: String, defaultCountryCode: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        var digits = String(trimmed.filter { $0.isASCII && $0.isNumber })
        let country = String(defaultCountryCode.filter { $0.isASCII && $0.isNumber })
        if trimmed.hasPrefix("+") {
            return digits.count >= 7 ? digits : nil
        }
        if digits.hasPrefix("00") {
            digits.removeFirst(2)
            return digits.count >= 7 ? digits : nil
        }
        guard digits.count >= 6 else { return nil }
        if !country.isEmpty && digits.hasPrefix(country) && digits.count >= country.count + 8 {
            return digits
        }
        if digits.hasPrefix("0") { digits.removeFirst() }
        return country + digits
    }

    /// The dialling code for a region ("US" -> "1"), for numbers saved without one.
    public static func countryCode(region: String?) -> String {
        let codes: [String: String] = [
            "US": "1", "CA": "1", "KW": "965", "SA": "966", "AE": "971", "QA": "974", "BH": "973", "OM": "968",
            "EG": "20", "JO": "962", "LB": "961", "IQ": "964", "SY": "963", "TR": "90", "GB": "44", "IE": "353",
            "DE": "49", "FR": "33", "IN": "91", "PK": "92", "PH": "63", "AU": "61", "MX": "52", "MA": "212",
        ]
        return codes[(region ?? "US").uppercased()] ?? "1"
    }
}
