import Charts
import SwiftUI

/// What the watch on Server 2 has measured, every five minutes for a week. A gap is a time without a measurement.
struct ChartsView: View {
    @Environment(AppModel.self) private var model
    var machine: Machine
    @State private var hours = 24
    @State private var chart = Loader<ChartReply>()

    private struct Line: Identifiable { let id: String; let unit: String; let value: (ChartReply.Point) -> Double? }
    private let lines: [Line] = [.init(id: "Processor", unit: "%") { $0.cpu }, .init(id: "Processor temperature", unit: "°C") { $0.temp }, .init(id: "RAM", unit: "%") { $0.memory }, .init(id: "Swap", unit: "%") { $0.swap },
                                 .init(id: "Graphics card", unit: "%") { $0.gpu }, .init(id: "Graphics card temperature", unit: "°C") { $0.gpuTemp }, .init(id: "VRAM", unit: "%") { $0.vram }, .init(id: "Fullest disk", unit: "%") { $0.disk }]

    var body: some View {
        List {
            Picker("Time", selection: $hours) { Text("6 h").tag(6); Text("Day").tag(24); Text("3 days").tag(72); Text("Week").tag(168) }.pickerStyle(.segmented).listRowBackground(Color.clear).listRowInsets(.init())
            if let problem = chart.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let points = chart.value?.points {
                if points.count < 2 { ContentUnavailableView("Not enough measured yet", systemImage: "chart.xyaxis.line", description: Text("A point is kept every five minutes.")).listRowBackground(Color.clear) }
                else {
                    ForEach(lines) { line in
                        let some = points.compactMap { p in line.value(p).flatMap { v in Wall.date(p.at).map { ($0, v) } } }
                        if some.count > 1 {
                            Section {
                                VStack(alignment: .leading, spacing: 8) {
                                    HStack { Text(line.id); Spacer(); Text("\(Int(some.map(\.1).min()!)) to \(Int(some.map(\.1).max()!)) \(line.unit)").font(.caption).monospacedDigit().foregroundStyle(.secondary) }
                                    Chart(some, id: \.0) { LineMark(x: .value("Time", $0.0), y: .value(line.id, $0.1)).interpolationMethod(.monotone).foregroundStyle(Theme.accent) }
                                        .chartYScale(domain: line.unit == "%" ? 0...100 : 20...100)
                                        .chartXAxis { AxisMarks(values: .automatic(desiredCount: 4)) { AxisGridLine().foregroundStyle(Theme.line); AxisValueLabel(format: hours > 24 ? .dateTime.weekday().hour() : .dateTime.hour()) } }
                                        .chartYAxis { AxisMarks(values: .automatic(desiredCount: 3)) { AxisGridLine().foregroundStyle(Theme.line); AxisValueLabel() } }
                                        .frame(height: 120)
                                        .accessibilityLabel("\(line.id), from \(Int(some.first!.1)) to \(Int(some.last!.1)) \(line.unit)")
                                }
                                .row()
                            }
                        }
                    }
                }
            }
        }
        .jarvisList().environment(\.timeZone, Wall.zone)
        .overlay { if chart.value == nil, chart.problem == nil { ProgressView() } }
        .navigationTitle("\(machine.name), over time").navigationBarTitleDisplayMode(.inline)
        .task(id: hours) { await load() }
    }

    private func load() async { await chart.load { try await model.post("/phone/chart", ["id": machine.id, "hours": hours]) } }
}

struct LimitsView: View {
    @Environment(AppModel.self) private var model
    var machine: Machine
    @State private var limits = Loader<LimitsReply>()
    @State private var problem: String?

    var body: some View {
        List {
            if let problem = problem ?? limits.problem { ProblemRow(text: problem).row() }
            ForEach(limits.value?.limits ?? []) { l in
                Section {
                    LimitRow(limit: l) { warn, minutes in await set(["kind": l.kind, "warn": warn, "minutes": minutes]) }.id("\(l.warn)|\(l.minutes)").row()
                    if l.own { Button("Back to the standard") { Task { await set(["kind": l.kind, "standard": true]) } }.font(.subheadline).row() }
                }
            }
            Section { } footer: { Text("Only when Jarvis tells you is changed here, nothing on the machine itself.") }
        }
        .jarvisList()
        .overlay { if limits.value == nil, limits.problem == nil { ProgressView() } }
        .navigationTitle("Warn me").navigationBarTitleDisplayMode(.inline)
        .task { await limits.load { try await model.post("/phone/limits", ["id": machine.id]) } }
    }

    private func set(_ body: [String: Any]) async {
        do { let now: LimitsReply = try await model.post("/phone/limits", body.merging(["id": machine.id]) { a, _ in a }); limits.value = now; problem = now.ok == false ? now.say : nil; Haptic.done(now.ok != false) } catch { problem = error.localizedDescription }
    }
}

private struct LimitRow: View {
    var limit: LimitsReply.Limit
    var save: (Double, Int) async -> Void
    @State private var warn: Double
    @State private var minutes: Int

    init(limit: LimitsReply.Limit, save: @escaping (Double, Int) async -> Void) {
        (self.limit, self.save) = (limit, save)
        _warn = State(initialValue: min(limit.high, max(limit.low, limit.warn)))
        _minutes = State(initialValue: max(1, Int(limit.minutes)))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            LabeledContent(limit.name, value: "above \(Int(warn)) \(limit.unit)").monospacedDigit()
            Slider(value: $warn, in: limit.low...limit.high, step: 1) { Text(limit.name) }
            Stepper("for \(minutes) \(minutes == 1 ? "minute" : "minutes")", value: $minutes, in: 1...240).font(.subheadline)
            if warn != limit.warn || minutes != Int(limit.minutes) { Button("Save") { Task { await save(warn, minutes) } }.buttonStyle(.bordered) }
        }
    }
}
