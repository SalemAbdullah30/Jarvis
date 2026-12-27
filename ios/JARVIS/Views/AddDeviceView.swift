import SwiftUI

/// Everything that can be added, as Server 2 tells it. What it can't add yet is listed as that, and leads nowhere.
struct AddDeviceView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var gadgets: Gadgets
    @State private var found: [Integrations.Found]?
    @State private var said: String?
    @State private var searching = false

    private var finders: [Integrations.One] { gadgets.catalog.filter { $0.discover && $0.available } }
    /// An unpaired machine that Server 2 already watches: the agent is all it needs.
    private var waiting: [ComputersReply.Computer] { gadgets.takesAgents ? (gadgets.computers?.computers ?? []).filter { $0.paired == false } : [] }

    var body: some View {
        NavigationStack {
            List {
                if let problem = gadgets.problem { ProblemRow(text: problem) { Task { await gadgets.load(model) } }.row() }
                if !finders.isEmpty || !waiting.isEmpty {
                    Section {
                        ForEach(waiting) { c in NavigationLink { AgentSetup(gadgets: gadgets, windows: c.kind == "pc") } label: { Label { VStack(alignment: .leading, spacing: 2) { Text(c.name); Text("Known to Server 2, no agent yet").font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: c.kind == "pc" ? "desktopcomputer" : "server.rack") } }.row() }
                        ForEach(found ?? []) { f in
                            if f.known == true { Label("\(f.name), already added", systemImage: GadgetKind(f.category).symbol).foregroundStyle(.secondary).row() }
                            else if let one = gadgets.catalog.first(where: { $0.id == f.integration }) {
                                NavigationLink { IntegrationSetup(gadgets: gadgets, integration: one, found: f) } label: { Label { VStack(alignment: .leading, spacing: 2) { Text(f.name); Text(f.detail ?? one.name).font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: GadgetKind(f.category).symbol) } }.row()
                            }
                        }
                        if !finders.isEmpty { Button { Task { await search() } } label: { HStack { Label(found == nil ? "Look for devices" : "Look again", systemImage: "dot.radiowaves.left.and.right"); if searching { Spacer(); ProgressView() } } }.disabled(searching).row() }
                        if let said { Text(said).font(.subheadline).foregroundStyle(.secondary).row() }
                    } header: { Text("Found") } footer: { if !finders.isEmpty { Text("Server 2 looks on its own network. Nothing is added by itself.") } }
                }
                Section("Add") {
                    ForEach(GadgetKind.allCases.filter { gadgets.adds($0) == nil }) { kind in
                        NavigationLink { way(kind) } label: { Label(kind.title, systemImage: kind.symbol) }.row()
                    }
                }
                let not = GadgetKind.allCases.filter { gadgets.adds($0) != nil && ($0 != .other || gadgets.catalog.contains { GadgetKind($0.category) == .other }) }
                if gadgets.loaded, !not.isEmpty {
                    Section {
                        ForEach(not) { kind in Label { VStack(alignment: .leading, spacing: 2) { Text(kind.title); Text(gadgets.adds(kind) ?? "").font(.caption) } } icon: { Image(systemName: kind.symbol) }.foregroundStyle(.secondary).row() }
                    } header: { Text("Not possible yet") } footer: { Text("These open up here by themselves as soon as Server 2 can talk to them. The app doesn't need an update for that.") }
                }
            }
            .jarvisList()
            .overlay { if !model.ready { Unavailable().background(Theme.background) } else if !gadgets.loaded, gadgets.problem == nil { ProgressView() } }
            .navigationTitle("Add Device").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close") { dismiss() } } }
            .task { if !gadgets.loaded { await gadgets.load(model) } }
        }
    }

    @ViewBuilder private func way(_ kind: GadgetKind) -> some View {
        let some = gadgets.catalog.filter { GadgetKind($0.category) == kind && $0.available }
        switch kind {
        case .ubuntu, .windows: if gadgets.takesAgents { AgentSetup(gadgets: gadgets, windows: kind == .windows) } else { choice(kind, some) }
        case .tv: if some.isEmpty { TvView(pairingOnly: true) } else { choice(kind, some) }
        case .camera, .speaker: if some.isEmpty { PluggedIn(gadgets: gadgets, kind: kind) } else { choice(kind, some) }
        default: choice(kind, some)
        }
    }

    private func choice(_ kind: GadgetKind, _ some: [Integrations.One]) -> some View {
        List {
            Section { ForEach(some) { one in NavigationLink { IntegrationSetup(gadgets: gadgets, integration: one, found: nil) } label: { VStack(alignment: .leading, spacing: 2) { Text(one.name); if let d = one.detail, !d.isEmpty { Text(d).font(.caption).foregroundStyle(.secondary) } } }.row() } } header: { Text("Which kind?") }
            if kind == .tv { Section { NavigationLink { TvView(pairingOnly: true) } label: { Text("Android or VIZIO TV") }.row() } }
            if kind == .camera || kind == .speaker { Section { NavigationLink { PluggedIn(gadgets: gadgets, kind: kind) } label: { Text("Connected to a computer") }.row() } }
        }
        .jarvisList().navigationTitle(kind.title).navigationBarTitleDisplayMode(.inline)
    }

    private func search() async {
        searching = true
        defer { searching = false }
        said = nil
        do {
            let r: FoundReply = try await model.post("/phone/integrations", ["what": "discover"], timeout: 45)
            (found, said) = (r.found ?? [], r.say ?? (r.found?.isEmpty != false ? "Nothing answered on Server 2's network." : nil))
        } catch { said = error.localizedDescription }
    }
}

