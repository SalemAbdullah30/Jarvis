import SwiftUI

struct TaskDraft: Identifiable {
    struct Step: Identifiable { let id = UUID(); var title: String; var done: Bool }
    let id: String
    let isNew: Bool
    var title = ""
    var priority = 0
    var hasDue = false
    var due: Date
    var atTime = false
    var steps: [Step] = []

    init(now: String?) { (id, isNew, due) = ("", true, Wall.calendar.date(byAdding: .day, value: 1, to: Wall.date(now) ?? Date())!) }
    init(_ task: DayTask, now: String?) {
        self.init(id: task.id, now: now)
        (title, priority, atTime, hasDue) = (task.title, task.priority, task.atTime, task.due != nil)
        due = Wall.date(task.due) ?? due
        steps = task.steps.map { Step(title: $0.title, done: $0.done) }
    }
    private init(id: String, now: String?) { (self.id, isNew, due) = (id, false, Wall.date(now) ?? Date()) }
}

struct TaskForm: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State var draft: TaskDraft
    var saved: () async -> Void
    @State private var step = ""
    @State private var problem: String?
    @State private var busy = false

    var body: some View {
        NavigationStack {
            Form {
                if let problem { ProblemRow(text: problem).row() }
                Section { TextField("Task", text: $draft.title, axis: .vertical).row(); Picker("Priority", selection: $draft.priority) { Text("Low").tag(-1); Text("Normal").tag(0); Text("High").tag(1) }.row() }
                Section {
                    Toggle("Due date", isOn: $draft.hasDue.animation()).row()
                    if draft.hasDue { DatePicker("Due", selection: $draft.due, displayedComponents: draft.atTime ? [.date, .hourAndMinute] : .date).row(); Toggle("At a certain time", isOn: $draft.atTime.animation()).row() }
                }
                Section("Steps") {
                    ForEach($draft.steps) { $one in
                        HStack { Button { one.done.toggle() } label: { Image(systemName: one.done ? "checkmark.circle.fill" : "circle") }.buttonStyle(.borderless).accessibilityLabel(one.done ? "Done" : "Not done"); TextField("Step", text: $one.title) }.row()
                    }
                    .onDelete { draft.steps.remove(atOffsets: $0) }
                    TextField("Add a step", text: $step).onSubmit { if !step.trimmed.isEmpty { draft.steps.append(.init(title: step.trimmed, done: false)); step = "" } }.row()
                }
            }
            .scrollContentBackground(.hidden).background(Theme.background)
            .environment(\.timeZone, Wall.zone).environment(\.calendar, Wall.calendar)
            .navigationTitle(draft.isNew ? "New task" : "Task").navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) { Button("Save") { Task { await save() } }.disabled(draft.title.trimmed.isEmpty || busy) }
            }
        }
    }

    private func save() async {
        busy = true
        defer { busy = false }
        if !step.trimmed.isEmpty { draft.steps.append(.init(title: step.trimmed, done: false)); step = "" }
        var item: [String: Any] = ["title": draft.title.trimmed, "priority": draft.priority, "steps": draft.steps.map { ["title": $0.title, "done": $0.done] as [String: Any] }]
        if draft.hasDue { item["due"] = Wall.write(draft.due); item["at_time"] = draft.atTime }
        do {
            let after: ManageReply = try await model.post("/phone/manage", ["what": "save_task", "id": draft.id, "item": item])
            if let no = after.problem { problem = no; Haptic.done(false); return }
            Haptic.done(true)
            await saved()
            dismiss()
        } catch { problem = error.localizedDescription }
    }
}

/// A reminder, a scheduled request, or an alert on a measurement.
struct ItemDraft: Identifiable {
    enum Again: String, CaseIterable { case never = "Never", days = "On weekdays you pick", month = "Every month", minutes = "Every few hours or minutes" }
    let id: String
    let isNew: Bool
    let kind: String
    var text = ""
    var at: Date
    var again = Again.never
    var days: Set<Int> = Set(0...6)
    var minutes = 120
    var onlyProblems = false
    var device = ""
    var metric = "memory"
    var below = false
    var value = 85.0
    var lasting = 5

    init(kind: String, now: String?, text: String = "", again: Again = .never) {
        (id, isNew, self.kind, self.text, self.again) = ("", true, kind, text, again)
        let next = (Wall.date(now) ?? Date()).addingTimeInterval(3600)
        at = Wall.calendar.date(bySetting: .minute, value: 0, of: next) ?? next
    }

    init(_ item: AgendaItem, now: String?) {
        (id, isNew, kind, text, onlyProblems) = (item.id, false, item.kind, item.text, item.onlyProblems)
        at = Wall.date(item.due) ?? Wall.date(now) ?? Date()
        if item.minutes > 0 { (again, minutes) = (.minutes, item.minutes) } else if !item.days.isEmpty { (again, days) = (.days, Set(item.days)) } else if item.monthDay > 0 { again = .month }
        if let rule = item.rule { (device, metric, below, value, lasting) = (rule.device, rule.metric, rule.below, rule.value, rule.minutes) }
    }

    var body: [String: Any] {
        if kind == "watch" { return ["kind": kind, "device": device, "metric": metric, "below": below, "value": value, "minutes": lasting] }
        var all: [String: Any] = ["kind": kind, "text": text.trimmed, "at": Wall.write(at), "only_problems": onlyProblems]
        switch again {
        case .never: break
        case .days: all["days"] = days.sorted()
        case .month: all["month_day"] = Wall.calendar.component(.day, from: at)
        case .minutes: all["minutes"] = minutes
        }
        return all
    }
}

