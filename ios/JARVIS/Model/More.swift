import Foundation

// What Server 2 answers since version 2.1 of the app (src/Jarvis.Server/PhoneMore.cs).

/// Whether it was done, and what he says about it.
struct Said: Decodable { let ok: Bool?; let say: String?; let text: String? }

struct CanvasStatus: Decodable, Equatable {
    /// off, upcoming, empty, no_courses, break, invalid, revoked, network or failed.
    let state: String
    let linked: Bool
    let connected: Bool
    let say: String
    let detail: String
    let synced: String?
    var symbol: String {
        switch state {
        case "upcoming", "empty", "no_courses": return "checkmark.circle"
        case "break": return "beach.umbrella"
        case "network": return "wifi.slash"
        case "off": return "link"
        default: return "exclamationmark.triangle"
        }
    }
}

struct AccountsReply: Decodable {
    struct Account: Decodable, Identifiable, Equatable { let id: String; let provider: String; let name: String; let address: String; let write: Bool; let notify: Bool; let problem: String? }
    let ok: Bool?
    let say: String?
    let googleReady: Bool
    let microsoftReady: Bool
    let canvas: CanvasStatus
    let accounts: [Account]
}
struct SignInReply: Decodable { let ok: Bool; let say: String?; let url: String?; let scheme: String? }

struct MailHead: Decodable, Identifiable, Hashable {
    let account: String
    let id: String
    let from: String
    let address: String
    let subject: String
    let snippet: String
    let at: String
    let unread: Bool
    let important: Bool
    let attachments: Bool
}
struct MailReply: Decodable {
    struct Box: Decodable, Identifiable, Hashable { let id: String; let name: String; let address: String; let write: Bool; let problem: String?; let unread: Int? }
    let items: [MailHead]
    let problem: String?
    let accounts: [Box]
}
struct MailWhole: Decodable {
    struct File: Decodable, Hashable { let name: String; let type: String; let bytes: Int64 }
    let from: String
    let address: String
    let subject: String
    let at: String
    let to: String
    let text: String
    let files: [File]
}

struct CalendarReply: Decodable {
    struct Source: Decodable, Identifiable, Hashable { let id: String; let name: String; let account: String; let write: Bool }
    let now: String
    let zone: String
    let canvas: CanvasStatus
    let problem: String?
    let calendars: [Source]
    let items: [CalEntry]
}
/// Kind: event, assignment or task. Times are the server's own clock.
struct CalEntry: Decodable, Identifiable, Hashable {
    let id: String
    let calendar: String
    let calendarName: String
    let title: String
    let start: String?
    let end: String?
    let allDay: Bool
    let place: String
    let kind: String
}

struct NoticesReply: Decodable {
    struct Notice: Decodable, Identifiable, Hashable {
        let id: String
        let title: String
        let body: String
        let details: String
        let group: String
        let urgent: Bool
        let made: String
        let read: Bool
        let delivered: String
        let link: String
    }
    let now: String
    let unread: Int
    let mutedUntil: String?
    let appleKey: Bool
    let applePhones: Int
    let webPhones: Int
    let inAppOnly: [String]
    let groups: [String]
    let items: [Notice]
}

struct ComputersReply: Decodable {
    /// Paired: false for a machine that's only watched. Agent: its version, when there is one.
    struct Computer: Decodable, Identifiable, Hashable {
        struct Screen: Decodable, Hashable { let virtual: Bool? }
        let id: String; let name: String; let kind: String; let online: Bool; let control: Bool; let active: Bool; let detail: String
        let platform: String?; let paired: Bool?; let production: Bool?; let canWake: Bool?; let seen: String?; let agent: String?
        let abilities: [String]?; let screens: [Screen]?
    }
    struct Screen: Decodable { let paired: Bool; let connected: Bool; let on: Bool?; let name: String }
    let ok: Bool?
    let say: String?
    let active: String
    let activeName: String
    let computers: [Computer]
    let tv: Screen
}

struct DesktopReply: Decodable {
    struct Window: Decodable, Identifiable, Hashable { let id: String; let app: String; let title: String; let focused: Bool; let minimized: Bool; let fullscreen: Bool }
    struct Program: Decodable, Identifiable, Hashable { let id: String; let name: String }
    struct Did: Decodable, Hashable { let at: String; let what: String; let ok: Bool; let result: String; let device: String }
    let ok: Bool?
    let say: String?
    let reachable: Bool
    let locked: Bool
    let problem: String?
    let busy: Bool
    let name: String?
    /// The camera id of its live screen, when it can show one.
    let live: String?
    let windows: [Window]
    let apps: [Program]
    let history: [Did]
}
struct ScreenReply: Decodable { let taken: String; let jpeg: String }
struct FolderReply: Decodable {
    struct Item: Decodable, Hashable { let name: String; let folder: Bool; let bytes: Int64?; let changed: String }
    let ok: Bool
    let say: String?
    let path: String?
    let more: Int?
    let items: [Item]?
}

struct ChartReply: Decodable {
    struct Point: Decodable { let at: String; let cpu: Double?; let temp: Double?; let memory: Double?; let swap: Double?; let gpu: Double?; let gpuTemp: Double?; let vram: Double?; let disk: Double? }
    let points: [Point]
}
struct LimitsReply: Decodable {
    struct Limit: Decodable, Identifiable, Hashable { let kind: String; let name: String; let unit: String; let low: Double; let high: Double; let warn: Double; let minutes: Double; let own: Bool; var id: String { kind } }
    let ok: Bool?
    let say: String?
    let limits: [Limit]
}
struct SeenReply: Decodable {
    struct Item: Decodable, Hashable { let at: String; let said: String }
    let items: [Item]
    let days: Int
}
