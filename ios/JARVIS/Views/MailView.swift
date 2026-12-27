import SwiftUI

/// All inboxes together, or one. Reading only; a draft or a message goes out after he has seen it and confirmed.
struct MailView: View {
    @Environment(AppModel.self) private var model
    @State private var mail = Loader<MailReply>()
    @State private var account = ""
    @State private var only = "all"
    @State private var words = ""
    @State private var scope = "all"
    @State private var summary: String?
    @State private var summing = false

    var body: some View {
        List {
            if let problem = mail.problem ?? mail.value?.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let now = mail.value, !now.accounts.isEmpty {
                Section {
                    if now.accounts.count > 1 {
                        Picker("Inbox", selection: $account) {
                            Text("All inboxes\(count(now.accounts.compactMap(\.unread).reduce(0, +)))").tag("")
                            ForEach(now.accounts) { Text("\($0.name)\(count($0.unread ?? 0))").tag($0.id) }
                        }
                        .row()
                    }
                    Picker("Show", selection: $only) { Text("All").tag("all"); Text("Unread").tag("unread"); Text("Important").tag("important") }.pickerStyle(.segmented).row()
                    Button { Task { await sum() } } label: { HStack { Label("Summarise unread email", systemImage: "text.append"); if summing { Spacer(); ProgressView() } } }.disabled(summing).row()
                    if let summary { Text(summary).textSelection(.enabled).row() }
                }
                Section {
                    if now.items.isEmpty { Text(words.isEmpty ? "Nothing here" : "Nothing found").foregroundStyle(.secondary).row() }
                    ForEach(now.items) { one in NavigationLink { MessageView(head: one, box: now.accounts.first { $0.id == one.account }) } label: { row(one, now) }.row() }
                } footer: { Text("The newest 40. Your messages are read on Server 2 and summarised by its own model; nothing goes to another service.") }
            }
        }
        .jarvisList()
        .overlay {
            if !model.ready { Unavailable().background(Theme.background) }
            else if mail.value == nil, mail.problem == nil { ProgressView() }
            else if mail.value?.accounts.isEmpty == true { ContentUnavailableView { Label("No email connected", systemImage: "envelope") } description: { Text("Connect Google, Hotmail, Outlook or Microsoft 365.") } actions: { NavigationLink("Accounts") { AccountsView() }.buttonStyle(.bordered) } }
        }
        .navigationTitle("Email").navigationBarTitleDisplayMode(.inline)
        .searchable(text: $words, prompt: "Search email")
        .searchScopes($scope) { Text("Everything").tag("all"); Text("Sender").tag("from"); Text("Subject").tag("subject") }
        .refreshable { await load() }
        .task(id: "\(model.connections)|\(account)|\(only)|\(words)|\(scope)") {
            if !words.isEmpty { try? await Task.sleep(for: .milliseconds(450)) }
            guard !Task.isCancelled else { return }
            await load()
        }
    }

    private func count(_ n: Int) -> String { n > 0 ? " (\(n))" : "" }

    private func row(_ m: MailHead, _ now: MailReply) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 6) {
                if m.unread { StatusDot(color: Theme.accent) }
                Text(m.from.isEmpty ? "Someone" : m.from).font(.subheadline.weight(m.unread ? .semibold : .regular)).lineLimit(1)
                Spacer()
                if m.attachments { Image(systemName: "paperclip").font(.caption).foregroundStyle(.secondary).accessibilityLabel("Has attachments") }
                Text(Wall.dayName(m.at, now: model.about?.now) == "Today" ? Wall.time(m.at) : Wall.dayName(m.at, now: model.about?.now)).font(.caption).foregroundStyle(.secondary)
            }
            Text(m.subject.isEmpty ? "No subject" : m.subject).font(.subheadline).lineLimit(1)
            Text(m.snippet).font(.caption).foregroundStyle(.secondary).lineLimit(2)
            if account.isEmpty, now.accounts.count > 1, let box = now.accounts.first(where: { $0.id == m.account }) { Text(box.name).font(.caption2).foregroundStyle(Theme.accent) }
        }
        .accessibilityElement(children: .combine).accessibilityValue(m.unread ? "Unread" : "")
    }

    private func load() async {
        guard model.ready else { return }
        var body: [String: Any] = ["what": "list", "account": account, "unread": only == "unread", "important": only == "important"]
        if !words.trimmed.isEmpty { body[scope == "all" ? "query" : scope] = words.trimmed }
        await mail.load { try await model.post("/phone/mail", body, timeout: 40) }
    }

    private func sum() async {
        summing = true
        defer { summing = false }
        do { let r: Said = try await model.post("/phone/mail", ["what": "unread_summary", "account": account], timeout: 90); summary = r.say } catch { summary = error.localizedDescription }
    }
}

struct MessageView: View {
    @Environment(AppModel.self) private var model
    var head: MailHead
    var box: MailReply.Box?
    @State private var mail = Loader<MailWhole>()
    @State private var summary: String?
    @State private var busy = ""
    @State private var writing: Letter?

