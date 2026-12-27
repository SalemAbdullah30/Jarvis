import Observation
import SwiftUI

// His devices as Server 2 has them. The app keeps no list, name, address or limit of its own: what isn't in an answer isn't shown.

/// An answer that may instead ask first: nothing was done yet, and the same again with "confirmed" does it.
struct Answered<T: Decodable>: Decodable {
    let confirm: Bool
    let say: String?
    let value: T?
    private enum Key: String, CodingKey { case confirm, say }
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: Key.self)
        confirm = try c.decodeIfPresent(Bool.self, forKey: .confirm) ?? false
        say = try c.decodeIfPresent(String.self, forKey: .say)
        value = confirm ? nil : try T(from: decoder)
    }
}

/// GET and POST /phone/home.
struct House: Decodable {
    struct Thing: Decodable, Hashable, Identifiable {
        let id: String; let name: String; let kind: String; let room: String
        let on: Bool?; let level: Int?; let color: String?; let kelvin: Int?; let problem: String?
    }
    let ok: Bool?
    let say: String?
    let devices: [Thing]
}

/// What "pair" gives: a code that lets one computer in, and where the agent is fetched from.
struct AgentCode: Decodable {
    /// Written by Server 2 when it knows how; otherwise the app shows the way of docs/DEVICE_AGENTS.md.
    struct Way: Decodable { let platform: String; let steps: [String]?; let command: String?; let url: String?; let available: Bool?; let problem: String? }
    let code: String
    let seconds: Int
    let port: Int?
    let addresses: [String]?
    let install: [Way]?
}

// The rest is asked for and used only when Server 2 has it (docs/APP_DEVICES_API.md). An older one answers "not found", and the app says what can't be done yet.

/// GET /phone/integrations: the kinds of device that can be added, each telling how.
struct Integrations: Decodable {
    struct Field: Decodable, Hashable, Identifiable { let key: String; let label: String; let kind: String?; let required: Bool?; let hint: String?; let options: [String]?; var id: String { key } }
    struct One: Decodable, Hashable, Identifiable {
        let id: String; let name: String; let category: String; let detail: String?
        let discover: Bool; let available: Bool; let problem: String?
        let fields: [Field]?; let steps: [String]?
    }
    struct Found: Decodable, Hashable, Identifiable { let key: String; let integration: String; let name: String; let category: String; let detail: String?; let known: Bool?; var id: String { key } }
    let integrations: [One]
}
struct FoundReply: Decodable { let ok: Bool?; let say: String?; let found: [Integrations.Found]? }
/// Step: code (he types what the device shows), button (he presses something on it), done.
struct AddStep: Decodable { let ok: Bool?; let say: String?; let step: String?; let pairing: String?; let prompt: String?; let device: String? }

/// GET /phone/registry: what he set about each device, by the app's own ids ("computer:ID", "home:ID", …).
struct Registry: Decodable {
    struct Permission: Decodable, Hashable, Identifiable { let id: String; let name: String; let detail: String?; let allowed: Bool; let locked: Bool? }
    struct Item: Decodable, Hashable { let id: String; let icon: String?; let room: String?; let permissions: [Permission]?; let can: [String]? }
    let ok: Bool?
    let say: String?
    let rooms: [String]
    let devices: [Item]
}
struct ChecksReply: Decodable {
    struct Check: Decodable, Hashable { let name: String; let ok: Bool; let detail: String? }
    let ok: Bool?
    let say: String?
    let checks: [Check]?
}

enum GadgetKind: String, CaseIterable, Identifiable {
    case ubuntu, windows, tv, light, plug, camera, speaker, hub, other
    var id: String { rawValue }
    /// Kinds that don't exist yet come under "other", with the name Server 2 gives them.
    init(_ name: String) { self = GadgetKind(rawValue: name) ?? (name == "linux" ? .ubuntu : .other) }
    var title: String {
        switch self {
        case .ubuntu: "Ubuntu or Linux computer"
        case .windows: "Windows computer"
        case .tv: "Smart TV"
        case .light: "Smart light"
        case .plug: "Smart plug"
        case .camera: "Camera"
        case .speaker: "Speaker"
        case .hub: "Smart home hub"
        case .other: "Something else"
        }
    }
    var plural: String {
        switch self { case .ubuntu, .windows: "Computers"; case .tv: "TVs"; case .light: "Lights"; case .plug: "Plugs"; case .camera: "Cameras"; case .speaker: "Speakers"; case .hub: "Hubs"; case .other: "Other" }
    }
    var symbol: String {
        switch self { case .ubuntu: "server.rack"; case .windows: "desktopcomputer"; case .tv: "tv"; case .light: "lightbulb"; case .plug: "powerplug"; case .camera: "web.camera"; case .speaker: "hifispeaker"; case .hub: "homekit"; case .other: "square.grid.2x2" }
    }
}

/// One registered device, whichever part of Server 2 looks after it.
struct Gadget: Identifiable, Hashable {
    enum Source: Hashable { case computer(ComputersReply.Computer), tv(Tv.Kind), camera(Camera), speaker(Room.Speaker), home(House.Thing) }
    let id: String
    let name: String
    let kind: GadgetKind
    /// Nil: Server 2 can't tell.
    let online: Bool?
    let status: String
    let abilities: [String]
    let source: Source
    /// His own settings for it, where Server 2 keeps them.
    var extra: Registry.Item?

    var symbol: String { if let mine = extra?.icon, UIImage(systemName: mine) != nil { return mine }; return kind.symbol }
    var room: String { if let mine = extra?.room, !mine.isEmpty { return mine }; if case .home(let h) = source { return h.room }; return "" }
    /// What can be done to it here. Computers have it all today; the rest only what Server 2 says.
    func can(_ what: String) -> Bool {
        if extra?.can?.contains(what) == true { return true }
        if case .computer(let c) = source { return (what == "rename" || what == "remove") && c.paired == true }
        return false
    }

