import SwiftUI

/// Every machine, measured when this is on the screen. What isn't measured is said to be missing.
@MainActor @Observable
final class Machines {
    var states: [String: MachineState] = [:]
    var problems: [String: String] = [:]

    func read(_ id: String, _ model: AppModel) async {
        do {
            let state: MachineState = try await model.post("/phone/device", ["id": id], timeout: 25)
            states[id] = state
            problems[id] = nil
        } catch is CancellationError { } catch { problems[id] = error.localizedDescription }
    }
}

struct DevicesTab: View {
    @Environment(AppModel.self) private var model
    @State private var list = Loader<DevicesReply>()
    @State private var alerts = Loader<AlertsReply>()
    @State private var machines = Machines()
    @State private var order: Order?
    @State private var visible = false

    private var open: [AlertsReply.Incident] { alerts.value?.incidents.filter { $0.open && !$0.known } ?? [] }

    var body: some View {
        NavigationStack {
            List {
                if let problem = list.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
                Section {
                    ForEach(list.value?.devices ?? []) { machine in
                        NavigationLink { MachineView(machine: machine, machines: machines) } label: { MachineRow(machine: machine, state: machines.states[machine.id], problem: machines.problems[machine.id]) }.row()
                    }
                }
                Section("Alerts") {
                    NavigationLink { NotificationsView() } label: {
                        if let one = open.first {
                            Label { VStack(alignment: .leading, spacing: 2) { Text(one.title); if open.count > 1 { Text("and \(open.count - 1) more").font(.caption).foregroundStyle(.secondary) } } } icon: { Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(one.level == "critical" ? Theme.bad : Theme.warn) }
                        } else { Label(alerts.value == nil ? "Recent alerts" : "Nothing needs attention", systemImage: "checkmark.shield") }
                    }
                    .row()
                }
                Section("Control") {
                    NavigationLink { ComputersView() } label: { Label { VStack(alignment: .leading, spacing: 2) { Text("Computers"); Text("Your orders are for \(model.computer ?? "Server 2")").font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: "rectangle.on.rectangle") } }.row()
                    NavigationLink { TvView() } label: { Label("TV remote", systemImage: "av.remote") }.row()
                    NavigationLink { DesktopView() } label: { Label("Server 2's screen, windows and files", systemImage: "cursorarrow.rays") }.row()
                }
                if let pc = list.value?.pc {
                    Section("Main PC") {
                        HStack {
                            Label { VStack(alignment: .leading, spacing: 2) { Text(pc.linked ? pc.name : "Windows PC"); Text(pcText(pc)).font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: "desktopcomputer") }
                            Spacer()
                            if pc.canWake, !pc.online { Button("Wake") { order = Order(title: "Wake the PC", words: "turn on my PC") }.buttonStyle(.bordered) }
                        }
                        .row()
                    }
                }
                Section {
                    ForEach(list.value?.home ?? []) { thing in
                        Label { VStack(alignment: .leading, spacing: 2) { Text(thing.name); Text("Listed, but nothing can talk to it yet").font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: Self.symbol(thing.kind)) }.row()
                    }
                    if list.value?.home.isEmpty == true { Label("No lights or other smart devices connected", systemImage: "lightbulb.slash").foregroundStyle(.secondary).row() }
                } header: { Text("Home") } footer: { Text("Devices appear here once Server 2 has a driver for them (docs/DEVICE_AGENTS.md).") }
            }
            .jarvisList()
            .overlay { if !model.ready { Unavailable().background(Theme.background) } else if list.value == nil, list.problem == nil { ProgressView() } }
            .navigationTitle("Devices")
            .refreshable { await load() }
            .onAppear { visible = true }.onDisappear { visible = false }
            .task(id: "\(model.connections)|\(visible)|\(model.tab)") {
                guard visible, model.tab == .devices else { return }
                while !Task.isCancelled { await load(); try? await Task.sleep(for: .seconds(10)) }
            }
            .sheet(item: $order) { OrderSheet(order: $0) }
        }
    }

    static func symbol(_ kind: String) -> String { switch kind { case "light": return "lightbulb"; case "tv": return "tv"; case "speaker": return "hifispeaker"; case "climate": return "thermometer.medium"; default: return "powerplug" } }
    private func pcText(_ pc: DevicesReply.PC) -> String { !pc.linked ? "Not linked to Server 2 yet" : pc.online ? "On, Jarvis is running there" : "Off, or Jarvis isn't running there" }

