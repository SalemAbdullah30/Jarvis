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

    private var facts: [ManageReply.Fact] { (all.value?.memory ?? []).filter { words.trimmed.isEmpty || $0.text.localizedCaseInsensitiveContains(words.trimmed) } }

    var body: some View {
        List {
            if let problem = problem ?? all.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            Section {
                ForEach(facts) { fact in
                    Button { text = fact.text; editing = fact } label: {
                        VStack(alignment: .leading, spacing: 3) { Text(fact.text); Text("Since \(Wall.dayName(fact.created, now: all.value?.now))").font(.caption).foregroundStyle(.secondary) }.frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                    }
                    .buttonStyle(.plain).accessibilityHint("Edit")
                    .swipeActions(allowsFullSwipe: false) { Button("Forget", role: .destructive) { deleting = fact } }
                    .row()
                }
            } footer: { if !facts.isEmpty { Text("Kept on Server 2 only. Swipe to forget. Passwords, keys and card numbers are refused.") } }
        }
        .jarvisList()
        .overlay {
            if !model.ready { Unavailable().background(Theme.background) }
            else if all.value == nil, all.problem == nil { ProgressView() }
            else if facts.isEmpty, all.value != nil { if words.isEmpty { ContentUnavailableView("Nothing remembered yet", systemImage: "brain", description: Text("Say \"remember that …\" to Jarvis, or tap +.")) } else { ContentUnavailableView.search(text: words) } }
        }
        .searchable(text: $words, prompt: "Search memories")
        .navigationTitle("Memory").navigationBarTitleDisplayMode(.inline)
        .toolbar { Button("Add", systemImage: "plus") { text = ""; adding = true }.disabled(all.value == nil) }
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

    private func load() async { guard model.ready else { return }; problem = nil; await all.load { try await model.get("/phone/manage") } }

    private func change(_ what: String, _ id: String, _ value: String) async {
        do { let after: ManageReply = try await model.post("/phone/manage", ["what": what, "id": id, "value": value.trimmed]); all.value = after; problem = after.problem; Haptic.done(after.problem == nil) } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}