    static func ability(_ id: String) -> String {
        switch id {
        case "windows": "Open, move and close windows"
        case "place": "Put windows in a place"
        case "workspaces": "Workspaces"
        case "input": "Mouse and keyboard"
        case "read_screen": "Read what's on the screen"
        case "ocr": "Read text in pictures"
        case "clipboard": "Clipboard"
        case "sound": "Volume"
        case "media": "Play and pause"
        case "files": "Files and folders"
        case "web": "Browser tabs"
        case "commands": "Commands, after your yes"
        case "halt": "Emergency stop"
        case "live": "Live screen"
        case "power": "Restart, sleep and shut down"
        case "health": "Health"
        case "cameras": "Its cameras"
        default: id.replacingOccurrences(of: "_", with: " ").capitalized
        }
    }
}

@MainActor @Observable
final class Gadgets {
    private(set) var all: [Gadget] = []
    private(set) var computers: ComputersReply?
    private(set) var tv: Tv?
    private(set) var catalog: [Integrations.One] = []
    /// Nil until Server 2 has said whether it can.
    private(set) var hasCatalog: Bool?
    private(set) var registry: Registry?
    private(set) var hasRegistry: Bool?
    private(set) var problem: String?
    private(set) var loaded = false
    @ObservationIgnored private var asked = -1

    /// Agents and codes came with server version 3.5; an earlier one doesn't say which system a computer has.
    var takesAgents: Bool { computers?.computers.contains { $0.platform != nil } == true }

    func load(_ model: AppModel) async {
        guard model.ready else { return }
        if asked != model.connections { asked = model.connections; (hasCatalog, hasRegistry) = (nil, nil) }
        async let c: ComputersReply = model.get("/phone/computers")
        async let t: Tv? = try? model.get("/phone/tv")
        async let v: CamerasReply? = try? model.get("/phone/cameras")
        async let h: House? = try? model.get("/phone/home", timeout: 25)
        async let r: Room? = try? model.get("/phone/audio")
        if hasCatalog != false {
            do { let now: Integrations = try await model.get("/phone/integrations"); (catalog, hasCatalog) = (now.integrations, true) }
            catch LinkError.tooOld { (catalog, hasCatalog) = ([], false) } catch { }
        }
        if hasRegistry != false {
            do { registry = try await model.get("/phone/registry"); hasRegistry = true }
            catch LinkError.tooOld { (registry, hasRegistry) = (nil, false) } catch { }
        }
        do { computers = try await c; problem = nil; model.computer = computers?.activeName } catch is CancellationError { return } catch { problem = error.localizedDescription }
        if let now = await t { tv = now }
        let (cameras, house, room) = (await v, await h, await r)
        if let room { model.room = room }

        var some: [Gadget] = (computers?.computers ?? []).map { c in
            Gadget(id: "computer:\(c.id)", name: c.name, kind: c.platform == "windows" || c.kind == "pc" ? .windows : .ubuntu, online: c.online, status: c.detail, abilities: c.abilities ?? [], source: .computer(c))
        }
        some += (tv?.sets ?? []).filter(\.paired).map { set in
            Gadget(id: "tv:\(set.id)", name: set.connected ? tv?.name ?? set.name : set.name, kind: .tv, online: set.connected, status: !set.connected ? "Paired, not reachable now" : tv?.on == true ? tv?.front.map { "Showing \($0)" } ?? "On" : "Off", abilities: [], source: .tv(set))
        }
        // A computer's own cameras come with it; this is every camera he can look through.
        some += (cameras?.cameras ?? []).map { Gadget(id: "camera:\($0.id)", name: $0.name, kind: .camera, online: $0.connected, status: $0.problem ?? ($0.connected ? $0.faces : "Not connected"), abilities: [], source: .camera($0)) }
        some += (room?.outputs ?? []).map { Gadget(id: "speaker:\($0.name)", name: $0.name.prefix(1).uppercased() + $0.name.dropFirst(), kind: .speaker, online: true, status: $0.current ? "In use" : "Available", abilities: [], source: .speaker($0)) }
        some += (house?.devices ?? []).map { d in
            Gadget(id: "home:\(d.id)", name: d.name, kind: GadgetKind(d.kind), online: d.problem == nil ? d.on != nil ? true : nil : false, status: d.problem.map { $0.prefix(1).uppercased() + $0.dropFirst() } ?? (d.on == true ? d.level.map { "On, \($0) percent" } ?? "On" : d.on == false ? "Off" : "It doesn't say"), abilities: [], source: .home(d))
        }
        let mine = Dictionary((registry?.devices ?? []).map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
        all = some.map { var g = $0; g.extra = mine[g.id]; return g }
        loaded = computers != nil
    }

    func find(_ id: String) -> Gadget? { all.first { $0.id == id } }

    /// Whether something of this kind can be added now, and if not, why.
    func adds(_ kind: GadgetKind) -> String? {
        if catalog.contains(where: { GadgetKind($0.category) == kind && $0.available }) { return nil }
        switch kind {
        case .ubuntu, .windows: return takesAgents ? nil : "Needs a newer Jarvis on Server 2"
        case .tv: return tv?.sets?.isEmpty == false ? nil : "Needs a newer Jarvis on Server 2"
        case .camera, .speaker: return nil
        default: return catalog.first { GadgetKind($0.category) == kind }?.problem ?? "Server 2 can't add these yet"
        }
    }
}
