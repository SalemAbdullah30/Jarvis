import SwiftUI

/// What Server 2 does by itself: scheduled tasks and alerts, the approved n8n workflows, and what ran.
struct AutomationView: View {
    @Environment(AppModel.self) private var model
    @State private var all = Loader<ManageReply>()
    @State private var flows = Loader<WorkflowsReply>()
    @State private var part = 0
    @State private var draft: ItemDraft?
    @State private var problem: String?
    @State private var deleting: AgendaItem?

    var body: some View {
        List {
            Picker("Show", selection: $part) { Text("Scheduled").tag(0); Text("n8n").tag(1); Text("History").tag(2) }.pickerStyle(.segmented).listRowBackground(Color.clear).listRowInsets(.init())
            if let problem = problem ?? (part == 1 ? flows.problem : all.problem) { ProblemRow(text: problem) { Task { await load() } }.row() }
            switch part { case 0: scheduled; case 1: workflows; default: history }
        }
        .jarvisList()
        .overlay { if !model.ready { Unavailable().background(Theme.background) } else if all.value == nil, all.problem == nil { ProgressView() } }
        .navigationTitle("Automations").navigationBarTitleDisplayMode(.inline)
        .toolbar {
            Menu {
                Button("Scheduled task", systemImage: "clock.badge.checkmark") { draft = ItemDraft(kind: "do", now: all.value?.now, again: .days) }
                Button("Server alert", systemImage: "gauge.with.dots.needle.67percent") { draft = ItemDraft(kind: "watch", now: all.value?.now) }
                Button("Repeating reminder", systemImage: "alarm") { draft = ItemDraft(kind: "remind", now: all.value?.now, again: .days) }
            } label: { Label("Add", systemImage: "plus") }.disabled(all.value == nil)
        }
        .refreshable { await load() }
        .task(id: model.connections) { await load() }
        .sheet(item: $draft) { one in ItemForm(draft: one, manage: all.value) { await load() } }
        .confirmationDialog("Delete \"\(deleting?.name ?? "")\"?", isPresented: .init(get: { deleting != nil }, set: { if !$0 { deleting = nil } }), titleVisibility: .visible, presenting: deleting) { item in
            Button("Delete", role: .destructive) { Task { await change("delete", item.id) } }
        }
    }

    // MARK: scheduled

    @ViewBuilder private var scheduled: some View {
        if let items = all.value?.items.filter({ $0.automatic || $0.kind == "do" }) {
            if items.isEmpty { Section { Text("Nothing runs by itself yet. Tap + for a briefing, a health check or an alert.").foregroundStyle(.secondary).row() } }
            group("Tasks", items.filter { $0.kind != "watch" })
            group("Server alerts", items.filter { $0.kind == "watch" })
            if let routines = all.value?.routines, !routines.isEmpty {
                Section { ForEach(routines, id: \.self) { r in VStack(alignment: .leading, spacing: 2) { Text(r.name.capitalized); Text(r.steps.joined(separator: ", ")).font(.caption).foregroundStyle(.secondary) }.row() } } header: { Text("Routines") } footer: { Text("Start one by saying its name to Jarvis.") }
            }
        }
    }

