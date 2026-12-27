import Foundation

// What the server answers (src/Jarvis.Server/PhoneApi.cs). Something that wasn't measured is nil, and is shown as that.

struct PhoneState: Decodable {
    struct Last: Decodable { let heard: String?; let reply: String?; let problem: String?; let at: String?; let pictures: [Shown]?; let steps: [Step]? }
    /// A picture he was asked to show: its number here, the picture itself from /phone/picture.
    struct Shown: Decodable, Equatable, Identifiable { let id: String; let source: String; let caption: String; let taken: String; let jpeg: String? }
    /// "done", "failed", "asked" (waits for an answer) or "left" (not started).
    struct Step: Decodable, Equatable { let asked: String; let status: String; let say: String }
    struct Doing: Decodable, Equatable { let step: Int; let of: Int; let what: String }
    let state: String
    let turn: Int
    let looking: Bool?
    let speaking: Bool?
    let live: [String]?
    let liveUntil: String?
    let doing: Doing?
    let voiceProblem: String?
    let notices: Int?
    let last: Last
    /// Open this camera live, once for each n.
    struct Video: Decodable, Equatable { let n: Double; let camera: String; let role: String; let name: String }
    let video: Video?
}

struct About: Decodable, Equatable {
    struct Output: Decodable, Equatable, Identifiable { let id: String; let name: String; let kind: String; let available: Bool; let problem: String? }
    let api: Int
    let version: String
    let `private`: Bool
    let now: String
    let zone: String
    let owner: String
    let model: String
    let vision: Bool
    let listenMode: String
    let pictures: Bool?
    let video: Bool?
    let outputs: [Output]
}

struct Empty: Decodable {}

/// The TV as it reports itself. "say" and "ok" are about what was just asked.
struct Tv: Decodable {
    struct Input: Decodable { let port: Int; let computer: String; let name: String; let seen: Bool }
    let say: String?
    let ok: Bool?
    let paired: Bool
    let name: String
    let connected: Bool
    let problem: String?
    let on: Bool?
    let front: String?
    let volume: Int?
    let volumeMax: Int
    let muted: Bool
    let active: String
    let activeName: String
    let confirmed: Bool
    let controlsActive: Bool
    let heard: Bool?
    let inputs: [Input]
    let apps: [String]
    struct Kind: Decodable, Identifiable, Hashable { let id: String; let name: String; let paired: Bool; let connected: Bool }
    /// The TV tells which input is on: then it's a fact, not something to ask.
    let reportsInput: Bool?
    let sets: [Kind]?
}

struct HistoryReply: Decodable { let sessions: [PastSession] }
struct PastSession: Decodable, Identifiable, Hashable {
    struct Turn: Decodable, Hashable { let at: String; let said: String; let reply: String }
    let name: String?
    let started: String
    let ended: String
    let turns: [Turn]
    var id: String { started }
    var title: String { name ?? turns.first?.said ?? "" }
}

struct Camera: Decodable, Identifiable, Hashable {
    let id: String
    let role: String
    let name: String
    let place: String
    let connected: Bool
    let problem: String?
    var title: String { "\(name)\(place.isEmpty ? "" : " · PC")" }
    var faces: String { role == "user" ? "Facing you" : "Facing your desk" }
}
struct CamerasReply: Decodable { let enabled: Bool; let ready: Bool; let problem: String?; let model: String; let cameras: [Camera] }
struct PictureReply: Decodable { let taken: String; let camera: Camera; let jpeg: String }
struct LiveReply: Decodable { let say: String?; let problem: String?; let live: [String]; let until: String? }

/// The microphone and the speakers on Server 2.
struct Room: Decodable {
    struct Mic: Decodable, Identifiable, Hashable { let id: String; let name: String; let webcam: Bool }
    struct Speaker: Decodable, Hashable { let name: String; let current: Bool }
    let mode: String
    let microphone: String?
    let hearing: Bool
    let problem: String?
    let echoCancelled: Bool
    let wakeReady: Bool
    let wakeProblem: String?
    let conversation: Bool
    let level: Double?
    let voiceSamples: Int?
    let lastWake: String?
    let desktop: Bool
    let microphoneId: String?
    let microphones: [Mic]
    let outputs: [Speaker]
    let volume: Double?
    let sensitivity: String
    let conversationSeconds: Double
    let interrupt: Bool
    let voiceOnly: Bool
    let problemChange: String?
    var speaker: String? { outputs.first { $0.current }?.name }
}
struct LookReply: Decodable { let answer: String; let problem: String?; let taken: String?; let camera: Camera?; let jpeg: String? }

