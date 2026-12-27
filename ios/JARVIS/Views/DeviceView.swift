import SwiftUI

struct GadgetRow: View {
    var gadget: Gadget

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: gadget.symbol).frame(width: 26).foregroundStyle(gadget.online == false ? .secondary : Theme.accent)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) { Text(gadget.name); StatusDot(color: gadget.online == nil ? .secondary : gadget.online! ? Theme.good : Theme.bad) }
                Text([gadget.room, gadget.status].filter { !$0.isEmpty }.joined(separator: " · ")).font(.caption).foregroundStyle(.secondary).lineLimit(2)
            }
        }
        .accessibilityElement(children: .combine).accessibilityValue(gadget.online == nil ? "" : gadget.online! ? "Online" : "Offline")
    }
}

/// One device: its controls, what it can and may do, and what to do when it doesn't work.
struct DeviceView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var gadgets: Gadgets
    var id: String
    @State private var said: String?
    @State private var problem: String?
    @State private var busy = false
    @State private var name = ""
    @State private var naming = false
    @State private var arranging = false
    @State private var pairing = false
    @State private var asks: Asks?

    /// Something Server 2 wants a yes to, in its own words.
    struct Asks: Identifiable { let id = UUID(); let say: String; let path: String; let body: [String: Any] }

    var body: some View {
        List {
            if let g = gadgets.find(id) {
                Section {
                    GadgetRow(gadget: g).row()
                    if let said { Text(said).font(.subheadline).row() }
                    if let problem { ProblemRow(text: problem).row() }
                }
                controls(g)
                if !g.abilities.isEmpty { Section("What it can do") { ForEach(g.abilities, id: \.self) { Label(Gadget.ability($0), systemImage: "checkmark").foregroundStyle(.secondary).row() } } }
                permissions(g)
                manage(g)
            } else { ContentUnavailableView("This device is gone", systemImage: "questionmark.square.dashed", description: Text("It's no longer registered on Server 2.")).listRowBackground(Color.clear) }
        }
        .jarvisList().disabled(busy)
        .navigationTitle(gadgets.find(id)?.name ?? "Device").navigationBarTitleDisplayMode(.inline)
        .toolbar { if busy { ProgressView() } }
        .refreshable { await gadgets.load(model) }
        .alert("Name", isPresented: $naming) { TextField("Name", text: $name); Button("Cancel", role: .cancel) {}; Button("Save") { change("rename", ["name": name.trimmed]) } }
        .confirmationDialog(asks?.say ?? "", isPresented: .init(get: { asks != nil }, set: { if !$0 { asks = nil } }), titleVisibility: .visible, presenting: asks) { a in
            Button("Yes, do it", role: .destructive) { Task { await send(a.path, a.body.merging(["confirmed": true]) { _, new in new }) } }
        }
        .sheet(isPresented: $arranging) { if let g = gadgets.find(id) { ArrangeSheet(gadget: g, rooms: gadgets.registry?.rooms ?? []) { icon, room in change("arrange", ["icon": icon, "room": room]) } } }
        .sheet(isPresented: $pairing) { NavigationStack { AgentSetup(gadgets: gadgets, windows: gadgets.find(id)?.kind == .windows).toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close") { pairing = false } } } } }
    }

    // MARK: its own controls

    @ViewBuilder private func controls(_ g: Gadget) -> some View {
        switch g.source {
        case .computer(let c): computer(c)
        case .tv(let set): Section("Control") { NavigationLink { TvView() } label: { Label(set.connected ? "Remote" : "TV and pairing", systemImage: "av.remote") }.row() }
        case .camera(let c):
            Section {
                Button("Watch live", systemImage: "video") { model.live.open(c) }.disabled(!c.connected || model.about?.video != true).row()
                Button("Open in Vision", systemImage: "eye") { model.tab = .vision }.row()
            } header: { Text("Control") } footer: { Text("Nothing is recorded.") }
        case .speaker: Section("Where Jarvis is heard") { RoomSpeakers(problem: $problem) }
        case .home(let thing): HomeControls(thing: thing) { body in await house(body) }
        }
    }

    @ViewBuilder private func computer(_ c: ComputersReply.Computer) -> some View {
        Section("Control") {
            Button { Task { await send("/phone/computers", ["what": "select", "id": c.id]) } } label: { Label(c.active ? "Your orders go here" : "Send my orders here", systemImage: c.active ? "checkmark.circle.fill" : "arrow.right.circle") }.disabled(c.active).row()
            if c.abilities?.contains("live") == true { Button("Watch its screen live", systemImage: "play.display") { model.live.open("screen:\(c.id)", role: "", name: c.name) }.disabled(!c.online || model.about?.video != true).row() }
            if c.control { NavigationLink { DesktopView(computer: c.id, name: c.name) } label: { Label("Screen, windows and files", systemImage: "cursorarrow.rays") }.row() }
        }
        if c.canWake == true && !c.online || c.online && c.abilities?.contains("power") == true, c.paired != false {
            Section {
                if c.canWake == true, !c.online { power("Wake", "power", "wake", c) }
                if c.online, c.abilities?.contains("power") == true { power("Restart", "arrow.clockwise", "restart", c); power("Sleep", "moon", "sleep", c); power("Shut down", "power", "shutdown", c) }
            } header: { Text("Power") } footer: { if c.production == true { Text("This is a production computer: Jarvis asks before anything that could stop it.") } }
        }
        if let screens = c.screens, !screens.isEmpty { Section("Screens") { ForEach(Array(screens.enumerated()), id: \.offset) { i, s in LabeledContent("Screen \(i + 1)", value: s.virtual == true ? "Virtual, no monitor connected" : "Monitor").row() } } }
    }

    private func power(_ title: String, _ symbol: String, _ what: String, _ c: ComputersReply.Computer) -> some View { Button(title, systemImage: symbol) { Task { await send("/phone/computers", ["what": what, "id": c.id]) } }.row() }

    // MARK: permissions, names, trouble

    @ViewBuilder private func permissions(_ g: Gadget) -> some View {
        if let some = g.extra?.permissions, !some.isEmpty {
            Section {
                ForEach(some) { p in
                    Toggle(isOn: .init(get: { p.allowed }, set: { on in change("permission", ["permission": p.id, "on": on]) })) { VStack(alignment: .leading, spacing: 2) { Text(p.name); if let d = p.detail, !d.isEmpty { Text(d).font(.caption).foregroundStyle(.secondary) } } }.disabled(p.locked == true).row()
                }
            } header: { Text("What Jarvis may do here") } footer: { Text("Enforced on Server 2, not only in the app.") }
        } else if case .computer(let c) = g.source, let production = c.production {
            Section { LabeledContent("Production computer", value: production ? "Yes, he asks first" : "No").row() } header: { Text("Permissions") } footer: { Text("Chosen when the agent was installed there. Changing single permissions from the app needs an addition on Server 2.") }
        }
    }

    @ViewBuilder private func manage(_ g: Gadget) -> some View {
        Section {
            NavigationLink { CheckView(gadgets: gadgets, id: g.id) } label: { Label("Check and troubleshoot", systemImage: "stethoscope") }.row()
            if g.can("reconnect") { Button("Reconnect", systemImage: "arrow.triangle.2.circlepath") { change("reconnect", [:]) }.row() }
            if case .computer(let c) = g.source, c.paired != nil, gadgets.takesAgents { Button(c.paired == false ? "Install the agent" : "Pair again", systemImage: "link") { pairing = true }.row() }
        }
        Section {
            if g.can("rename") { Button("Rename", systemImage: "pencil") { name = g.name; naming = true }.row() }
            if g.can("arrange") { Button("Icon and room", systemImage: "square.grid.2x2") { arranging = true }.row() }
            if g.can("remove") { Button("Remove", systemImage: "trash", role: .destructive) { change("remove", [:]) }.row() }
        } footer: { if gadgets.hasRegistry == false { Text(g.can("rename") ? "Icon and room can be set once Server 2 can keep them." : "Name, icon and room can be set here once Server 2 can keep them.") } }
    }

    // MARK: asking Server 2

    /// Computers have their own requests; the rest goes to the registry.
    private func change(_ what: String, _ more: [String: Any]) {
        Task {
            if case .computer(let c)? = gadgets.find(id)?.source, what == "rename" || what == "remove" { await send("/phone/computers", ["what": what, "id": c.id].merging(more) { a, _ in a }) }
            else { await send("/phone/registry", ["what": what, "id": id].merging(more) { a, _ in a }) }
        }
    }

    private func send(_ path: String, _ body: [String: Any]) async {
        busy = true
        defer { busy = false }
        (said, problem) = (nil, nil)
        do {
            let a: Answered<Said> = try await model.post(path, body, timeout: 60)
            if a.confirm { asks = Asks(say: a.say ?? "Are you sure?", path: path, body: body); return }
            if a.value?.ok == false { problem = a.say } else { said = a.say }
            Haptic.done(a.value?.ok != false)
            await gadgets.load(model)
            if body["what"] as? String == "remove", problem == nil { dismiss() }
        } catch { problem = error.localizedDescription; Haptic.done(false) }
    }

    private func house(_ body: [String: Any]) async {
        do { let h: House = try await model.post("/phone/home", body, timeout: 25); (said, problem) = h.ok == false ? (nil, h.say) : (h.say, nil); Haptic.done(h.ok != false) } catch { problem = error.localizedDescription; Haptic.done(false) }
        await gadgets.load(model)
    }
}

/// A lamp, a plug or whatever else is in the house: only what it reports about itself can be changed.
private struct HomeControls: View {
    var thing: House.Thing
    var send: ([String: Any]) async -> Void
    @State private var level = 0.0
    @State private var kelvin = 2700.0
    @State private var tint = Color.white

    var body: some View {
        if thing.problem != nil, thing.on == nil { Section { } footer: { Text("Server 2 can't control it now, so there's nothing to switch here.") } }
        else {
            Section("Control") {
                if let on = thing.on { Toggle("On", isOn: .init(get: { on }, set: { now in Task { await send(["id": thing.id, "what": now ? "on" : "off"]) } })).row() }
                else { HStack { Button("Turn on") { Task { await send(["id": thing.id, "what": "on"]) } }; Button("Turn off") { Task { await send(["id": thing.id, "what": "off"]) } } }.buttonStyle(.bordered).row() }
                if let now = thing.level {
                    VStack(alignment: .leading) { LabeledContent("Brightness", value: "\(Int(level)) %").monospacedDigit(); Slider(value: $level, in: 0...100, step: 5) { Text("Brightness") } onEditingChanged: { if !$0 { Task { await send(["id": thing.id, "what": "level", "level": Int(level)]) } } } }
                        .onAppear { level = Double(now) }.onChange(of: now) { level = Double(now) }.row()
                }
                if let now = thing.kelvin {
                    VStack(alignment: .leading) { LabeledContent("Warmth", value: "\(Int(kelvin)) K").monospacedDigit(); Slider(value: $kelvin, in: 1500...6500, step: 100) { Text("Warmth") } onEditingChanged: { if !$0 { Task { await send(["id": thing.id, "what": "warmth", "level": Int(kelvin)]) } } } }
                        .onAppear { kelvin = Double(now) }.onChange(of: now) { kelvin = Double(now) }.row()
                }
                if let now = thing.color {
                    HStack { ColorPicker("Colour", selection: $tint, supportsOpacity: false); Button("Set") { Task { await send(["id": thing.id, "what": "color", "value": Self.hex(tint)]) } }.buttonStyle(.bordered) }
                        .onAppear { tint = Self.color(now) }.onChange(of: now) { tint = Self.color(now) }.row()
                }
            }
        }
    }

    private static func color(_ hex: String) -> Color { let n = Int(hex, radix: 16) ?? 0xffffff; return Color(red: Double(n >> 16 & 255) / 255, green: Double(n >> 8 & 255) / 255, blue: Double(n & 255) / 255) }
    private static func hex(_ c: Color) -> String {
        var (r, g, b, a): (CGFloat, CGFloat, CGFloat, CGFloat) = (0, 0, 0, 0)
        UIColor(c).getRed(&r, green: &g, blue: &b, alpha: &a)
        return [r, g, b].map { String(format: "%02x", Int((min(1, max(0, $0)) * 255).rounded())) }.joined()
    }
}

private struct ArrangeSheet: View {
    @Environment(\.dismiss) private var dismiss
    var gadget: Gadget
    var rooms: [String]
    var save: (String, String) -> Void
    @State private var icon = ""
    @State private var room = ""
    private static let icons = ["server.rack", "desktopcomputer", "laptopcomputer", "tv", "display", "lightbulb", "lamp.desk", "lamp.floor", "lamp.table", "light.strip.2", "powerplug", "web.camera", "video", "hifispeaker", "homepod", "headphones", "fan", "thermometer.medium", "sensor", "lock", "wifi.router", "printer", "gamecontroller", "homekit"]

    var body: some View {
        NavigationStack {
            Form {
                Section("Room") {
                    TextField("Room", text: $room).row()
                    ForEach(rooms.filter { $0 != room }, id: \.self) { r in Button(r) { room = r }.row() }
                }
                Section("Icon") {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 52))], spacing: 10) {
                        ForEach(Self.icons.filter { UIImage(systemName: $0) != nil }, id: \.self) { i in
                            Button { icon = i; Haptic.light() } label: { Image(systemName: i).font(.title3).frame(width: 48, height: 48).background(icon == i ? Theme.raised : .clear, in: .rect(cornerRadius: 10)).foregroundStyle(icon == i ? Theme.accent : .secondary) }
                                .buttonStyle(.plain).accessibilityLabel(i.replacingOccurrences(of: ".", with: " ")).accessibilityAddTraits(icon == i ? .isSelected : [])
                        }
                    }
                    .row()
                }
            }
            .scrollContentBackground(.hidden).background(Theme.background)
            .navigationTitle(gadget.name).navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }; ToolbarItem(placement: .confirmationAction) { Button("Save") { save(icon, room.trimmed); dismiss() } } }
            .onAppear { (icon, room) = (gadget.symbol, gadget.room) }
        }
    }
}