/// A computer: a code, the agent, and then waiting until it really has connected.
struct AgentSetup: View {
    @Environment(AppModel.self) private var model
    var gadgets: Gadgets
    var windows: Bool
    @State private var code: AgentCode?
    @State private var until = Date.distantPast
    @State private var before: Set<String> = []
    @State private var new: Gadget?
    @State private var problem: String?
    @State private var busy = false

    private var way: AgentCode.Way? { code?.install?.first { $0.platform == (windows ? "windows" : "ubuntu") } }
    private var address: String? { guard let code, let host = code.addresses?.first else { return nil }; return "\(host):\(code.port ?? model.pairing?.port ?? 0)" }
    private var link: String? { way?.url ?? address.map { "http://\($0)/agent/get/\(windows ? "windows" : "ubuntu")" } }
    private var command: String? { way?.command ?? (windows ? nil : link.map { "cd \"$(mktemp -d)\" && curl -fsS \($0) | tar xz && bash jarvis-agent/install.sh" }) }

    var body: some View {
        List {
            if let new {
                Section { Label("\(new.name) is connected", systemImage: "checkmark.circle.fill").foregroundStyle(Theme.good).row(); NavigationLink("Open it") { DeviceView(gadgets: gadgets, id: new.id) }.row() } footer: { if !windows { Text("If its windows can't be controlled yet, log out of Ubuntu there and in again once.") } }
            }
            if let problem { ProblemRow(text: problem).row() }
            Section {
                step("Turn on Tailscale on that computer, in the same account as Server 2.")
                step(windows ? "Sign in to Windows there with an administrator account." : "Sign in to its Ubuntu desktop and open a terminal. No sudo is needed.")
            } header: { Text("Before") }
            Section {
                if let code, new == nil {
                    TimelineView(.periodic(from: .now, by: 1)) { now in
                        let left = Int(until.timeIntervalSince(now.date))
                        VStack(alignment: .leading, spacing: 6) {
                            Text(left > 0 ? code.code : "Expired").font(.system(.largeTitle, design: .monospaced).weight(.semibold)).foregroundStyle(left > 0 ? Theme.accent : .secondary).textSelection(.enabled)
                            Text(left > 0 ? "Good for \(left / 60):\(String(format: "%02d", left % 60)), for one computer" : "Make a new one").font(.caption).foregroundStyle(.secondary).monospacedDigit()
                        }
                    }
                    .row()
                }
                Button(code == nil ? "Make a pairing code" : "New code", systemImage: "number") { Task { await make() } }.disabled(busy).row()
            } header: { Text("Pairing code") }
            if code != nil {
                Section {
                    if way?.available == false { ProblemRow(text: way?.problem ?? "Server 2 doesn't have this agent ready.").row() }
                    else if let steps = way?.steps, !steps.isEmpty { ForEach(steps, id: \.self) { step($0) }; if let command { CommandRow(command: command).row() }; if let link { share(link) } }
                    else if windows {
                        if let link { step("Open this address in a browser on that PC and unpack the zip:"); CommandRow(command: link).row(); share(link) }
                        step("Double-click Install JARVIS Agent.cmd. Windows says the publisher is unknown, because it isn't signed: More info, Run anyway.")
                        step("Type a name and the code above.")
                    } else if let command { step("Paste this in its terminal:"); CommandRow(command: command).row(); share(command); step("Answer its questions, then type the code above."); step("Log out and in once afterwards.") }
                    if address == nil, link == nil { ProblemRow(text: "Server 2 has no Tailscale address now, so the agent can't be fetched. Is Tailscale on there?").row() }
                } header: { Text("On that computer") } footer: { if new == nil { Text("This page notices by itself when it connects.") } }
                if new == nil { Section { HStack { Text("Waiting for it"); Spacer(); ProgressView() }.foregroundStyle(.secondary).row() } }
            }
        }
        .jarvisList().navigationTitle(windows ? "Windows computer" : "Ubuntu computer").navigationBarTitleDisplayMode(.inline)
        .task(id: code?.code) {
            guard code != nil else { return }
            while !Task.isCancelled, new == nil {
                try? await Task.sleep(for: .seconds(4))
                await gadgets.load(model)
                // One that's being paired again goes away first and then comes back.
                before.formIntersection((gadgets.computers?.computers ?? []).filter(\.online).map(\.id))
                if let one = gadgets.all.first(where: { if case .computer(let c) = $0.source { return c.paired == true && c.online && !before.contains(c.id) } else { return false } }) { new = one; Haptic.done(true) }
            }
        }
    }

