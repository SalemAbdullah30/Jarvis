import SwiftUI

/// Incidents, what was sent, and what may be sent. The Jarvis Alerts page stays the one that rings: a sideloaded app can't receive Apple's
/// notifications, and showing them here too would only make each come twice.
struct NotificationsView: View {
    @Environment(AppModel.self) private var model
    @State private var alerts = Loader<AlertsReply>()
    @State private var all = Loader<ManageReply>()
    @State private var part = 0
    @State private var problem: String?
    @State private var from = Date()
    @State private var to = Date()

    var body: some View {
        List {
            Picker("Show", selection: $part) { Text("Alerts").tag(0); Text("Sent").tag(1); Text("Settings").tag(2) }.pickerStyle(.segmented).listRowBackground(Color.clear).listRowInsets(.init())
            if let problem = problem ?? alerts.problem ?? all.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            switch part { case 0: incidents; case 1: sent; default: settings }
        }
        .jarvisList()
        .overlay { if !model.ready { Unavailable().background(Theme.background) } else if alerts.value == nil, alerts.problem == nil { ProgressView() } }
        .navigationTitle("Notifications").navigationBarTitleDisplayMode(.inline)
        .environment(\.timeZone, Wall.zone).environment(\.calendar, Wall.calendar)
        .refreshable { await load() }
        .task(id: model.connections) { await load() }
    }