/// Each step on its own, really asked: which one works and which doesn't.
struct CheckView: View {
    @Environment(AppModel.self) private var model
    var gadgets: Gadgets
    var id: String
    @State private var checks: [ChecksReply.Check] = []
    @State private var busy = false

    var body: some View {
        List {
            Section {
                ForEach(checks, id: \.self) { c in
                    Label { VStack(alignment: .leading, spacing: 2) { Text(c.name); if let d = c.detail, !d.isEmpty { Text(d).font(.caption).foregroundStyle(.secondary) } } } icon: { Image(systemName: c.ok ? "checkmark.circle" : "xmark.circle").foregroundStyle(c.ok ? Theme.good : Theme.warn) }.row()
                }
                if busy { HStack { Text("Checking"); Spacer(); ProgressView() }.foregroundStyle(.secondary).row() } else { Button("Check again", systemImage: "arrow.clockwise") { Task { await run() } }.row() }
            }
            if let g = gadgets.find(id), g.online != true || checks.contains(where: { !$0.ok }) { help(g) }
        }
        .jarvisList().navigationTitle("Troubleshoot").navigationBarTitleDisplayMode(.inline)
        .task { await run() }
    }

    @ViewBuilder private func help(_ g: Gadget) -> some View {
        switch g.source {
        case .computer(let c):
            Section {
                tip("Is it on, awake and online, with Tailscale connected?")
                tip("Is somebody signed in, with the screen unlocked? Jarvis can't get past a lock screen.")
                if c.paired == true { tip("The agent connects again by itself within half a minute.") }
                if g.kind == .ubuntu, c.paired == true { tip("If it doesn't, this shows why, in a terminal there:"); CommandRow(command: "journalctl --user -u jarvis-agent -n 30").row() }
            } header: { Text("What to try") }
        case .tv: Section("What to try") { tip("The TV has to be on, and on the same network as Server 2."); tip("Pair it again if it was reset.") }
        case .camera: Section("What to try") { tip("Is it plugged in, and not in use by another program?"); tip("On another computer: is that computer online?") }
        case .speaker: Section("What to try") { tip("Is it on, and connected to Server 2 in Ubuntu's sound or Bluetooth settings?") }
        case .home: Section("What to try") { tip("Does it have power, and is it on the same network as Server 2?") }
        }
    }

