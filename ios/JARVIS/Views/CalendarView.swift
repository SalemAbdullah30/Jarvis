import EventKit
import SwiftUI

/// The iPhone's own calendars (iCloud and whatever is set up in iOS). Read on the phone, shown here, and not sent to Server 2.
@MainActor
enum PhoneCalendars {
    static let store = EKEventStore()
    static var allowed: Bool { EKEventStore.authorizationStatus(for: .event) == .fullAccess }
    static func allow() async -> Bool { (try? await store.requestFullAccessToEvents()) ?? false }
    static var sources: [CalendarReply.Source] { allowed ? store.calendars(for: .event).map { .init(id: "phone/\($0.calendarIdentifier)", name: $0.title, account: "iPhone, \($0.source.title)", write: $0.allowsContentModifications) } : [] }

    /// Shown on the server's clock, like everything else.
    static func entries(from: Date, to: Date, zone: TimeZone) -> [CalEntry] {
        guard allowed else { return [] }
        let real = { (wall: Date) in wall.addingTimeInterval(-Double(zone.secondsFromGMT(for: wall))) }
        return store.events(matching: store.predicateForEvents(withStart: real(from), end: real(to), calendars: nil)).map { e in
            let wall = { (d: Date) in Wall.write(d.addingTimeInterval(Double((e.isAllDay ? TimeZone.current : zone).secondsFromGMT(for: d)))) }
            return CalEntry(id: "\(e.eventIdentifier ?? "")\(e.startDate.timeIntervalSince1970)", calendar: "phone/\(e.calendar.calendarIdentifier)", calendarName: e.calendar.title, title: e.title ?? "", start: wall(e.startDate), end: wall(e.endDate), allDay: e.isAllDay, place: e.location ?? "", kind: "event")
        }
    }

    static func add(_ id: String, _ title: String, _ start: Date, _ end: Date, allDay: Bool, place: String, zone: TimeZone) -> String? {
        guard let calendar = store.calendar(withIdentifier: String(id.dropFirst(6))) else { return "That calendar is gone." }
        let e = EKEvent(eventStore: store)
        let offset = { (d: Date) in d.addingTimeInterval(-Double((allDay ? TimeZone.current : zone).secondsFromGMT(for: d))) }
        (e.calendar, e.title, e.startDate, e.endDate, e.isAllDay, e.location) = (calendar, title, offset(start), offset(end), allDay, place.isEmpty ? nil : place)
        do { try store.save(e, span: .thisEvent); return nil } catch { return error.localizedDescription }
    }
}

struct CalendarView: View {
    enum Mode: String, CaseIterable { case list = "Upcoming", day = "Day", week = "Week", month = "Month" }

    @Environment(AppModel.self) private var model
    @AppStorage("calendarMode") private var mode = Mode.list
    @AppStorage("hiddenCalendars") private var hidden = ""
    @State private var days = Loader<CalendarReply>()
    @State private var own: [CalEntry] = []
    @State private var day = Date()
    @State private var began = false
    @State private var choosing = false
    @State private var adding = false
    @State private var phone = PhoneCalendars.allowed

    private var off: Set<String> { Set(hidden.split(separator: "\n").map(String.init)) }
    private var zone: TimeZone { TimeZone(identifier: days.value?.zone ?? model.about?.zone ?? "") ?? .current }
    private var cal: Calendar { Wall.calendar }
    private var entries: [CalEntry] {
        ((days.value?.items ?? []) + own).filter { !off.contains($0.calendar) }.sorted { ($0.start ?? "", $0.allDay ? 0 : 1) < ($1.start ?? "", $1.allDay ? 0 : 1) }
    }

    /// The days that are asked for.
    private var span: (from: Date, days: Int) {
        let start = cal.startOfDay(for: day)
        switch mode {
        case .list: return (cal.startOfDay(for: Wall.date(model.about?.now) ?? day), 30)
        case .day: return (start, 1)
        case .week: return (week(start), 7)
        case .month: let first = cal.date(from: cal.dateComponents([.year, .month], from: start))!; return (week(first), 42)
        }
    }
    private func week(_ d: Date) -> Date { cal.date(byAdding: .day, value: -(cal.component(.weekday, from: d) - 1), to: d)! }

