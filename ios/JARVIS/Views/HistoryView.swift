import SwiftUI

/// What he and Jarvis said, on any device, kept on Server 2 for 90 days.
struct HistoryView: View {
    @Environment(AppModel.self) private var model
    @State private var words = ""
    @State private var loader = Loader<HistoryReply>()

    var body: some View {
        List {
            if let problem = loader.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            ForEach(loader.value?.sessions ?? []) { session in
                NavigationLink { SessionView(session: session, now: model.about?.now) } label: {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(session.turns.first?.said ?? "").lineLimit(1)
                        Text(hit(session)).font(.subheadline).foregroundStyle(.secondary).lineLimit(2)
                        Text("\(Wall.moment(session.started, now: model.about?.now)) · \(session.turns.count) \(session.turns.count == 1 ? "turn" : "turns")").font(.caption).foregroundStyle(.secondary)
                    }
                    .padding(.vertical, 2)
                }
                .row()
            }
        }
        .jarvisList()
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

    private func load() async {
        guard model.ready else { return }
        let query = words.trimmed
        await loader.load { try await model.post("/phone/history", ["query": query]) }
    }
}

private struct SessionView: View {
    var session: PastSession
    var now: String?

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 22) {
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
        .navigationTitle(Wall.dayName(session.started, now: now)).navigationBarTitleDisplayMode(.inline)
    }
}