    private func tip(_ text: String) -> some View { Label(text, systemImage: "arrow.right").font(.subheadline).foregroundStyle(.secondary).row() }

    private func run() async {
        (busy, checks) = (true, [])
        defer { busy = false }
        await gadgets.load(model)
        guard let g = gadgets.find(id) else { checks = [.init(name: "Registered on Server 2", ok: false, detail: gadgets.problem)]; return }
        if g.can("check"), let r: ChecksReply = try? await model.post("/phone/registry", ["what": "check", "id": id], timeout: 40), let all = r.checks { checks = all; return }
        checks.append(.init(name: "Registered on Server 2", ok: true, detail: nil))
        guard case .computer(let c) = g.source else { checks.append(.init(name: "Answers now", ok: g.online == true, detail: g.status)); return }
        if let paired = c.paired { checks.append(.init(name: "Agent paired", ok: paired, detail: c.agent.map { "Agent \($0)" })) }
        checks.append(.init(name: "Online", ok: c.online, detail: c.online ? nil : c.seen.map { "Last seen \(Wall.moment($0, now: model.about?.now))" } ?? c.detail))
        guard c.online else { return }
        do {
            let d: DesktopReply = try await model.post("/phone/desktop", ["what": "state", "computer": c.id], timeout: 25)
            checks.append(.init(name: "Desktop", ok: d.reachable && !d.locked, detail: d.locked ? "Locked" : d.problem))
        } catch { checks.append(.init(name: "Desktop", ok: false, detail: error.localizedDescription)) }
        if c.agent != nil, c.abilities?.contains("health") == true {
            let r: Said? = try? await model.post("/phone/computers", ["what": "health", "id": c.id], timeout: 25)
            checks.append(.init(name: "Measures its health", ok: r?.ok == true, detail: r?.ok == true ? nil : r?.say ?? "It didn't answer."))
        }
    }
}