    @ViewBuilder private func group(_ name: String, _ items: [AgendaItem]) -> some View {
        if !items.isEmpty {
            Section(name) {
                ForEach(items) { item in
                    HStack {
                        Button { draft = ItemDraft(item, now: all.value?.now) } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(item.name)
                                Text(item.when).font(.caption).foregroundStyle(.secondary)
                                if let last = item.last { Text("Last: \(last)\(item.lastOk == false ? item.kind == "watch" ? ", alerted" : ", failed" : "")").font(.caption).foregroundStyle(item.lastOk == false ? Theme.warn : .secondary) }
                            }
                            .frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect).opacity(item.paused ? 0.5 : 1)
                        }
                        .buttonStyle(.plain).accessibilityHint("Edit")
                        Toggle("On", isOn: .init(get: { !item.paused }, set: { on in Task { await change(on ? "resume" : "pause", item.id) } })).labelsHidden().accessibilityLabel("\(item.name) is on")
                    }
                    .swipeActions(edge: .trailing, allowsFullSwipe: false) {
                        Button("Delete", role: .destructive) { deleting = item }
                        if item.canRun { Button("Run now") { Task { await change("run", item.id) } }.tint(.gray) }
                    }
                    .row()
                }
            }
        }
    }

    // MARK: n8n

    @ViewBuilder private var workflows: some View {
        if let reply = flows.value {
            Section {
                HStack { Text("n8n on Server 2"); Spacer(); StatusDot(color: reply.online ? Theme.good : Theme.bad); Text(reply.online ? "Running" : "Not answering").foregroundStyle(.secondary) }.row()
            }
            Section {
                if reply.workflows.isEmpty { Text("No workflow is approved yet.").foregroundStyle(.secondary).row() }
                ForEach(reply.workflows) { flow in
                    HStack {
                        NavigationLink { WorkflowView(flow: flow) { flows.value = $0 } } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(flow.name)
                                Text(flow.description.prefix(1).uppercased() + flow.description.dropFirst()).font(.caption).foregroundStyle(.secondary)
                                if flow.lastOk == false { Text("The last run failed").font(.caption).foregroundStyle(Theme.warn) }
                            }
                            .opacity(flow.enabled ? 1 : 0.5)
                        }
                        Toggle("On", isOn: .init(get: { flow.enabled }, set: { on in Task { await flip(flow, on) } })).labelsHidden().accessibilityLabel("\(flow.name) is on")
                    }
                    .row()
                }
            } footer: { Text("These are the workflows Jarvis may run. Turning one off stops Jarvis from using it; n8n itself isn't changed. New ones are approved on Server 2 in automations.json.") }
        }
    }

    private func flip(_ flow: Workflow, _ on: Bool) async {
        do { flows.value = try await model.post("/phone/workflows", ["id": flow.id, "what": on ? "on" : "off"]); problem = nil; Haptic.light() } catch { problem = error.localizedDescription }
    }

    // MARK: history

    @ViewBuilder private var history: some View {
        if let runs = all.value?.history {
            Section {
                if runs.isEmpty { Text("Nothing has run yet.").foregroundStyle(.secondary).row() }
                ForEach(Array(runs.enumerated()), id: \.offset) { _, run in
                    VStack(alignment: .leading, spacing: 3) {
                        Label { Text(run.name) } icon: { Image(systemName: run.kind == "alert" ? "bell.fill" : run.ok ? "checkmark.circle" : "xmark.circle").foregroundStyle(run.ok ? Theme.good : Theme.warn) }
                        if !run.said.isEmpty { Text(run.said).font(.caption).foregroundStyle(.secondary) }
                        Text(Wall.moment(run.at, now: all.value?.now)).font(.caption2).foregroundStyle(.secondary)
                    }
                    .row()
                }
            }
        }
    }

    private func load() async {
        guard model.ready else { return }
        problem = nil
        async let one: Void = all.load { try await model.get("/phone/manage") }
        async let two: Void = flows.load { try await model.get("/phone/workflows") }
        _ = await (one, two)
    }

    private func change(_ what: String, _ id: String) async {
        do { let after: ManageReply = try await model.post("/phone/manage", ["what": what, "id": id]); all.value = after; problem = after.problem; Haptic.done(after.problem == nil) } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}

private struct WorkflowView: View {
    @Environment(AppModel.self) private var model
    var flow: Workflow
    var changed: (WorkflowsReply) -> Void
    @State private var values: [String: String] = [:]
    @State private var said: String?
    @State private var failed = false
    @State private var busy = false
    @State private var confirming = false

    var body: some View {
        List {
            Section { Text(flow.description.prefix(1).uppercased() + flow.description.dropFirst() + ".").row() }
            if !flow.parameters.isEmpty {
                Section("Values") {
                    ForEach(flow.parameters) { p in
                        let name = p.name.replacingOccurrences(of: "_", with: " ").capitalized
                        if p.options.isEmpty { LabeledContent(name) { TextField(p.standard ?? "Needed", text: value(p)).multilineTextAlignment(.trailing).keyboardType(p.type == "number" ? .decimalPad : .default) }.row() }
                        else { Picker(name, selection: value(p)) { ForEach(p.options, id: \.self) { Text($0.capitalized).tag($0) } }.row() }
                    }
                }
            }
            Section {
                Button { if flow.permission == "confirm" { confirming = true } else { Task { await run() } } } label: { HStack { Text("Run now"); Spacer(); if busy { ProgressView() } } }
                    .disabled(busy || !flow.enabled || flow.parameters.contains { $0.required && (values[$0.name] ?? "").trimmed.isEmpty }).row()
            }
            if let said { Section(failed ? "It didn't work" : "Answer") { Text(said).foregroundStyle(failed ? Theme.warn : .primary).textSelection(.enabled).row() } }
        }
        .jarvisList()
        .navigationTitle(flow.name).navigationBarTitleDisplayMode(.inline)
        .confirmationDialog("Run \(flow.name)? It can change something.", isPresented: $confirming, titleVisibility: .visible) { Button("Run") { Task { await run() } } }
    }

    private func value(_ p: Workflow.Parameter) -> Binding<String> { .init(get: { values[p.name] ?? (p.options.isEmpty ? "" : p.standard ?? p.options[0]) }, set: { values[p.name] = $0 }) }

    private func run() async {
        busy = true
        defer { busy = false }
        do {
            let reply: WorkflowsReply = try await model.post("/phone/workflows", ["id": flow.id, "what": "run", "values": values.filter { !$0.value.trimmed.isEmpty }, "confirmed": flow.permission == "confirm"], timeout: 60)
            (said, failed) = (reply.say, reply.problem != nil)
            changed(reply)
        } catch { (said, failed) = (error.localizedDescription, true) }
        Haptic.done(!failed)
    }
}