struct ItemForm: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State var draft: ItemDraft
    var manage: ManageReply?
    var saved: () async -> Void
    @State private var problem: String?
    @State private var busy = false

    private static let ideas = ["Morning briefing", "Evening briefing", "Weekly briefing", "Check your server health", "What are my tasks", "News"]
    private static let short = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"]

    var body: some View {
        NavigationStack {
            Form {
                if let problem { ProblemRow(text: problem).row() }
                if draft.kind == "watch" { alert } else { what; when }
            }
            .scrollContentBackground(.hidden).background(Theme.background)
            .environment(\.timeZone, Wall.zone).environment(\.calendar, Wall.calendar)
            .navigationTitle(title).navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) { Button("Save") { Task { await save() } }.disabled(busy || (draft.kind == "watch" ? draft.device.isEmpty : draft.text.trimmed.isEmpty || draft.again == .days && draft.days.isEmpty)) }
            }
            .onAppear { if draft.kind == "watch", draft.device.isEmpty { draft.device = manage?.machines.first?.id ?? "" } }
        }
    }

    private var title: String { "\(draft.isNew ? "New " : "")\(draft.kind == "watch" ? "alert" : draft.kind == "do" ? "scheduled task" : "reminder")".prefix(1).uppercased() + "\(draft.isNew ? "New " : "")\(draft.kind == "watch" ? "alert" : draft.kind == "do" ? "scheduled task" : "reminder")".dropFirst() }

    @ViewBuilder private var what: some View {
        Section {
            TextField(draft.kind == "do" ? "What Jarvis should do" : "Remind me to", text: $draft.text, axis: .vertical).row()
            if draft.kind == "do" {
                Menu("Suggestions") { ForEach(Self.ideas, id: \.self) { idea in Button(idea) { draft.text = idea.lowercased() } } }.row()
                Toggle("Only tell me when something is wrong", isOn: $draft.onlyProblems).row()
            }
        } footer: { if draft.kind == "do" { Text("In the words you'd say to him. Only what he does by fixed rules can run by itself.") } }
    }

    @ViewBuilder private var when: some View {
        Section {
            DatePicker(draft.again == .never || draft.again == .month ? "When" : "Time", selection: $draft.at, displayedComponents: draft.again == .days ? .hourAndMinute : [.date, .hourAndMinute]).row()
            Picker("Repeat", selection: $draft.again.animation()) { ForEach(ItemDraft.Again.allCases, id: \.self) { Text($0.rawValue).tag($0) } }.row()
            if draft.again == .days {
                HStack(spacing: 4) {
                    ForEach(0..<7, id: \.self) { d in
                        let on = draft.days.contains(d)
                        Button { if on { draft.days.remove(d) } else { draft.days.insert(d) } } label: { Text(Self.short[d]).font(.caption.weight(.semibold)).minimumScaleFactor(0.6).lineLimit(1).frame(maxWidth: .infinity, minHeight: 40).background(on ? Theme.accent : Theme.raised, in: .rect(cornerRadius: 8)).foregroundStyle(on ? .black : .primary) }
                            .buttonStyle(.plain).accessibilityAddTraits(on ? .isSelected : [])
                    }
                }
                .row()
            }
            if draft.again == .minutes { Picker("Every", selection: $draft.minutes) { ForEach(Array(Set([15, 30, 60, 120, 180, 240, 360, 720, draft.minutes])).sorted(), id: \.self) { Text($0 < 60 ? "\($0) minutes" : $0 == 60 ? "hour" : $0 % 60 == 0 ? "\($0 / 60) hours" : "\($0) minutes").tag($0) } }.row() }
        } footer: { Text("Server 2's clock\(model.about.map { " (\($0.zone.split(separator: "/").last.map(String.init)?.replacingOccurrences(of: "_", with: " ") ?? $0.zone))" } ?? "").") }
    }

    @ViewBuilder private var alert: some View {
        let unit = manage?.metrics.first { $0.id == draft.metric }?.unit == "degrees" ? "°C" : "%"
        Section {
            Picker("Machine", selection: $draft.device) { ForEach(manage?.machines ?? []) { Text($0.name).tag($0.id) } }.row()
            Picker("Measurement", selection: $draft.metric) { ForEach(manage?.metrics ?? []) { Text(Self.metric($0)).tag($0.id) } }.row()
            Picker("When it's", selection: $draft.below) { Text("Above").tag(false); Text("Below").tag(true) }.pickerStyle(.segmented).row()
            Stepper("\(Int(draft.value)) \(unit)", value: $draft.value, in: 5...(unit == "%" ? 100 : 115), step: 5).monospacedDigit().row()
            Stepper("For \(draft.lasting) \(draft.lasting == 1 ? "minute" : "minutes")", value: $draft.lasting, in: 1...120, step: draft.lasting >= 10 ? 5 : 1).row()
        } footer: { Text("You're told once when it lasts, and once when it's over. Not again within the hour.") }
    }

    static func metric(_ m: ManageReply.Metric) -> String {
        switch m.id { case "cpu": return "Processor"; case "temperature": return "Processor temperature"; case "gpu": return "Graphics card"; case "gpu_temperature": return "Graphics card temperature"; case "vram": return "VRAM"; case "disk": return "System disk"; default: return m.name }
    }

    private func save() async {
        busy = true
        defer { busy = false }
        do {
            let after: ManageReply = try await model.post("/phone/manage", ["what": "save_item", "id": draft.id, "item": draft.body])
            if let no = after.problem { problem = no; Haptic.done(false); return }
            Haptic.done(true)
            await saved()
            dismiss()
        } catch { problem = error.localizedDescription }
    }
}
