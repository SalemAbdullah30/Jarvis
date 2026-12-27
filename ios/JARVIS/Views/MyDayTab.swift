import SwiftUI

struct MyDayTab: View {
    @Environment(AppModel.self) private var model
    @State private var agenda = Loader<AgendaReply>()
    @State private var parts: [String: DayPart] = [:]
    @State private var broken: [String: String] = [:]
    @State private var edited: TaskDraft?
    @State private var planned: ItemDraft?
    @State private var brief: Briefing?
    @State private var problem: String?
    @State private var loadedAt = Date.distantPast
    @State private var alerts = Loader<AlertsReply>()

    /// The parts of the day in his order, and those he doesn't want here.
    @AppStorage("dayOrder") private var order = ""
    @AppStorage("dayHidden") private var hidden = ""
    @State private var path: [Place] = []
    @State private var arranging = false
    enum Place: String, Hashable { case calendar, email, notices }
    static let parts: [(id: String, name: String)] = [("servers", "Servers"), ("tasks", "Tasks"), ("reminders", "Reminders"), ("calendar", "Calendar"), ("assignments", "OSU Canvas"), ("email", "Email"), ("news", "News")]
    private var arranged: [String] { let mine = order.split(separator: ",").map(String.init).filter { id in Self.parts.contains { $0.id == id } }; return mine + Self.parts.map(\.id).filter { !mine.contains($0) } }
    private var hiding: Set<String> { Set(hidden.split(separator: ",").map(String.init)) }

    enum Briefing: String, Identifiable { case morning, evening, weekly; var id: String { rawValue } }

    var body: some View {
        NavigationStack(path: $path) {
            List {
                if let problem = problem ?? agenda.problem { ProblemRow(text: problem) { Task { await load(force: true) } }.row() }
                Section {
                    report("weather", "cloud.sun")
                    report("prayer", "moon.stars")
                    HStack(spacing: 10) {
                        ForEach([Briefing.morning, .evening, .weekly]) { kind in
                            Button { brief = kind } label: { Text(kind.rawValue.capitalized).lineLimit(1).minimumScaleFactor(0.7).frame(maxWidth: .infinity) }.buttonStyle(.bordered)
                        }
                    }
                    .accessibilityElement(children: .contain).accessibilityLabel("Briefings")
                    .row()
                    NavigationLink(value: Place.calendar) { Label("Calendar", systemImage: "calendar") }.row()
                    NavigationLink(value: Place.email) { Label("Email", systemImage: "envelope") }.row()
                } header: { Text(Wall.heading(agenda.value?.now)) } footer: { Text("Briefings: morning, evening or the week ahead, put together when you tap.") }
                ForEach(arranged.filter { !hiding.contains($0) }, id: \.self) { part($0) }
            }
            .jarvisList()
            .overlay { if !model.ready { Unavailable().background(Theme.background) } else if agenda.value == nil, agenda.problem == nil { ProgressView() } }
            .navigationTitle("My Day")
            .toolbar {
                ToolbarItem(placement: .topBarLeading) { NavigationLink(value: Place.notices) { Label("Notifications", systemImage: (model.phone?.notices ?? 0) > 0 ? "bell.badge" : "bell") } }
                ToolbarItem(placement: .topBarTrailing) { Button("Arrange", systemImage: "slider.horizontal.3") { arranging = true } }
                ToolbarItem(placement: .topBarTrailing) {
                    Menu { Button("New task", systemImage: "checklist") { edited = TaskDraft(now: agenda.value?.now) }; Button("New reminder", systemImage: "alarm") { planned = ItemDraft(kind: "remind", now: agenda.value?.now) } } label: { Label("Add", systemImage: "plus") }.disabled(!model.ready)
                }
            }
            .navigationDestination(for: Place.self) { place in switch place { case .calendar: CalendarView(); case .email: MailView(); case .notices: NoticesView() } }
            .onChange(of: model.route, initial: true) { if let to = model.route, to != "talk" { model.route = nil; path = Place(rawValue: to).map { [$0] } ?? [] } }
            .sheet(isPresented: $arranging) { arrange }
            .refreshable { await load(force: true) }
            .task(id: model.connections) { await load(force: false) }
            .onChange(of: model.tab) { if model.tab == .day { Task { await load(force: false) } } }
            .sheet(item: $edited) { draft in TaskForm(draft: draft) { await loadAgenda() } }
            .sheet(item: $planned) { draft in ItemForm(draft: draft, manage: nil) { await loadAgenda() } }
            .sheet(item: $brief) { BriefingSheet(kind: $0) }
        }
    }

