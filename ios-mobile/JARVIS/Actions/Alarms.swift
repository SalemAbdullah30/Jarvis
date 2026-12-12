import ActivityKit
import AlarmKit
import JarvisMobileCore
import SwiftUI

/// What JARVIS shows on the alarm screen.
struct JarvisAlarmData: AlarmMetadata {
    var label: String
}

/// Real alarms through Apple's AlarmKit (iOS 26): they ring on the lock screen and through silent mode. They're
/// JARVIS's own alarms; iOS doesn't let any app change the ones made in the Clock app.
@MainActor
final class Alarms {
    private let manager = AlarmManager.shared
    private let savedKey = "alarms"

    /// What JARVIS remembers about each alarm he set (AlarmKit keeps the alarm, not its time or name).
    struct Record: Codable {
        var id: UUID
        var date: Date
        var label: String
        var timer: Bool
    }

    // MARK: - Setting

    func set(_ when: When?, label: String?) async -> Outcome {
        guard let when else { return .fail("What time should I set it for?") }
        guard let date = TimeParser.resolve(when, now: Date(), preferMorning: true) else {
            return .fail("That time has already passed today. Say \"tomorrow\" too.")
        }
        let name = label ?? "Alarm"
        if let problem = await schedule(date, label: name, timer: false) { return .fail(problem) }
        return Outcome(say: "Alarm set for \(Spoken.time(date, now: Date())).")
    }

    func timer(_ seconds: Int) async -> Outcome {
        guard seconds > 0 else { return .fail("How long should the timer be?") }
        let date = Date().addingTimeInterval(TimeInterval(seconds))
        if let problem = await schedule(date, label: "Timer", timer: true) { return .fail(problem) }
        return Outcome(say: "Timer set for \(Self.length(seconds)).")
    }

    /// Nil when the alarm is set and AlarmKit lists it; otherwise what went wrong.
    private func schedule(_ date: Date, label: String, timer: Bool) async -> String? {
        guard await allowed() else {
            return "I'm not allowed to set alarms. Turn on Alarms & Timers for JARVIS in Settings > Apps > JARVIS."
        }
        let id = UUID()
        let stop = AlarmButton(text: "Stop", textColor: .white, systemImageName: "stop.circle")
        let alert = AlarmPresentation.Alert(title: LocalizedStringResource(stringLiteral: label), stopButton: stop)
        let attributes = AlarmAttributes<JarvisAlarmData>(presentation: AlarmPresentation(alert: alert),
                                                          metadata: JarvisAlarmData(label: label),
                                                          tintColor: Palette.cyan)
        let configuration = AlarmManager.AlarmConfiguration<JarvisAlarmData>.alarm(schedule: .fixed(date), attributes: attributes)
        do {
            _ = try await manager.schedule(id: id, configuration: configuration)
        } catch {
            return "The alarm didn't set: \(error.localizedDescription)"
        }
        guard current().contains(where: { $0.id == id }) else { return "The alarm didn't show up after setting it." }
        var records = load()
        records.append(Record(id: id, date: date, label: label, timer: timer))
        save(records)
        return nil
    }

    private func allowed() async -> Bool {
        switch manager.authorizationState {
        case .authorized: return true
        case .notDetermined: return ((try? await manager.requestAuthorization()) ?? .denied) == .authorized
        default: return false
        }
    }

    // MARK: - Stopping, deleting, listing

    func stop() -> Outcome {
        let ringing = current().filter { $0.state == .alerting }
        guard !ringing.isEmpty else {
            if let next = upcoming().first {
                return .fail("No alarm is ringing. Your next one is \(describe(next)). Say \"delete the alarm\" to remove it.")
            }
            return .fail("No alarm is ringing.")
        }
        for alarm in ringing { try? manager.stop(id: alarm.id) }
        let still = current().filter { $0.state == .alerting }.count
        return still == 0 ? Outcome(say: "Stopped.") : .fail("It's still ringing. Press Stop on the alarm.")
    }