    private func step(_ text: String) -> some View { Label(text, systemImage: "circle.fill").labelStyle(StepLabel()).row() }
    private func share(_ text: String) -> some View { ShareLink(item: text) { Label("Send it to that computer", systemImage: "square.and.arrow.up") }.row() }

    private func make() async {
        busy = true
        defer { busy = false }
        // Connected with an agent before the code was made: not the one he's adding.
        await gadgets.load(model)
        before = Set((gadgets.computers?.computers ?? []).filter { $0.paired == true && $0.online }.map(\.id))
        do {
            let c: AgentCode = try await model.post("/phone/computers", ["what": "pair"])
            (new, until, code, problem) = (nil, Date().addingTimeInterval(Double(c.seconds)), c, nil)
            Haptic.done(true)
        } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}

private struct StepLabel: LabelStyle {
    func makeBody(configuration: Configuration) -> some View { HStack(alignment: .firstTextBaseline, spacing: 12) { configuration.icon.font(.system(size: 6)).foregroundStyle(Theme.accent); configuration.title } }
}

/// Cameras and speakers that hang on a computer need no pairing: they're there once they're plugged in.
private struct PluggedIn: View {
    @Environment(AppModel.self) private var model
    var gadgets: Gadgets
    var kind: GadgetKind
    @State private var busy = false

