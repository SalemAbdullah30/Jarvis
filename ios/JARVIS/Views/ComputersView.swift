import SwiftUI

/// Which computer his orders are for. Conversation, memory, the microphone and the cameras stay with Server 2 whichever is chosen.
struct ComputersView: View {
    @Environment(AppModel.self) private var model
    @State private var all = Loader<ComputersReply>()
    @State private var said: String?
    @State private var busy = false

    var body: some View {
        List {
            if let problem = all.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let now = all.value {
                Section {
                    ForEach(now.computers) { one in
                        Button { Task { await choose(one.id) } } label: {
                            HStack(spacing: 12) {
                                Image(systemName: one.platform == "windows" || one.kind == "pc" ? "desktopcomputer" : "server.rack").frame(width: 26).foregroundStyle(one.active ? Theme.accent : .secondary)
                                VStack(alignment: .leading, spacing: 2) {
                                    HStack(spacing: 6) { Text(one.name).foregroundStyle(.primary); StatusDot(color: one.online ? Theme.good : Theme.bad) }
                                    Text(one.detail).font(.caption).foregroundStyle(.secondary)
                                }
                                Spacer()
                                if one.active { Image(systemName: "checkmark").foregroundStyle(Theme.accent) }
                            }
                            .contentShape(.rect)
                        }
                        .disabled(busy).accessibilityValue(one.active ? "Chosen" : one.online ? "Online" : "Offline").row()
                    }
                    if let said { Text(said).font(.subheadline).row() }
                } header: { Text("Your orders are for \(now.activeName)") } footer: { Text("Your conversation, his memory, the microphone and the cameras stay the same whichever you choose. Say it too: \"switch to\" and the computer's name.") }
                Section("Screen") {
                    NavigationLink { TvView() } label: {
                        Label { VStack(alignment: .leading, spacing: 2) { Text(now.tv.paired ? now.tv.name : "TV"); Text(!now.tv.paired ? "Not paired" : !now.tv.connected ? "Can't be reached" : now.tv.on == true ? "On" : "Off").font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: "tv") }
                    }
                    .row()
                    if let on = now.computers.first(where: \.active), on.control { NavigationLink { DesktopView(computer: on.id, name: on.name) } label: { Label("\(on.name): screen and control", systemImage: "cursorarrow.rays") }.row() }
                }
            }
        }
        .jarvisList()
        .overlay { if !model.ready { Unavailable().background(Theme.background) } else if all.value == nil, all.problem == nil { ProgressView() } }
        .navigationTitle("Computers").navigationBarTitleDisplayMode(.inline)
        .toolbar { if busy { ProgressView() } }
        .refreshable { await load() }
        .task(id: model.connections) { await load() }
    }

    private func load() async { guard model.ready else { return }; await all.load { try await model.get("/phone/computers") } }

    private func choose(_ id: String) async {
        busy = true
        defer { busy = false }
        do {
            let now: ComputersReply = try await model.post("/phone/computers", ["what": "select", "id": id], timeout: 30)
            (all.value, said) = (now, now.say)
            model.computer = now.activeName
            Haptic.done(now.ok != false)
        } catch { said = error.localizedDescription; Haptic.done(false) }
    }
}