    struct Letter: Identifiable { let id = UUID(); var text: String }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Text(head.subject.isEmpty ? "No subject" : head.subject).font(.title3.weight(.semibold)).textSelection(.enabled)
                VStack(alignment: .leading, spacing: 2) {
                    Text(head.from).font(.subheadline.weight(.semibold))
                    Text(head.address).font(.caption).foregroundStyle(.secondary).textSelection(.enabled)
                    Text("\(Wall.moment(head.at, now: model.about?.now))\(box.map { ", in \($0.name)" } ?? "")").font(.caption).foregroundStyle(.secondary)
                }
                HStack {
                    Button("Summarise", systemImage: "text.append") { Task { await sum() } }
                    Button("Draft a reply", systemImage: "arrowshape.turn.up.left") { Task { await draft() } }
                    if !busy.isEmpty { ProgressView() }
                }
                .buttonStyle(.bordered).font(.subheadline).disabled(!busy.isEmpty)
                if let summary { Text(summary).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading).padding(12).background(Theme.surface, in: .rect(cornerRadius: 12)) }
                if let problem = mail.problem { ProblemRow(text: problem) { Task { await load() } } }
                if let all = mail.value {
                    ForEach(all.files, id: \.self) { f in Label("\(f.name), \(ByteCountFormatter.string(fromByteCount: f.bytes, countStyle: .file))", systemImage: "paperclip").font(.footnote).foregroundStyle(.secondary) }
                    Divider()
                    Text(all.text.isEmpty ? "This message has no text." : all.text).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading).environment(\.layoutDirection, all.text.prefix(200).description.isArabic ? .rightToLeft : .leftToRight)
                    Text("Pictures and tracking in the message aren't loaded.").font(.caption).foregroundStyle(.secondary)
                } else if mail.problem == nil { ProgressView().frame(maxWidth: .infinity) }
            }
            .padding(16)
        }
        .background(Theme.background)
        .navigationTitle(head.from).navigationBarTitleDisplayMode(.inline)
        .toolbar { Button("Remind me to reply", systemImage: "alarm") { model.tell("remind me to reply to \(head.from) tomorrow at 9 am") } }
        .task { await load() }
        .sheet(item: $writing) { letter in ReplySheet(head: head, box: box, text: letter.text) }
    }

    private func body(_ what: String) -> [String: Any] { ["what": what, "account": head.account, "id": head.id] }
    private func load() async { await mail.load { try await model.post("/phone/mail", body("read"), timeout: 30) } }
    private func sum() async { busy = "sum"; defer { busy = "" }; do { let r: Said = try await model.post("/phone/mail", body("summary"), timeout: 90); summary = r.say } catch { summary = error.localizedDescription } }
    private func draft() async {
        busy = "draft"
        defer { busy = "" }
        do { let r: Said = try await model.post("/phone/mail", body("reply"), timeout: 90); if let text = r.text { writing = Letter(text: text) } else { summary = r.say } } catch { summary = error.localizedDescription }
    }
}

private struct ReplySheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var head: MailHead
    var box: MailReply.Box?
    @State var text: String
    @State private var problem: String?
    @State private var busy = false
    @State private var sending = false

    var body: some View {
        NavigationStack {
            Form {
                if let problem { ProblemRow(text: problem).row() }
                Section { LabeledContent("To", value: head.address).row(); LabeledContent("Subject", value: subject).row(); if let box { LabeledContent("From", value: box.address).row() } }
                Section { TextField("Reply", text: $text, axis: .vertical).lineLimit(8...30).row() } footer: { Text(box?.write == true ? "Written by Jarvis's own model on Server 2: read it before it goes. [Brackets] are for you to fill in." : "This account is read only, so the reply can't be saved or sent from here. Copy it, or allow drafts and sending under Settings, Accounts.") }
                Section {
                    Button("Copy", systemImage: "doc.on.doc") { UIPasteboard.general.string = text; Haptic.light() }.row()
                    if box?.write == true {
                        Button("Save as a draft", systemImage: "tray.and.arrow.down") { Task { await write("draft") } }.row()
                        Button("Send", systemImage: "paperplane") { sending = true }.row()
                    }
                }
            }
            .scrollContentBackground(.hidden).background(Theme.background).disabled(busy)
            .navigationTitle("Reply").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }; if busy { ToolbarItem(placement: .primaryAction) { ProgressView() } } }
            .confirmationDialog("Send this to \(head.address)?", isPresented: $sending, titleVisibility: .visible) { Button("Send") { Task { await write("send") } } }
        }
    }

    private var subject: String { head.subject.lowercased().hasPrefix("re:") ? head.subject : "Re: \(head.subject)" }

    private func write(_ what: String) async {
        busy = true
        defer { busy = false }
        do {
            let r: Said = try await model.post("/phone/mail", ["what": what, "account": head.account, "id": head.id, "to": head.address, "subject": subject, "text": text, "confirmed": what == "send"], timeout: 40)
            Haptic.done(r.ok == true)
            if r.ok == true { dismiss() } else { problem = r.say }
        } catch { problem = error.localizedDescription; Haptic.done(false) }
    }
}