struct DevicesReply: Decodable {
    struct PC: Decodable { let linked: Bool; let name: String; let online: Bool; let canWake: Bool }
    struct Home: Decodable, Identifiable { let id: String; let name: String; let kind: String; let room: String }
    let devices: [Machine]
    let pc: PC
    let home: [Home]
}
struct Machine: Decodable, Identifiable, Hashable { let id: String; let name: String; let kind: String; let role: String; let `self`: Bool; let control: Bool }

struct MachineState: Decodable {
    struct GPU: Decodable { let name: String; let percent: Double?; let temp: Double?; let vramUsed: Double?; let vramTotal: Double? }
    struct Disk: Decodable { let name: String; let used: Double?; let total: Double?; let free: Double? }
    struct Container: Decodable, Identifiable, Hashable { let id: String; let name: String; let state: String; let health: String; let status: String; let cpu: Double?; let mem: Double? }
    struct Process: Decodable { let name: String; let mem: Double?; let cpu: Double? }
    struct Service: Decodable { let name: String; let ok: Bool; let detail: String }
    struct Reading: Decodable {
        let cpu, cpuTemp, memUsed, memTotal, swapUsed, swapTotal, netIn, netOut, uptime: Double?
        let gpu: GPU?
        let disks: [Disk]?
        let containers: [Container]?
        let failedUnits: [String]?
        let alarms: [String]?
        let processes: [Process]?
    }
    let id: String
    let measured: String
    let online: Bool
    let problem: String?
    let maintenanceUntil: String?
    struct Upkeep: Decodable { let updates: Int?; let restart: Bool; let backup: String? }
    let upkeep: Upkeep?
    let services: [Service]?
    let reading: Reading?
}

struct AlertsReply: Decodable {
    struct Incident: Decodable, Identifiable { let id: String; let device: String; let deviceName: String; let title: String; let level: String; let open: Bool; let started: String; let ended: String?; let what: String; let why: String; let `do`: String; let known: Bool }
    struct Notice: Decodable, Identifiable { let id: String; let title: String; let body: String; let made: String; let arrived: Bool; let problem: String }
    let lastRound: String?
    let delivery: String
    let phones: Int
    let mutedUntil: String?
    let incidents: [Incident]
    let notices: [Notice]
}

struct DayTask: Decodable, Identifiable, Hashable {
    struct Step: Decodable, Hashable { let title: String; let done: Bool }
    let id: String
    let title: String
    let priority: Int
    let due: String?
    let atTime: Bool
    let overdue: Bool
    let done: Bool
    let repeats: Bool
    let steps: [Step]
}

struct AgendaItem: Decodable, Identifiable, Hashable {
    struct Rule: Decodable, Hashable { let device: String; let metric: String; let below: Bool; let value: Double; let minutes: Int }
    let id: String
    let kind: String
    let text: String
    let name: String
    let when: String
    let due: String?
    let paused: Bool
    let onlyProblems: Bool
    let automatic: Bool
    let canRun: Bool
    let minutes: Int
    let monthDay: Int
    let days: [Int]
    let rule: Rule?
    let last: String?
    let lastOk: Bool?
}

struct AgendaReply: Decodable { let state: String; let now: String; let google: Bool; let canvas: Bool; let city: String; let tasks: [DayTask]; let finished: [DayTask]; let reminders: [AgendaItem] }

/// One part of the day. "state": ok, off (not connected) or failed.
struct DayPart: Decodable {
    struct Item: Decodable, Hashable { let title: String; let text: String?; let source: String?; let link: String?; let date: String?; let at: String?; let allDay: Bool? }
    let state: String
    let say: String?
    let more: String?
    let place: String?
    let account: String?
    let count: Int?
    let items: [Item]?
}