    private func load() async {
        guard model.ready else { return }
        await list.load { try await model.get("/phone/devices") }
        async let news: Void = alerts.load { try await model.get("/phone/alerts") }
        await withTaskGroup(of: Void.self) { group in
            for machine in list.value?.devices ?? [] { group.addTask { await machines.read(machine.id, model) } }
        }
        await news
    }
}

private struct MachineRow: View {
    var machine: Machine
    var state: MachineState?
    var problem: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Text(machine.name).font(.headline)
                StatusDot(color: state == nil ? .secondary : state!.online ? Theme.good : Theme.bad)
                Text(state == nil ? problem == nil ? "Measuring" : "Unknown" : state!.online ? "Online" : "Offline").font(.caption).foregroundStyle(.secondary)
            }
            if let why = problem ?? state?.problem { Text(why).font(.subheadline).foregroundStyle(Theme.warn) }
            if let r = state?.reading {
                HStack(spacing: 0) {
                    figure("CPU", r.cpu.map { "\(Int($0.rounded()))%" }, hot: (r.cpu ?? 0) > 90)
                    figure("RAM", share(r.memUsed, r.memTotal).map { "\(Int(($0 * 100).rounded()))%" }, hot: (share(r.memUsed, r.memTotal) ?? 0) > 0.9)
                    figure("Temp", r.cpuTemp.map { "\(Int($0.rounded()))°" }, hot: (r.cpuTemp ?? 0) > 85)
                    figure("GPU", r.gpu?.percent.map { "\(Int($0.rounded()))%" }, hot: false)
                }
            } else if state == nil, problem == nil { Text(machine.role).font(.subheadline).foregroundStyle(.secondary) }
        }
        .padding(.vertical, 6)
        .accessibilityElement(children: .combine)
    }

    private func figure(_ name: String, _ value: String?, hot: Bool) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(value ?? "–").font(.title3.weight(.medium)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6).foregroundStyle(hot ? Theme.warn : value == nil ? .secondary : .primary)
            Text(name).font(.caption).lineLimit(1).minimumScaleFactor(0.6).foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement().accessibilityLabel("\(name) \(value ?? "not measured")")
    }
}

func share(_ used: Double?, _ total: Double?) -> Double? { if let used, let total, total > 0 { return used / total } else { return nil } }

struct MachineView: View {
    @Environment(AppModel.self) private var model
    var machine: Machine
    var machines: Machines
    @State private var order: Order?

    private var state: MachineState? { machines.states[machine.id] }