    @ViewBuilder private func part(_ id: String) -> some View {
        switch id {
        case "tasks": tasks
        case "reminders": reminders
        case "servers": servers
        case "calendar":
                items("calendar", "Calendar", empty: "Nothing in the next 7 days") { event in
                    row(event.title, "\(Wall.dayName(event.at, now: agenda.value?.now))\(event.allDay == true ? ", all day" : ", \(Wall.time(event.at))")")
                }
        case "assignments":
                items("assignments", "OSU Canvas", empty: parts["assignments"]?.say ?? "No upcoming assignments") { work in
                    row(work.title, "\(work.source ?? "")\((work.source ?? "").isEmpty ? "" : " · ")due \(Wall.dayName(work.at, now: agenda.value?.now).lowercased(with: nil, keep: true))\(work.allDay == true ? "" : ", \(Wall.time(work.at))")")
                }
        case "email":
                items("email", "Unread email", empty: "No new email") { mail in
                    VStack(alignment: .leading, spacing: 2) {
                        Text(mail.source?.isEmpty == false ? mail.source! : "Someone").font(.subheadline.weight(.semibold)).lineLimit(1)
                        Text(mail.title.isEmpty ? "No subject" : mail.title).font(.subheadline).lineLimit(1)
                        if let text = mail.text, !text.isEmpty { Text(text).font(.caption).foregroundStyle(.secondary).lineLimit(2) }
                    }
                }
        default:
                items("news", "News", empty: "No news") { story in
                    if let link = story.link, let url = URL(string: link), !link.isEmpty { Link(destination: url) { row(story.title, story.source ?? "") }.foregroundStyle(.primary) } else { row(story.title, story.source ?? "") }
                }
        }
    }

    /// One line about both machines; the numbers are under Devices.
    private var servers: some View {
        Section("Servers") {
            Button { model.tab = .devices } label: {
                let open = alerts.value?.incidents.filter { $0.open && !$0.known } ?? []
                Label { row(alerts.value == nil ? "Checking" : open.first?.title ?? "Both servers are fine", alerts.value?.lastRound.map { "\(open.count > 1 ? "and \(open.count - 1) more, " : "")checked at \(Wall.time($0))" } ?? "") } icon: { Image(systemName: open.isEmpty ? "checkmark.shield" : "exclamationmark.triangle.fill").foregroundStyle(open.isEmpty ? Theme.good : Theme.warn) }.contentShape(.rect)
            }
            .buttonStyle(.plain).row()
        }
    }

    // MARK: rows

    private func row(_ title: String, _ detail: String) -> some View {
        VStack(alignment: .leading, spacing: 2) { Text(title); if !detail.isEmpty { Text(detail).font(.caption).foregroundStyle(.secondary) } }
    }

    @ViewBuilder private func report(_ id: String, _ symbol: String) -> some View {
        let name = id == "weather" ? "Weather" : "Prayer times"
        if let part = parts[id], part.state == "ok" {
            Label {
                VStack(alignment: .leading, spacing: 4) {
                    Text((id == "prayer" ? part.more : part.say) ?? part.say ?? "")
                    if let more = id == "prayer" ? part.say : part.more { Text(more).font(.caption).foregroundStyle(.secondary) }
                }
            } icon: { Image(systemName: symbol) }.row()
        } else { waiting(id, name, symbol) }
    }

    @ViewBuilder private func waiting(_ id: String, _ name: String, _ symbol: String) -> some View {
        if let why = broken[id] ?? (parts[id]?.state == "failed" ? parts[id]?.say : nil) { ProblemRow(text: why) { Task { await loadPart(id) } }.row() }
        else { HStack { Label(name, systemImage: symbol); Spacer(); ProgressView() }.foregroundStyle(.secondary).row() }
    }

