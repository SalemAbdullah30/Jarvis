import SwiftUI

/// Everything Jarvis had to tell him, read and unread, whichever way it arrived.
struct NoticesView: View {
    @Environment(AppModel.self) private var model
    @State private var all = Loader<NoticesReply>()
    @State private var group = ""
    @State private var problem: String?

    static func symbol(_ group: String) -> String {
        switch group { case "servers": return "server.rack"; case "reminders": return "alarm"; case "deadlines": return "graduationcap"; case "calendar": return "calendar"; case "email": return "envelope"; case "automations": return "clock.arrow.2.circlepath"; case "briefings": return "sun.horizon"; default: return "bell" }
    }

    var body: some View {
        List {
            if let problem = problem ?? all.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let now = all.value {
                if let until = now.mutedUntil { Label("Do Not Disturb until \(Wall.moment(until, now: now.now))", systemImage: "moon.fill").foregroundStyle(Theme.warn).row() }
                Section {
                    Picker("Show", selection: $group) { Text("Everything").tag(""); ForEach(now.groups, id: \.self) { g in let n = now.items.filter { $0.group == g && !$0.read }.count; Text("\(g.prefix(1).uppercased() + g.dropFirst())\(n > 0 ? " (\(n))" : "")").tag(g) } }.row()
                }
                let some = now.items.filter { group.isEmpty || $0.group == group }
                ForEach([false, true], id: \.self) { read in
                    let these = some.filter { $0.read == read }
                    if !these.isEmpty { Section(read ? "Read" : "New") { ForEach(these) { row($0, now) } } }
                }
                if some.isEmpty { ContentUnavailableView("Nothing to tell", systemImage: "bell").listRowBackground(Color.clear) }
            }
        }
        .jarvisList()
        .overlay { if !model.ready { Unavailable().background(Theme.background) } else if all.value == nil, all.problem == nil { ProgressView() } }
        .navigationTitle("Notifications").navigationBarTitleDisplayMode(.inline)
        .toolbar {
            Menu("More", systemImage: "ellipsis.circle") {
                Button("Mark all as read", systemImage: "checkmark.circle") { Task { await change(["what": "read_all"]) } }
                Button("Delete the read ones", systemImage: "trash", role: .destructive) { Task { await change(["what": "clear"]) } }
            }
            NavigationLink { NotificationsView() } label: { Label("Alerts and settings", systemImage: "slider.horizontal.3") }
        }
        .refreshable { await load() }
        .task(id: "\(model.connections)|\(model.phone?.notices ?? 0)") { await load() }
    }

    private func row(_ n: NoticesReply.Notice, _ now: NoticesReply) -> some View {
        DisclosureGroup {
            VStack(alignment: .leading, spacing: 10) {
                Text(n.details.isEmpty ? n.body : n.details).font(.subheadline).textSelection(.enabled)
                HStack {
                    if !n.link.isEmpty { Button("Open") { model.open(n.link) }.buttonStyle(.bordered) }
                    Button(n.read ? "Mark as unread" : "Mark as read") { Task { await change(["what": n.read ? "unread" : "read", "id": n.id]) } }.buttonStyle(.borderless)
                }
                .font(.subheadline)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        } label: {
            Label {
                VStack(alignment: .leading, spacing: 3) {
                    Text(n.title).font(.subheadline.weight(n.read ? .regular : .semibold))
                    Text(n.body).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                    Text("\(Wall.moment(n.made, now: now.now))\(n.urgent ? ", urgent" : "")").font(.caption2).foregroundStyle(n.urgent ? Theme.warn : .secondary)
                }
            } icon: { Image(systemName: Self.symbol(n.group)).foregroundStyle(n.urgent ? Theme.bad : n.read ? .secondary : Theme.accent) }
        }
        .swipeActions(edge: .leading) { Button(n.read ? "Unread" : "Read") { Task { await change(["what": n.read ? "unread" : "read", "id": n.id]) } }.tint(Theme.accent) }
        .swipeActions { Button("Delete", role: .destructive) { Task { await change(["what": "delete", "id": n.id]) } } }
        .row()
    }

    private func load() async { guard model.ready else { return }; problem = nil; await all.load { try await model.get("/phone/notices") }; if let n = all.value?.unread { Notifier.shared.badge(n) } }
    private func change(_ body: [String: Any]) async { do { let now: NoticesReply = try await model.post("/phone/notices", body); all.value = now; Notifier.shared.badge(now.unread); Haptic.light() } catch { problem = error.localizedDescription } }
}

/// How this app itself notifies: what iOS says about it, not what one might hope.
struct PhoneNotifications: View {
    @Environment(AppModel.self) private var model
    @State private var notifier = Notifier.shared
    @State private var state = Loader<NoticesReply>()

    var body: some View {
        @Bindable var notifier = notifier
        Section {
            if !notifier.allowed { Button("Allow notifications", systemImage: "bell.badge") { Task { await notifier.allow() } }.row() }
            Toggle("Ring reminders on this iPhone", isOn: $notifier.reminders).disabled(!notifier.allowed).row()
            Toggle("Ring Canvas deadlines", isOn: $notifier.deadlines).disabled(!notifier.allowed).row()
            Toggle("Look for news in the background", isOn: $notifier.checks).disabled(!notifier.allowed).row()
            LabeledContent("Instant alerts from Apple") { Text(push).multilineTextAlignment(.trailing).foregroundStyle(.secondary) }.row()
        } header: { Text("On this iPhone") } footer: {
            Text("Reminders and deadlines ring at their time even when the app is closed; they're set each time the app connects. Looking in the background happens when iOS allows it, sometimes hours apart, so it isn't enough for urgent server alerts. Those need instant alerts\(state.value.map { $0.webPhones > 0 ? "; until then the old Jarvis Alerts page keeps bringing them" : "" } ?? "").")
        }
        .onChange(of: "\(notifier.reminders)\(notifier.deadlines)") { Task { await notifier.plan(force: true) } }
        .task { await state.load { try await model.get("/phone/notices") } }
        if let now = state.value {
            Section {
                ForEach(now.groups.filter { $0 != "other" }, id: \.self) { g in
                    Toggle(g.prefix(1).uppercased() + g.dropFirst(), isOn: .init(get: { !now.inAppOnly.contains(g) }, set: { on in Task { if let new: NoticesReply = try? await model.post("/phone/notices", ["what": "group", "id": g, "on": on]) { state.value = new } } })).row()
                }
            } header: { Text("Notify me about") } footer: { Text("What's off is still listed in the app. Urgent things always come through.") }
        }
    }

    private var push: String {
        guard notifier.allowed else { return "Notifications aren't allowed yet" }
        switch notifier.push {
        case .unknown, .asking: return "Asking Apple"
        case .refused: return "Not possible with this signature"
        case .working: return state.value?.appleKey == true ? "Working" : "The iPhone is ready; Server 2 needs the key"
        }
    }
}