    var body: some View {
        List {
            if let why = machines.problems[machine.id] ?? state?.problem { ProblemRow(text: why) { Task { await machines.read(machine.id, model) } }.row() }
            if let state, let r = state.reading {
                Section {
                    Meter(name: "Processor", value: r.cpu.map { $0 / 100 }, text: percent(r.cpu)).row()
                    line("Processor temperature", r.cpuTemp.map { "\(Int($0.rounded())) °C" })
                    Meter(name: "RAM", value: share(r.memUsed, r.memTotal), text: gigabytes(r.memUsed, r.memTotal)).row()
                    if r.swapTotal == 0 { line("Swap", "Turned off") } else { Meter(name: "Swap", value: share(r.swapUsed, r.swapTotal), text: gigabytes(r.swapUsed, r.swapTotal)).row() }
                    line("Uptime", r.uptime.map(uptime))
                    line("Network", r.netIn.flatMap { i in r.netOut.map { String(format: "↓ %.1f  ↑ %.1f MB/s", i, $0) } })
                } footer: { Text("Measured at \(Wall.exactTime(state.measured)), Server 2's clock.\(state.maintenanceUntil.map { " Maintenance until \(Wall.time($0))." } ?? "")") }
                Section("Graphics card") {
                    if let g = r.gpu {
                        line("Model", g.name)
                        Meter(name: "Use", value: g.percent.map { $0 / 100 }, text: percent(g.percent)).row()
                        line("Temperature", g.temp.map { "\(Int($0.rounded())) °C" })
                        Meter(name: "VRAM", value: share(g.vramUsed, g.vramTotal), text: gigabytes(g.vramUsed, g.vramTotal)).row()
                    } else { missing("No graphics card is reported") }
                }
                Section("Storage") {
                    if let disks = r.disks, !disks.isEmpty { ForEach(disks, id: \.name) { d in Meter(name: d.name == "/" ? "System disk" : d.name, value: share(d.used, d.total), text: d.free.map { "\(Int($0.rounded())) GB free" }).row() } } else { missing("Not measured") }
                }
                containers(r)
                Section("Failed system services") {
                    if let failed = r.failedUnits { if failed.isEmpty { Label("None", systemImage: "checkmark.circle").row() } else { ForEach(failed, id: \.self) { Label($0, systemImage: "xmark.octagon").foregroundStyle(Theme.warn).row() } } } else { missing("Not measured") }
                }
                if let alarms = r.alarms, !alarms.isEmpty { Section("Alarms from its own monitoring") { ForEach(alarms, id: \.self) { Text($0).row() } } }
                if let running = r.processes, !running.isEmpty {
                    Section("Using the most memory") { ForEach(running, id: \.name) { p in LabeledContent(p.name, value: p.mem.map(megabytes) ?? "–").monospacedDigit().row() } }
                }
            }
            if let services = state?.services, !services.isEmpty {
                Section("Websites and services") { ForEach(services, id: \.name) { s in LabeledContent { Text(s.ok ? "Up" : s.detail).foregroundStyle(s.ok ? Theme.good : Theme.bad) } label: { Text(s.name) }.row() } }
            }
            Section {
                NavigationLink { ChartsView(machine: machine) } label: { Label("Charts", systemImage: "chart.xyaxis.line") }.row()
                NavigationLink { LimitsView(machine: machine) } label: { Label("When to warn me", systemImage: "bell.badge") }.row()
            }
            if let u = state?.upkeep {
                Section("Upkeep") {
                    line("Updates waiting", u.updates.map { $0 == 0 ? "None" : "\($0)" })
                    line("Restart needed", u.restart ? "Yes" : "No")
                    line("Last backup of Jarvis", u.backup.map { Wall.moment($0, now: model.about?.now) })
                }
            }
            Section { } footer: { Text("Jarvis can only restart or stop what you approved on the machine itself, and always asks first. Restarting or shutting down the whole server isn't something he's allowed to do.") }
        }
        .jarvisList()
        .overlay { if state == nil, machines.problems[machine.id] == nil { ProgressView() } }
        .navigationTitle(machine.name).navigationBarTitleDisplayMode(.inline)
        .refreshable { await machines.read(machine.id, model) }
        .task(id: model.connections) { while !Task.isCancelled { await machines.read(machine.id, model); try? await Task.sleep(for: .seconds(6)) } }
        .sheet(item: $order) { OrderSheet(order: $0) }
    }