    @ViewBuilder private func items(_ id: String, _ name: String, empty: String, @ViewBuilder _ view: @escaping (DayPart.Item) -> some View) -> some View {
        Section {
            if let part = parts[id], part.state == "off" {
                NavigationLink { AccountsView() } label: { Label { row("Not connected", part.account == "canvas" ? "Paste your Canvas feed link" : "Connect Google, Hotmail, Outlook or Microsoft 365") } icon: { Image(systemName: "link.badge.plus") } }.row()
            } else if let part = parts[id], part.state == "ok" {
                if part.items?.isEmpty != false { Text(empty).foregroundStyle(.secondary).row() }
                ForEach(Array((part.items ?? []).prefix(8).enumerated()), id: \.offset) { view($0.element).row() }
            } else { waiting(id, name, "ellipsis") }
        } header: {
            HStack { Text(name); if id == "email", let n = parts[id]?.count, n > 0 { Text("\(n)") } }
        }
    }

    // MARK: tasks and reminders

    private var tasks: some View {
        Section("Tasks") {
            if let all = agenda.value {
                if all.tasks.isEmpty { Button("Add a task", systemImage: "plus") { edited = TaskDraft(now: all.now) }.row() }
                ForEach(all.tasks) { task in
                    HStack(alignment: .top, spacing: 12) {
                        Button { Task { await change("done", task.id) } } label: { Image(systemName: "circle").font(.title3).frame(width: 32, height: 32) }.buttonStyle(.borderless).accessibilityLabel("Mark \(task.title) as done")
                        Button { edited = TaskDraft(task, now: all.now) } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                HStack(spacing: 5) { if task.priority > 0 { Image(systemName: "exclamationmark").foregroundStyle(Theme.warn).accessibilityLabel("High priority") }; Text(task.title) }
                                let about = [task.due.map { "\(task.overdue ? "Overdue, " : "")\(Wall.dayName($0, now: all.now))\(task.atTime ? ", \(Wall.time($0))" : "")" }, task.repeats ? "repeats" : nil,
                                             task.steps.isEmpty ? nil : "\(task.steps.filter(\.done).count) of \(task.steps.count) steps"].compactMap { $0 }.joined(separator: " · ")
                                if !about.isEmpty { Text(about).font(.caption).foregroundStyle(task.overdue ? Theme.warn : .secondary) }
                            }
                            .frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                    }
                    .swipeActions { Button("Delete", role: .destructive) { Task { await change("drop", task.id) } } }
                    .row()
                }
                if !all.finished.isEmpty {
                    DisclosureGroup("Finished lately") {
                        ForEach(all.finished) { task in HStack { Text(task.title).strikethrough().foregroundStyle(.secondary); Spacer(); Button("Reopen") { Task { await change("reopen", task.id) } }.font(.caption).buttonStyle(.borderless) } }
                    }
                    .foregroundStyle(.secondary).row()
                }
            }
        }
    }

    private var reminders: some View {
        Section("Reminders, next 7 days") {
            if let all = agenda.value {
                if all.reminders.isEmpty { Button("Add a reminder", systemImage: "plus") { planned = ItemDraft(kind: "remind", now: all.now) }.row() }
                ForEach(all.reminders) { item in
                    Button { if item.kind == "remind" { planned = ItemDraft(item, now: all.now) } } label: { row(item.name, item.when).frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect) }.buttonStyle(.plain)
                        .swipeActions { Button("Delete", role: .destructive) { Task { await change("delete", item.id) } } }
                        .row()
                }
            }
        }
    }

    private var arrange: some View {
        NavigationStack {
            List {
                Section {
                    ForEach(arranged, id: \.self) { id in
                        Toggle(Self.parts.first { $0.id == id }?.name ?? id, isOn: .init(get: { !hiding.contains(id) }, set: { on in var now = hiding; if on { now.remove(id) } else { now.insert(id) }; hidden = now.sorted().joined(separator: ",") })).row()
                    }
                    .onMove { from, to in var now = arranged; now.move(fromOffsets: from, toOffset: to); order = now.joined(separator: ",") }
                } footer: { Text("Drag to change the order.") }
            }
            .environment(\.editMode, .constant(.active)).jarvisList().navigationTitle("Arrange My Day").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { arranging = false } } }
        }
        .presentationDetents([.medium, .large])
    }

    private func change(_ what: String, _ id: String) async {
        do {
            let after: ManageReply = try await model.post("/phone/manage", ["what": what, "id": id])
            problem = after.problem
            Haptic.done(after.problem == nil)
        } catch { problem = error.localizedDescription; Haptic.done(false) }
        await loadAgenda()
    }

    // MARK: loading: each part by itself, so a slow one doesn't hold up the rest

    private func load(force: Bool) async {
        guard model.ready, model.tab == .day || agenda.value == nil else { return }
        problem = nil
        guard force || Date().timeIntervalSince(loadedAt) > 60 else { await loadAgenda(); return }
        loadedAt = Date()
        await withTaskGroup(of: Void.self) { group in
            group.addTask { await loadAgenda() }
            group.addTask { await alerts.load { try await model.get("/phone/alerts") } }
            for id in ["weather", "prayer", "calendar", "assignments", "email", "news"] where !hiding.contains(id) { group.addTask { await loadPart(id) } }
        }
    }

    private func loadAgenda() async { await agenda.load { try await model.post("/phone/day", ["part": "agenda"]) } }

    private func loadPart(_ id: String) async {
        broken[id] = nil
        do { let part: DayPart = try await model.post("/phone/day", ["part": id], timeout: 40); parts[id] = part } catch is CancellationError { } catch { broken[id] = error.localizedDescription }
    }
}