struct ManageReply: Decodable {
    struct Run: Decodable, Hashable { let name: String; let kind: String; let at: String; let ok: Bool; let said: String }
    struct Fact: Decodable, Identifiable, Hashable { let id: String; let text: String; let category: String?; let created: String }
    struct Tell: Decodable, Identifiable { let id: String; let name: String; let what: String; let on: Bool }
    struct Metric: Decodable, Identifiable, Hashable { let id: String; let name: String; let unit: String }
    struct Named: Decodable, Identifiable, Hashable { let id: String; let name: String }
    struct Routine: Decodable, Hashable { let name: String; let steps: [String] }
    let problem: String?
    let now: String
    let zone: String
    let city: String
    let items: [AgendaItem]
    let history: [Run]
    let memory: [Fact]
    let tells: [Tell]
    let quietFrom: String
    let quietTo: String
    let mostPerDay: Int
    let hushed: Int
    let aloud: Bool
    let metrics: [Metric]
    let machines: [Named]
    let routines: [Routine]
    let sections: [String]
    let briefings: [String: [String]]
}

struct WorkflowsReply: Decodable {
    let online: Bool
    let say: String?
    let problem: String?
    let workflows: [Workflow]
}
struct Workflow: Decodable, Identifiable, Hashable {
    struct Parameter: Decodable, Hashable, Identifiable { let name: String; let type: String; let required: Bool; let standard: String?; let options: [String]; var id: String { name } }
    let id: String
    let name: String
    let description: String
    let enabled: Bool
    let permission: String
    let last: String?
    let lastOk: Bool?
    let parameters: [Parameter]
}

/// The server's own clock, as it was written: a time here is never moved to the iPhone's time zone, so 8 o'clock there is 8 o'clock here.
enum Wall {
    static let zone = TimeZone(identifier: "GMT")!
    static let calendar: Calendar = { var c = Calendar(identifier: .gregorian); c.timeZone = zone; return c }()

    private static func formatter(_ format: String) -> DateFormatter {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.calendar = calendar
        f.timeZone = zone
        f.dateFormat = format
        return f
    }
    private static let full = formatter("yyyy-MM-dd'T'HH:mm:ss"), short = formatter("yyyy-MM-dd'T'HH:mm"), clock = formatter("h:mm a"), exact = formatter("h:mm:ss a"),
                       weekday = formatter("EEEE"), day = formatter("d MMM"), year = formatter("d MMM yyyy"), head = formatter("EEEE, d MMMM"), monthName = formatter("MMMM yyyy"), said = formatter("MMMM d 'at' h:mm a")

    static func date(_ text: String?) -> Date? { text.flatMap { full.date(from: $0) ?? short.date(from: $0) } }
    static func write(_ date: Date) -> String { short.string(from: date) }
    static func time(_ text: String?) -> String { date(text).map(clock.string) ?? "" }
    static func exactTime(_ text: String?) -> String { date(text).map(exact.string) ?? "" }
    static func heading(_ text: String?) -> String { date(text).map(head.string) ?? "" }

    static func month(_ date: Date) -> String { monthName.string(from: date) }
    static func short(_ date: Date) -> String { day.string(from: date) }
    /// As he'd say it to Jarvis: "January 4 at 9:45 AM".
    static func spoken(_ date: Date) -> String { said.string(from: date) }

    /// "Today", "Tomorrow", "Monday" within a week, "3 Jan" otherwise.
    static func dayName(_ text: String?, now: String?) -> String {
        guard let at = date(text) else { return "" }
        guard let now = date(now) else { return day.string(from: at) }
        switch calendar.dateComponents([.day], from: calendar.startOfDay(for: now), to: calendar.startOfDay(for: at)).day ?? 0 {
        case 0: return "Today"
        case 1: return "Tomorrow"
        case -1: return "Yesterday"
        case 2...6: return weekday.string(from: at)
        default: return (calendar.isDate(at, equalTo: now, toGranularity: .year) ? day : year).string(from: at)
        }
    }

    static func moment(_ text: String?, now: String?) -> String { date(text) == nil ? "" : "\(dayName(text, now: now)), \(time(text))" }
}