    var body: some View {
        List {
            Picker("Show", selection: $mode) { ForEach(Mode.allCases, id: \.self) { Text($0.rawValue).tag($0) } }.pickerStyle(.segmented).listRowBackground(Color.clear).listRowInsets(.init())
            if mode != .list {
                HStack {
                    Button { move(-1) } label: { Image(systemName: "chevron.left").frame(width: 40, height: 36) }.accessibilityLabel("Earlier")
                    Spacer()
                    Button(heading) { day = Wall.date(model.about?.now) ?? Date() }.foregroundStyle(.primary).font(.headline).accessibilityHint("Goes to today")
                    Spacer()
                    Button { move(1) } label: { Image(systemName: "chevron.right").frame(width: 40, height: 36) }.accessibilityLabel("Later")
                }
                .buttonStyle(.borderless).listRowBackground(Color.clear)
            }
            if let problem = days.problem ?? days.value?.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if mode == .month { month.row() }
            if let now = days.value { rows(now) }
            if let c = days.value?.canvas, c.linked, !c.connected || c.state != "upcoming", mode == .list { Section { Label(c.say, systemImage: c.symbol).font(.subheadline).foregroundStyle(c.connected ? .secondary : Theme.warn).row() } }
            Section { } footer: { if zone.secondsFromGMT() != TimeZone.current.secondsFromGMT() { Text("Times are Server 2's clock (\(zone.identifier.replacingOccurrences(of: "_", with: " "))), not this iPhone's.") } }
        }
        .jarvisList()
        .overlay { if !model.ready { Unavailable().background(Theme.background) } else if days.value == nil, days.problem == nil { ProgressView() } }
        .navigationTitle("Calendar").navigationBarTitleDisplayMode(.inline)
        .toolbar {
            Button("Calendars", systemImage: "line.3.horizontal.decrease.circle") { choosing = true }
            Button("New event", systemImage: "plus") { adding = true }.disabled(days.value == nil)
        }
        .refreshable { await load() }
        .onAppear { if !began { began = true; day = Wall.date(model.about?.now) ?? Date() } }
        .task(id: "\(model.connections)|\(mode.rawValue)|\(Wall.write(span.from))|\(phone)") { await load() }
        .sheet(isPresented: $choosing) { sources }
        .sheet(isPresented: $adding) { EventForm(sources: (days.value?.calendars ?? []).filter(\.write) + PhoneCalendars.sources.filter(\.write), start: cal.date(byAdding: .hour, value: 10, to: cal.startOfDay(for: day))!, zone: zone) { await load() } }
    }

    private var heading: String {
        switch mode {
        case .month: return Wall.month(day)
        case .week: return "\(Wall.short(span.from)) to \(Wall.short(cal.date(byAdding: .day, value: 6, to: span.from)!))"
        default: return Wall.heading(Wall.write(day))
        }
    }

    private func move(_ n: Int) { Haptic.light(); day = cal.date(byAdding: mode == .month ? .month : mode == .week ? .weekOfYear : .day, value: n, to: day)! }
    private func on(_ d: Date) -> [CalEntry] {
        let next = cal.date(byAdding: .day, value: 1, to: d)!
        return entries.filter { e in guard let s = Wall.date(e.start) else { return false }; let end = Wall.date(e.end) ?? s; return s < next && (end > d || s >= d) }
    }