    func delete(_ when: When?) -> Outcome {
        let alarms = upcoming().filter { !$0.timer }
        guard !alarms.isEmpty else { return .fail("You don't have any alarms from me.") }
        let targets: [Record]
        if let when {
            targets = alarms.filter { TimeParser.matches(when, $0.date, now: Date()) }
            guard !targets.isEmpty else {
                return .fail("I don't have an alarm then. You have \(Spoken.list(alarms.map(describe))).")
            }
        } else if alarms.count == 1 {
            targets = alarms
        } else {
            return .fail("You have \(alarms.count) alarms: \(Spoken.list(alarms.map(describe))). Which one?")
        }
        return cancel(targets, what: targets.count == 1 ? "your \(describe(targets[0])) alarm" : "\(targets.count) alarms")
    }

    func cancelTimers() -> Outcome {
        let timers = upcoming().filter(\.timer)
        guard !timers.isEmpty else { return .fail("There's no timer running.") }
        return cancel(timers, what: timers.count == 1 ? "the timer" : "\(timers.count) timers")
    }

    func deleteAll() -> Outcome {
        let ids = current().map(\.id)
        guard !ids.isEmpty else { return .fail("You don't have any alarms from me.") }
        for id in ids { try? manager.cancel(id: id) }
        let left = current().count
        save([])
        return left == 0 ? Outcome(say: "Deleted all \(ids.count) of my alarms.") : .fail("\(left) alarms wouldn't delete.")
    }

    func list() -> Outcome {
        let all = upcoming()
        guard !all.isEmpty else { return Outcome(say: "You have no alarms or timers from me.") }
        let alarms = all.filter { !$0.timer }.map(describe)
        let timers = all.filter(\.timer).map { "a timer ending at \(Spoken.time($0.date, now: Date()))" }
        let parts = alarms.isEmpty ? [] : ["\(alarms.count == 1 ? "an alarm" : "\(alarms.count) alarms"): \(Spoken.list(alarms))"]
        return Outcome(say: "You have " + Spoken.list(parts + timers) + ".")
    }

    private func cancel(_ targets: [Record], what: String) -> Outcome {
        for record in targets { try? manager.cancel(id: record.id) }
        let left = Set(current().map(\.id))
        let failed = targets.filter { left.contains($0.id) }
        save(load().filter { record in !targets.contains { $0.id == record.id } || left.contains(record.id) })
        return failed.isEmpty ? Outcome(say: "Deleted \(what).") : .fail("\(failed.count) wouldn't delete.")
    }

    // MARK: - What's set

    private func current() -> [Alarm] {
        (try? manager.alarms) ?? []
    }

    /// JARVIS's alarms that AlarmKit still has, soonest first. Ones that rang and were stopped drop off.
    func upcoming() -> [Record] {
        let live = Set(current().map(\.id))
        let records = load().filter { live.contains($0.id) }
        save(records)
        return records.sorted { $0.date < $1.date }
    }

    private func describe(_ record: Record) -> String {
        let time = Spoken.time(record.date, now: Date())
        return record.label == "Alarm" ? time : "\(time) (\(record.label))"
    }

    static func length(_ seconds: Int) -> String {
        let hours = seconds / 3600, minutes = (seconds % 3600) / 60, rest = seconds % 60
        var parts: [String] = []
        if hours > 0 { parts.append("\(hours) hour\(hours == 1 ? "" : "s")") }
        if minutes > 0 { parts.append("\(minutes) minute\(minutes == 1 ? "" : "s")") }
        if rest > 0 && hours == 0 { parts.append("\(rest) second\(rest == 1 ? "" : "s")") }
        return Spoken.list(parts)
    }

    private func load() -> [Record] {
        guard let data = UserDefaults.standard.data(forKey: savedKey) else { return [] }
        return (try? JSONDecoder().decode([Record].self, from: data)) ?? []
    }

    private func save(_ records: [Record]) {
        UserDefaults.standard.set(try? JSONEncoder().encode(records), forKey: savedKey)
    }
}
