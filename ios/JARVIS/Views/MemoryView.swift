import SwiftUI

/// What Jarvis keeps about him, on Server 2. The same list he answers from, so a change here counts at once.
struct MemoryView: View {
    @Environment(AppModel.self) private var model
    @State private var all = Loader<ManageReply>()
    @State private var words = ""
    @State private var editing: ManageReply.Fact?
    @State private var adding = false
    @State private var text = ""
    @State private var problem: String?
    @State private var deleting: ManageReply.Fact?
    @State private var seen = Loader<SeenReply>()
    @State private var clearing = false
    private static let kinds = ["About me", "People", "Preferences", "Work and study", "Home and devices", "Other"]

    private var facts: [ManageReply.Fact] { (all.value?.memory ?? []).filter { words.trimmed.isEmpty || $0.text.localizedCaseInsensitiveContains(words.trimmed) } }

    var body: some View {
        List {
            if let problem = problem ?? all.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            ForEach(Self.kinds, id: \.self) { kind in
                let some = facts.filter { ($0.category ?? "Other") == kind }
                if !some.isEmpty {
                    Section(kind) {
                        ForEach(some) { fact in
                            Button { text = fact.text; editing = fact } label: {
                                VStack(alignment: .leading, spacing: 3) { Text(fact.text); Text("Since \(Wall.dayName(fact.created, now: all.value?.now))").font(.caption).foregroundStyle(.secondary) }.frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                            }
                            .buttonStyle(.plain).accessibilityHint("Edit")
                            .contextMenu { Menu("Move to") { ForEach(Self.kinds.filter { $0 != kind }, id: \.self) { k in Button(k) { Task { await change("sort_memory", fact.id, k) } } } }; Button("Forget", role: .destructive) { deleting = fact } }
                            .swipeActions(allowsFullSwipe: false) { Button("Forget", role: .destructive) { deleting = fact } }
                            .row()
                        }
                    }
                }
            }
            if !facts.isEmpty { Section { } footer: { Text("Kept on Server 2 until you forget them. Tap to correct, hold to move, swipe to forget. Passwords, keys and card numbers are refused.") } }
            if words.isEmpty {
                Section {
                    NavigationLink { HistoryView() } label: { Label("Conversations, kept 90 days", systemImage: "text.bubble") }.row()
                    if let seen = seen.value {
                        DisclosureGroup("What he saw, kept \(seen.days) days (\(seen.items.count))") {
                            ForEach(seen.items, id: \.self) { s in VStack(alignment: .leading, spacing: 2) { Text(s.said).font(.subheadline); Text(Wall.moment(s.at, now: all.value?.now)).font(.caption).foregroundStyle(.secondary) } }
                            if !seen.items.isEmpty { Button("Erase all of it", role: .destructive) { clearing = true } }
                        }
                        .row()
                    }
                } header: { Text("Not permanent") } footer: { Text("These are separate: deleting a conversation or what he saw never removes a memory above. Of what he saw only words are kept, no pictures.") }
            }
        }
        .jarvisList()
        .overlay {
            if !model.ready { Unavailable().background(Theme.background) }
            else if all.value == nil, all.problem == nil { ProgressView() }
            else if facts.isEmpty, all.value != nil, seen.value?.items.isEmpty != false { if words.isEmpty { ContentUnavailableView("Nothing remembered yet", systemImage: "brain", description: Text("Say \"remember that …\" to Jarvis, or tap +.")) } else { ContentUnavailableView.search(text: words) } }
        }
        .searchable(text: $words, prompt: "Search memories")
        .navigationTitle("Memory").navigationBarTitleDisplayMode(.inline)
        .toolbar { Button("Add", systemImage: "plus") { text = ""; adding = true }.disabled(all.value == nil) }
        .confirmationDialog("Erase everything he has noted about what he saw?", isPresented: $clearing, titleVisibility: .visible) { Button("Erase", role: .destructive) { Task { await seen.load { try await model.post("/phone/seen", [:]) } } } }
        .refreshable { await load() }
        .task(id: model.connections) { await load() }
        .alert("Remember this", isPresented: $adding) { TextField("My favourite …", text: $text); Button("Cancel", role: .cancel) {}; Button("Save") { Task { await change("save_memory", "", text) } } }
        .alert("Edit memory", isPresented: .init(get: { editing != nil }, set: { if !$0 { editing = nil } }), presenting: editing) { fact in
            TextField("Memory", text: $text)
            Button("Cancel", role: .cancel) {}
            Button("Save") { Task { await change("save_memory", fact.id, text) } }
        }
        .confirmationDialog("Forget \"\(deleting?.text ?? "")\"?", isPresented: .init(get: { deleting != nil }, set: { if !$0 { deleting = nil } }), titleVisibility: .visible, presenting: deleting) { fact in
            Button("Forget", role: .destructive) { Task { await change("forget", fact.id, "") } }
        }
    }

    private func load() async { guard model.ready else { return }; problem = nil; await all.load { try await model.get("/phone/manage") }; await seen.load { try await model.get("/phone/seen") } }

    private func change(_ what: String, _ id: String, _ value: String) async {
        do { let after: ManageReply = try await model.post("/phone/manage", ["what": what, "id": id, "value": value.trimmed]); all.value = after; problem = after.problem; Haptic.done(after.problem == nil) } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}