    @ViewBuilder private func rows(_ now: CalendarReply) -> some View {
        let from = mode == .month ? cal.startOfDay(for: day) : span.from
        let all = (0..<(mode == .month ? 1 : span.days)).map { cal.date(byAdding: .day, value: $0, to: from)! }
        let full = all.filter { mode == .day || mode == .month || mode == .week || !on($0).isEmpty }
        if full.isEmpty { Text("Nothing in the next 30 days").foregroundStyle(.secondary).row() }
        ForEach(full, id: \.self) { d in
            Section(Wall.dayName(Wall.write(d), now: now.now) + (mode == .list || mode == .week ? ", \(Wall.short(d))" : "")) {
                if on(d).isEmpty { Text("Nothing").foregroundStyle(.secondary).row() }
                ForEach(on(d)) { e in entry(e).row() }
            }
        }
    }

    private func entry(_ e: CalEntry) -> some View {
        HStack(alignment: .top, spacing: 12) {
            RoundedRectangle(cornerRadius: 2).fill(Self.color(e.calendar)).frame(width: 4).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(e.title)
                Text([e.kind == "assignment" ? e.allDay ? "Due" : "Due \(Wall.time(e.start))" : e.kind == "task" ? e.allDay ? "Task" : "Task, \(Wall.time(e.start))" : e.allDay ? "All day" : "\(Wall.time(e.start)) to \(Wall.time(e.end))", e.calendarName, e.place].filter { !$0.isEmpty }.joined(separator: " · ")).font(.caption).foregroundStyle(.secondary)
            }
        }
        .accessibilityElement(children: .combine)
        .swipeActions { if e.kind == "event", !e.allDay, let at = Wall.date(e.start) { Button("Remind me") { model.tell("remind me about \(e.title) on \(Wall.spoken(at.addingTimeInterval(-900)))") }.tint(Theme.accent) } }
    }

    private var month: some View {
        let shown = cal.component(.month, from: day)
        return LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 2), count: 7), spacing: 4) {
            ForEach(Array(["S", "M", "T", "W", "T", "F", "S"].enumerated()), id: \.offset) { Text($0.element).font(.caption2).foregroundStyle(.secondary) }
            ForEach(0..<42, id: \.self) { i in
                let d = cal.date(byAdding: .day, value: i, to: span.from)!
                let some = on(d)
                Button { day = d; Haptic.light() } label: {
                    VStack(spacing: 3) {
                        Text("\(cal.component(.day, from: d))").font(.callout.weight(cal.isDate(d, inSameDayAs: Wall.date(model.about?.now) ?? .distantPast) ? .bold : .regular)).foregroundStyle(cal.component(.month, from: d) == shown ? .primary : .tertiary)
                        HStack(spacing: 2) { ForEach(Array(some.prefix(3).enumerated()), id: \.offset) { Circle().fill(Self.color($0.element.calendar)).frame(width: 5, height: 5) } }.frame(height: 5)
                    }
                    .frame(maxWidth: .infinity, minHeight: 40).background(cal.isDate(d, inSameDayAs: day) ? Theme.raised : .clear, in: .rect(cornerRadius: 8))
                }
                .buttonStyle(.plain).accessibilityLabel("\(Wall.short(d)), \(some.count) entries")
            }
        }
    }

    private static let palette = [Theme.accent, Theme.good, Theme.warn, Color(red: 0.78, green: 0.66, blue: 1), Color(red: 1, green: 0.62, blue: 0.74), Color(red: 0.6, green: 0.78, blue: 0.62)]
    static func color(_ calendar: String) -> Color { calendar.hasPrefix("canvas") ? Color(red: 1, green: 0.55, blue: 0.3) : calendar == "tasks" ? .secondary : palette[calendar.unicodeScalars.reduce(0) { ($0 &* 31 &+ Int($1.value)) & 0xffff } % palette.count] }

    private var sources: some View {
        NavigationStack {
            List {
                Section("Shown") {
                    ForEach((days.value?.calendars ?? []) + PhoneCalendars.sources) { s in
                        Toggle(isOn: .init(get: { !off.contains(s.id) }, set: { on in var now = off; if on { now.remove(s.id) } else { now.insert(s.id) }; hidden = now.sorted().joined(separator: "\n") })) {
                            HStack { Circle().fill(Self.color(s.id)).frame(width: 10, height: 10); VStack(alignment: .leading, spacing: 2) { Text(s.name); Text(s.account).font(.caption).foregroundStyle(.secondary) } }
                        }
                        .row()
                    }
                }
                Section {
                    if !phone { Button("Show this iPhone's calendars", systemImage: "iphone") { Task { phone = await PhoneCalendars.allow() } }.row() }
                    NavigationLink { AccountsView() } label: { Label("Add an account", systemImage: "person.badge.plus") }.row()
                } footer: { Text(phone ? "The iPhone's calendars stay on the iPhone. Jarvis doesn't know them when you ask him by voice; connect the account itself for that." : "Apple Calendar and iCloud can be read here with your permission. If you refused before, allow it in iOS Settings, Privacy, Calendars.") }
            }
            .jarvisList().navigationTitle("Calendars").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { choosing = false } } }
        }
    }

    private func load() async {
        guard model.ready else { return }
        let (from, count) = span
        await days.load { try await model.post("/phone/calendar", ["from": String(Wall.write(from).prefix(10)), "days": count], timeout: 45) }
        own = PhoneCalendars.entries(from: from, to: cal.date(byAdding: .day, value: count, to: from)!, zone: zone)
    }
}