private extension String {
    /// "due today", but "due Monday".
    func lowercased(with locale: Locale?, keep names: Bool) -> String { ["Today", "Tomorrow", "Yesterday"].contains(self) ? lowercased() : self }
}

struct BriefingSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(Conversation.self) private var talk
    @Environment(\.dismiss) private var dismiss
    var kind: MyDayTab.Briefing
    @State private var part = Loader<DayPart>()

    var body: some View {
        NavigationStack {
            ScrollView {
                if let say = part.value?.say {
                    VStack(alignment: .leading, spacing: 14) { ForEach(Speaker.parts(say), id: \.self) { Text($0).frame(maxWidth: .infinity, alignment: .leading) } }
                        .textSelection(.enabled).environment(\.layoutDirection, say.isArabic ? .rightToLeft : .leftToRight).padding(20)
                } else if let problem = part.problem { ProblemRow(text: problem) { Task { await load() } }.padding(20) }
                else { VStack(spacing: 16) { VoiceRing(mode: .thinking, level: 0).frame(width: 88, height: 88); Text("Putting it together").foregroundStyle(.secondary) }.frame(maxWidth: .infinity).padding(.top, 60) }
            }
            .background(Theme.background)
            .navigationTitle("\(kind.rawValue.capitalized) briefing").navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Close") { dismiss() } }
                ToolbarItem(placement: .primaryAction) {
                    if talk.speaker.speaking { Button("Stop", systemImage: "stop.fill") { talk.stop() } } else { Button("Read out", systemImage: "speaker.wave.2") { if let say = part.value?.say { talk.sayAgain(say) } }.disabled(part.value?.say == nil) }
                }
            }
        }
        .task { await load() }
        .onDisappear { if talk.speaker.speaking { talk.stop() } }
    }

    private func load() async { await part.load { try await model.post("/phone/day", ["part": "briefing", "kind": kind.rawValue, "language": talk.language], timeout: 60) } }
}

struct CommandRow: View {
    var command: String
    @State private var copied = false

    var body: some View {
        HStack {
            Text(command).font(.callout.monospaced()).textSelection(.enabled)
            Spacer()
            Button { UIPasteboard.general.string = command; copied = true; Haptic.light() } label: { Image(systemName: copied ? "checkmark" : "doc.on.doc") }.buttonStyle(.borderless).accessibilityLabel(copied ? "Copied" : "Copy the command")
        }
    }
}