    var body: some View {
        List {
            Section {
                ForEach(gadgets.all.filter { $0.kind == kind }) { g in NavigationLink { DeviceView(gadgets: gadgets, id: g.id) } label: { GadgetRow(gadget: g) }.row() }
                if !gadgets.all.contains(where: { $0.kind == kind }) { Text("None found").foregroundStyle(.secondary).row() }
                Button { Task { busy = true; await gadgets.load(model); busy = false } } label: { HStack { Label("Look again", systemImage: "arrow.clockwise"); if busy { Spacer(); ProgressView() } } }.disabled(busy).row()
            } header: { Text("Found by Server 2") } footer: {
                Text(kind == .camera ? "Plug a USB camera into Server 2, or into a computer that has Jarvis's agent and was allowed to use its cameras. It appears by itself. Network cameras can be added once Server 2 has support for them."
                     : "Connect a speaker to Server 2 by cable, HDMI, USB or Bluetooth (Ubuntu's own Bluetooth settings). It appears by itself. Wi-Fi speakers can be added once Server 2 has support for them.")
            }
        }
        .jarvisList().navigationTitle(kind.plural).navigationBarTitleDisplayMode(.inline)
    }
}

/// Any other kind of device: the questions, steps and codes come from Server 2.
private struct IntegrationSetup: View {
    @Environment(AppModel.self) private var model
    var gadgets: Gadgets
    var integration: Integrations.One
    var found: Integrations.Found?
    @State private var values: [String: String] = [:]
    @State private var now: AddStep?
    @State private var code = ""
    @State private var problem: String?
    @State private var busy = false

    private var missing: Bool { (integration.fields ?? []).contains { $0.required == true && (values[$0.key] ?? "").trimmed.isEmpty } }

    var body: some View {
        List {
            if let problem { ProblemRow(text: problem).row() }
            if now?.step == "done" {
                Section { Label(now?.say ?? "Added", systemImage: "checkmark.circle.fill").foregroundStyle(Theme.good).row(); if let id = now?.device, gadgets.find(id) != nil { NavigationLink("Open it") { DeviceView(gadgets: gadgets, id: id) }.row() } }
            } else {
                if let steps = integration.steps, !steps.isEmpty { Section("How") { ForEach(steps, id: \.self) { Label($0, systemImage: "circle.fill").labelStyle(StepLabel()).row() } } }
                if let step = now?.step {
                    Section {
                        if let text = now?.prompt ?? now?.say { Text(text).row() }
                        if step == "code" { TextField("Code", text: $code).textInputAutocapitalization(.characters).autocorrectionDisabled().row() }
                        Button(step == "code" ? "Confirm" : "I've done it") { Task { await go(["what": "finish", "pairing": now?.pairing ?? "", "code": code.trimmed]) } }.disabled(busy || step == "code" && code.trimmed.isEmpty).row()
                        Button("Start again", role: .cancel) { (now, code, problem) = (nil, "", nil) }.row()
                    }
                } else {
                    if let fields = integration.fields, !fields.isEmpty {
                        Section {
                            ForEach(fields) { f in
                                let value = Binding(get: { values[f.key] ?? "" }, set: { values[f.key] = $0 })
                                VStack(alignment: .leading, spacing: 4) {
                                    if let options = f.options, !options.isEmpty { Picker(f.label, selection: value) { Text("Choose").tag(""); ForEach(options, id: \.self) { Text($0).tag($0) } } }
                                    else if f.kind == "secret" { SecureField(f.label, text: value) }
                                    else { TextField(f.label, text: value).keyboardType(f.kind == "number" ? .numberPad : .default).textInputAutocapitalization(.never).autocorrectionDisabled() }
                                    if let hint = f.hint, !hint.isEmpty { Text(hint).font(.caption).foregroundStyle(.secondary) }
                                }
                                .row()
                            }
                        }
                    }
                    Section { Button { Task { await begin() } } label: { HStack { Text("Connect"); if busy { Spacer(); ProgressView() } } }.disabled(busy || missing).row() } footer: { Text("Goes to Server 2 only, through Tailscale. Nothing is kept on this iPhone.") }
                }
            }
        }
        .jarvisList().navigationTitle(found?.name ?? integration.name).navigationBarTitleDisplayMode(.inline)
    }

    private func begin() async {
        var body: [String: Any] = ["what": "begin", "id": integration.id, "fields": values.mapValues(\.trimmed)]
        if let found { body["found"] = found.key }
        await go(body)
    }

    private func go(_ body: [String: Any]) async {
        busy = true
        defer { busy = false }
        do {
            let r: AddStep = try await model.post("/phone/integrations", body, timeout: 60)
            if r.ok == false { problem = r.say ?? "It didn't work." } else { (now, problem, code) = (r, nil, "") }
            Haptic.done(r.ok != false)
            if r.step == "done" { await gadgets.load(model) }
        } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}