/// A new event. The calendar isn't chosen for him.
private struct EventForm: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var sources: [CalendarReply.Source]
    @State var start: Date
    var zone: TimeZone
    var saved: () async -> Void
    @State private var title = ""
    @State private var place = ""
    @State private var hours = 1.0
    @State private var allDay = false
    @State private var into = ""
    @State private var problem: String?
    @State private var busy = false

    var body: some View {
        NavigationStack {
            Form {
                if let problem { ProblemRow(text: problem).row() }
                Section { TextField("Name", text: $title).row(); TextField("Place", text: $place).row() }
                Section {
                    Toggle("All day", isOn: $allDay).row()
                    DatePicker("Begins", selection: $start, displayedComponents: allDay ? .date : [.date, .hourAndMinute]).row()
                    if !allDay { Picker("Lasts", selection: $hours) { ForEach([0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4], id: \.self) { h in Text(h < 1 ? "\(Int(h * 60)) minutes" : h == 1 ? "1 hour" : "\(h.formatted()) hours").tag(h) } }.row() }
                }
                Section {
                    if sources.isEmpty { Text("No calendar here can be written to.").foregroundStyle(.secondary).row() }
                    ForEach(sources) { s in Button { into = s.id } label: { HStack { VStack(alignment: .leading) { Text(s.name).foregroundStyle(.primary); Text(s.account).font(.caption).foregroundStyle(.secondary) }; Spacer(); if into == s.id { Image(systemName: "checkmark").foregroundStyle(Theme.accent) } }.contentShape(.rect) }.row() }
                } header: { Text("Which calendar?") } footer: { if sources.isEmpty { Text("Allow the iPhone's calendars from the calendar list, or allow events for an account under Settings, Accounts.") } }
            }
            .scrollContentBackground(.hidden).background(Theme.background)
            .environment(\.timeZone, Wall.zone).environment(\.calendar, Wall.calendar)
            .navigationTitle("New event").navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) { Button("Add") { Task { await save() } }.disabled(title.trimmed.isEmpty || into.isEmpty || busy) }
            }
        }
    }

    private func save() async {
        busy = true
        defer { busy = false }
        let end = allDay ? start : start.addingTimeInterval(hours * 3600)
        if into.hasPrefix("phone/") { problem = PhoneCalendars.add(into, title.trimmed, start, end, allDay: allDay, place: place.trimmed, zone: zone) }
        else {
            do {
                let r: Said = try await model.post("/phone/event", ["calendar": into, "title": title.trimmed, "place": place.trimmed, "start": Wall.write(start), "end": Wall.write(end), "all_day": allDay], timeout: 30)
                problem = r.ok == true ? nil : r.say
            } catch { problem = error.localizedDescription }
        }
        Haptic.done(problem == nil)
        if problem == nil { await saved(); dismiss() }
    }
}