    @ViewBuilder private func containers(_ r: MachineState.Reading) -> some View {
        Section("Docker containers") {
            if let boxes = r.containers {
                if boxes.isEmpty { missing("None are running") }
                ForEach(boxes) { box in
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(box.name.isEmpty ? "Container \(box.id)" : box.name)
                            Text(detail(box)).font(.caption).foregroundStyle(.secondary)
                        }
                        Spacer()
                        Text(health(box).0).font(.subheadline).foregroundStyle(health(box).1)
                        if machine.control, !box.name.isEmpty {
                            Menu {
                                Button("Logs", systemImage: "text.alignleft") { ask("Logs of \(box.name)", "show me the logs of \(box.name) on \(machine.name)") }
                                if box.state == "running" || box.state.isEmpty {
                                    Button("Restart", systemImage: "arrow.clockwise") { ask("Restart \(box.name)", "restart the container \(box.name) on \(machine.name)") }
                                    Button("Stop", systemImage: "stop", role: .destructive) { ask("Stop \(box.name)", "stop the container \(box.name) on \(machine.name)") }
                                } else { Button("Start", systemImage: "play") { ask("Start \(box.name)", "start the container \(box.name) on \(machine.name)") } }
                            } label: { Image(systemName: "ellipsis.circle").frame(width: 40, height: 40) }
                            .accessibilityLabel("Actions for \(box.name)")
                        }
                    }
                    .row()
                }
            } else { missing("Not measured") }
        }
    }

    private func ask(_ title: String, _ words: String) { order = Order(title: title, words: words) }
    private func detail(_ box: MachineState.Container) -> String {
        let use = [box.cpu.map { String(format: "%.1f%% CPU", $0) }, box.mem.map(megabytes)].compactMap { $0 }.joined(separator: ", ")
        return box.name.isEmpty ? "\(use.isEmpty ? "" : "\(use). ")Its name can't be read here" : [box.status, use].filter { !$0.isEmpty }.joined(separator: " · ")
    }
    private func health(_ box: MachineState.Container) -> (String, Color) {
        switch (box.state, box.health) {
        case (_, "unhealthy"): return ("Unhealthy", Theme.bad)
        case (_, "starting"): return ("Starting", Theme.warn)
        case (_, "healthy"): return ("Healthy", Theme.good)
        case ("running", _), ("", _): return ("Running", .secondary)
        default: return (box.state.capitalized, Theme.warn)
        }
    }
    private func line(_ name: String, _ value: String?) -> some View { LabeledContent(name) { Text(value ?? "Not measured").monospacedDigit() }.row() }
    private func missing(_ text: String) -> some View { Text(text).foregroundStyle(.secondary).row() }
    private func percent(_ v: Double?) -> String? { v.map { "\(Int($0.rounded()))%" } }
    private func gigabytes(_ used: Double?, _ total: Double?) -> String? { if let used, let total { return String(format: "%.1f of %.1f GB", used, total) } else { return nil } }
    private func megabytes(_ v: Double) -> String { v >= 1024 ? String(format: "%.1f GB", v / 1024) : "\(Int(v)) MB" }
    private func uptime(_ s: Double) -> String { let h = Int(s) / 3600; return h >= 24 ? "\(h / 24) d \(h % 24) h" : "\(h) h \(Int(s) / 60 % 60) min" }
}

struct Meter: View {
    var name: String
    var value: Double?
    var text: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            LabeledContent(name) { Text(text ?? "Not measured").monospacedDigit() }
            if let value {
                GeometryReader { g in
                    Capsule().fill(Theme.raised).overlay(alignment: .leading) { Capsule().fill(value > 0.9 ? Theme.warn : Theme.accent).frame(width: max(4, g.size.width * min(1, value))) }
                }
                .frame(height: 4).accessibilityHidden(true)
            }
        }
        .padding(.vertical, 3)
        .accessibilityElement(children: .combine)
    }
}

/// Something to do on a machine, in the words he'd say to Jarvis: the server's own rules decide, ask, and check that it happened.
struct Order: Identifiable { let id = UUID(); let title: String; let words: String }

struct OrderSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var order: Order
    @State private var said: String?
    @State private var asks = false
    @State private var failed = false
    @State private var busy = true

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 22) {
                    if busy { VoiceRing(mode: .thinking, level: 0).frame(width: 88, height: 88).padding(.top, 20) }
                    if let said { Text(said).foregroundStyle(failed ? Theme.warn : .primary).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading) }
                    if asks, !busy {
                        Button(role: .destructive) { asks = false; Task { await send("yes") } } label: { Text(order.title).frame(maxWidth: .infinity) }.buttonStyle(.borderedProminent).tint(Theme.bad).foregroundStyle(.black).controlSize(.large)
                        Button { asks = false; Task { await send("no"); dismiss() } } label: { Text("Cancel").frame(maxWidth: .infinity) }.buttonStyle(.bordered).controlSize(.large)
                    }
                }
                .padding(20)
            }
            .background(Theme.background)
            .navigationTitle(order.title).navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close") { dismiss() }.disabled(busy && asks) } }
        }
        .presentationDetents([.medium, .large])
        .interactiveDismissDisabled(busy)
        .task { await send(order.words) }
    }

    private func send(_ words: String) async {
        busy = true
        defer { busy = false }
        do {
            let answer = try await model.ask(words, aloudOnServer: false)
            (said, failed) = (answer.reply, answer.failed)
            asks = !answer.failed && answer.reply.hasSuffix("?") && answer.reply.contains("Shall I")
            Haptic.done(!answer.failed)
        } catch { (said, failed) = (error.localizedDescription, true); Haptic.done(false) }
    }
}
