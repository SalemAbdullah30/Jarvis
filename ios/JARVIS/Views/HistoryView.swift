import SwiftUI

/// What he and Jarvis said, on any device, kept on Server 2 for 90 days.
struct HistoryView: View {
    @Environment(AppModel.self) private var model
    @State private var words = ""
    @State private var loader = Loader<HistoryReply>()
    @State private var naming: PastSession?
    @State private var deleting: PastSession?
    @State private var name = ""
    @State private var problem: String?

    var body: some View {
        List {
            if let problem = problem ?? loader.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            ForEach(loader.value?.sessions ?? []) { session in
                NavigationLink { SessionView(session: session, now: model.about?.now) } label: {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(session.title).lineLimit(1)
                        Text(hit(session)).font(.subheadline).foregroundStyle(.secondary).lineLimit(2)
                        Text("\(Wall.moment(session.started, now: model.about?.now)) · \(session.turns.count) \(session.turns.count == 1 ? "turn" : "turns")").font(.caption).foregroundStyle(.secondary)
                    }
                    .padding(.vertical, 2)
                }
                .swipeActions {
                    Button("Delete", role: .destructive) { deleting = session }
                    Button("Rename") { name = session.name ?? ""; naming = session }.tint(Theme.accent)
                }
                .row()
            }
        }
        .jarvisList()
        .alert("Name of this conversation", isPresented: .init(get: { naming != nil }, set: { if !$0 { naming = nil } }), presenting: naming) { one in TextField(one.turns.first?.said ?? "", text: $name); Button("Cancel", role: .cancel) {}; Button("Save") { Task { await change("rename", one, name) } } }
        .confirmationDialog("Delete this conversation? What you asked Jarvis to remember stays.", isPresented: .init(get: { deleting != nil }, set: { if !$0 { deleting = nil } }), titleVisibility: .visible, presenting: deleting) { one in Button("Delete", role: .destructive) { Task { await change("delete", one, "") } } }
        .overlay {
            if !model.ready { Unavailable() }
            else if let value = loader.value, value.sessions.isEmpty {
                if words.isEmpty { ContentUnavailableView("No conversations yet", systemImage: "text.bubble") } else { ContentUnavailableView.search(text: words) }
            } else if loader.value == nil, loader.problem == nil { ProgressView() }
        }
        .navigationTitle("History").navigationBarTitleDisplayMode(.inline)
        .searchable(text: $words, placement: .navigationBarDrawer(displayMode: .always), prompt: "Search conversations")
        .task(id: "\(words)|\(model.connections)") {
            if !words.isEmpty { try? await Task.sleep(for: .milliseconds(300)) }
            guard !Task.isCancelled else { return }
            await load()
        }
        .refreshable { await load() }
    }

    /// The line that holds what was searched for, or the first answer.
    private func hit(_ session: PastSession) -> String {
        guard let word = words.split(separator: " ").first else { return session.turns.first?.reply ?? "" }
        for turn in session.turns { for text in [turn.said, turn.reply] where text.localizedCaseInsensitiveContains(word) { return text } }
        return session.turns.first?.reply ?? ""
    }

    private func change(_ what: String, _ one: PastSession, _ name: String) async {
        do { let r: Said = try await model.post("/phone/session", ["what": what, "id": one.id, "name": name]); problem = r.ok == true ? nil : r.say; Haptic.done(r.ok == true) } catch { problem = error.localizedDescription }
        await load()
    }

    private func load() async {
        guard model.ready else { return }
        let query = words.trimmed
        await loader.load { try await model.post("/phone/history", ["query": query]) }
    }
}

private struct SessionView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var session: PastSession
    var now: String?
    @State private var problem: String?

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
                if let problem { ProblemRow(text: problem) }
                ForEach(session.turns, id: \.self) { turn in
                    VStack(alignment: .leading, spacing: 10) {
                        Text(turn.said).padding(.horizontal, 14).padding(.vertical, 10).background(Theme.raised, in: .rect(cornerRadius: 18)).frame(maxWidth: .infinity, alignment: .trailing).padding(.leading, 48)
                        Text(turn.reply).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading).environment(\.layoutDirection, turn.reply.isArabic ? .rightToLeft : .leftToRight)
                        Text(Wall.time(turn.at)).font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            .padding(16)
        }
        .background(Theme.background)
        .navigationTitle(session.name ?? Wall.dayName(session.started, now: now)).navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ShareLink(item: session.turns.map { "Me: \($0.said)\nJarvis: \($0.reply)" }.joined(separator: "\n\n"))
            Button("Continue") { Task { problem = await model.conversation.goOn(session); if problem == nil { model.tab = .jarvis; dismiss() } } }.disabled(!model.isOnline)
        }
    }
}