    @ViewBuilder private var incidents: some View {
        if let reply = alerts.value {
            let now = all.value?.now ?? model.about?.now
            if reply.incidents.isEmpty { Section { Label("No incidents in the last 90 days", systemImage: "checkmark.shield").row() } }
            ForEach([true, false], id: \.self) { open in
                let some = reply.incidents.filter { $0.open == open }
                if !some.isEmpty {
                    Section(open ? "Now" : "Over") {
                        ForEach(some) { one in
                            DisclosureGroup {
                                VStack(alignment: .leading, spacing: 8) {
                                    ForEach([one.what, one.why, one.do].filter { !$0.isEmpty }, id: \.self) { Text($0).font(.subheadline) }
                                    Text("\(Wall.moment(one.started, now: now))\(one.ended.map { " to \(Wall.moment($0, now: now))" } ?? "")").font(.caption).foregroundStyle(.secondary)
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                            } label: {
                                Label { VStack(alignment: .leading, spacing: 2) { Text(one.title); Text(one.known ? "Expected" : one.level.capitalized).font(.caption).foregroundStyle(.secondary) } } icon: {
                                    Image(systemName: open ? "exclamationmark.triangle.fill" : "checkmark.circle").foregroundStyle(open ? one.level == "critical" ? Theme.bad : Theme.warn : .secondary)
                                }
                            }
                            .row()
                        }
                    }
                }
            }
            Section { } footer: { Text(reply.lastRound.map { "Server 2 last checked every machine at \(Wall.time($0))." } ?? "The watch hasn't run yet.") }
        }
    }

    @ViewBuilder private var sent: some View {
        if let reply = alerts.value {
            Section { Text(reply.delivery).font(.subheadline).foregroundStyle(.secondary).row() }
            if reply.phones == 0 {
                Section { CommandRow(command: "jarvis alerts pair").row() } header: { Text("Get notifications on this iPhone") } footer: { Text("In Safari, open the server's https address, Share > Add to Home Screen, open Jarvis Alerts there and type the code this command shows on Server 2.") }
            }
            Section {
                if reply.notices.isEmpty { Text("Nothing was sent yet.").foregroundStyle(.secondary).row() }
                ForEach(reply.notices) { n in
                    VStack(alignment: .leading, spacing: 3) {
                        Text(n.title).font(.subheadline.weight(.semibold))
                        Text(n.body).font(.subheadline).foregroundStyle(.secondary)
                        Text("\(Wall.moment(n.made, now: all.value?.now)) · \(n.arrived ? "arrived" : n.problem.isEmpty ? "sent" : "not sent: \(n.problem)")").font(.caption).foregroundStyle(.secondary)
                    }
                    .row()
                }
            }
        }
    }

    @ViewBuilder private var settings: some View {
        if let reply = alerts.value {
            Section {
                if let until = reply.mutedUntil { LabeledContent("Muted until", value: Wall.moment(until, now: all.value?.now)).row(); Button("Unmute") { Task { await alert(["what": "mute", "minutes": 0]) } }.row() }
                else { Menu("Mute for a while") { ForEach([(60, "1 hour"), (240, "4 hours"), (720, "12 hours"), (1440, "1 day")], id: \.0) { m, name in Button(name) { Task { await alert(["what": "mute", "minutes": m]) } } } }.row() }
                Button("Send a test notification") { Task { await alert(["what": "test"]) } }.disabled(reply.phones == 0).row()
            } footer: { Text("Notifications come through the Jarvis Alerts page on your Home Screen. This app doesn't send its own, so nothing comes twice.") }
        }
        if let m = all.value {
            Section("Tell me without being asked") {
                ForEach(m.tells) { tell in Toggle(isOn: .init(get: { tell.on }, set: { on in Task { await change("tell", tell.id, on ? "on" : "off") } })) { VStack(alignment: .leading, spacing: 2) { Text(tell.name); Text(tell.what).font(.caption).foregroundStyle(.secondary) } }.row() }
                Stepper("At most \(m.mostPerDay) a day", value: .init(get: { m.mostPerDay }, set: { n in Task { await change("most", "", "\(n)") } }), in: 1...50).row()
            }
            Section {
                DatePicker("From", selection: $from, displayedComponents: .hourAndMinute).row()
                DatePicker("To", selection: $to, displayedComponents: .hourAndMinute).row()
                Button("Save quiet hours") { Task { await change("quiet", "", "\(clock(from))-\(clock(to))") } }.disabled(clock(from) == m.quietFrom && clock(to) == m.quietTo).row()
                Toggle("Say reminders out loud on Server 2", isOn: .init(get: { m.aloud }, set: { on in Task { await change("aloud", "", on ? "on" : "off") } })).row()
                if m.hushed > 0 { Button("Hear the \(m.hushed) silenced server \(m.hushed == 1 ? "alert" : "alerts") again") { Task { await change("hushed", "", "") } }.row() }
            } header: { Text("Quiet hours") } footer: { Text("Only urgent things come through then.") }
            ForEach(["morning", "evening", "weekly"], id: \.self) { kind in
                Section("In the \(kind) briefing") {
                    let have = m.briefings[kind] ?? []
                    DisclosureGroup(have.isEmpty ? "Only the greeting" : "\(have.count) parts") {
                        ForEach(m.sections, id: \.self) { s in Toggle(s.prefix(1).uppercased() + s.dropFirst(), isOn: .init(get: { have.contains(s) }, set: { on in Task { await change("briefing", kind, m.sections.filter { $0 == s ? on : have.contains($0) }.joined(separator: ",")) } })) }
                    }
                    .row()
                }
            }
        }
    }

    private func clock(_ date: Date) -> String { let c = Wall.calendar.dateComponents([.hour, .minute], from: date); return String(format: "%02d:%02d", c.hour ?? 0, c.minute ?? 0) }

    private func load() async {
        guard model.ready else { return }
        problem = nil
        async let one: Void = alerts.load { try await model.get("/phone/alerts") }
        async let two: Void = all.load { try await model.get("/phone/manage") }
        _ = await (one, two)
        if let m = all.value { from = Wall.date("2026-01-01T\(m.quietFrom)") ?? from; to = Wall.date("2026-01-01T\(m.quietTo)") ?? to }
    }

    private func alert(_ body: [String: Any]) async {
        do { alerts.value = try await model.post("/phone/alerts", body, timeout: 30); problem = nil; Haptic.done(true) } catch { problem = error.localizedDescription; Haptic.done(false) }
    }

    private func change(_ what: String, _ id: String, _ value: String) async {
        do { let after: ManageReply = try await model.post("/phone/manage", ["what": what, "id": id, "value": value]); all.value = after; problem = after.problem; Haptic.light() } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}
