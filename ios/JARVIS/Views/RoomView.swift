import SwiftUI

/// Changes one thing about the room on Server 2; the answer says how it really is afterwards.
@MainActor
private func change(_ model: AppModel, _ what: String, _ value: String) async -> String? {
    do {
        let room: Room = try await model.post("/phone/audio", ["what": what, "value": value], timeout: 30)
        model.room = room
        Haptic.done(room.problemChange == nil)
        return room.problemChange
    } catch {
        Haptic.done(false)
        return error.localizedDescription
    }
}

/// Which of the server's own speakers he uses: the TV, the monitor, a headset.
struct RoomSpeakers: View {
    @Environment(AppModel.self) private var model
    @Binding var problem: String?
    @State private var busy = false
    @State private var volume = 0.0

    var body: some View {
        if let room = model.room {
            ForEach(room.outputs, id: \.self) { one in
                Button { Task { await set("output", one.name) } } label: {
                    HStack { Text(one.name.prefix(1).uppercased() + one.name.dropFirst()).foregroundStyle(.primary); Spacer(); if one.current { Image(systemName: "checkmark").foregroundStyle(Theme.accent) } }.contentShape(.rect)
                }
                .disabled(busy).accessibilityAddTraits(one.current ? .isSelected : []).row()
            }
            if let now = room.volume {
                HStack(spacing: 12) {
                    Image(systemName: "speaker.wave.1").foregroundStyle(.secondary).accessibilityHidden(true)
                    Slider(value: $volume, in: 0...100, step: 5) { Text("Volume") } onEditingChanged: { if !$0 { Task { await set("volume", "\(Int(volume))") } } }
                    Text("\(Int(volume)) %").monospacedDigit().foregroundStyle(.secondary)
                }
                .disabled(busy).onAppear { volume = now }.onChange(of: now) { volume = now }.row()
            }
        }
    }

    private func set(_ what: String, _ value: String) async { busy = true; problem = await change(model, what, value); busy = false }
}

/// The microphone in the room: how it wakes him, and whether it really hears.
struct RoomView: View {
    @Environment(AppModel.self) private var model
    @State private var problem: String?
    @State private var busy = false

    var body: some View {
        List {
            if let problem { ProblemRow(text: problem).row() }
            if let room = model.room {
                Section {
                    LabeledContent("Microphone") { HStack(spacing: 6) { StatusDot(color: room.hearing ? Theme.good : Theme.warn); Text(room.mode == "off" ? "Off" : room.hearing ? "Listening" : "Not hearing") } }.row()
                    if room.hearing { LevelRow().row() }
                    if room.mode == "wake" { LabeledContent("Wake word", value: room.wakeReady ? room.lastWake.map { "Heard \(Wall.moment($0, now: model.about?.now))" } ?? "Ready" : "Not ready").row() }
                    LabeledContent("Echo cancellation", value: room.echoCancelled ? "On" : "Off").row()
                    if let why = room.problem ?? (room.mode == "wake" ? room.wakeProblem : nil) { Text(why).font(.subheadline).foregroundStyle(Theme.warn).row() }
                    pick("He answers", "mode", room.mode, [("wake", "After \"Hey Jarvis\""), ("name", "When his name is said"), ("addressed", "When he's spoken to"), ("off", "Never, microphone off")])
                    if !room.microphones.isEmpty { pick("Device", "microphone", room.microphoneId ?? "", room.microphones.map { ($0.id, $0.name) }) }
                    pick("Wake word", "sensitivity", room.sensitivity, [("low", "Less sensitive"), ("normal", "Normal"), ("high", "More sensitive")])
                    pick("Conversation stays open", "conversation", "\(Int(room.conversationSeconds))", Array(Set([20, 45, 60, 120, 180, Int(room.conversationSeconds)])).sorted().map { ("\($0)", "\($0) seconds") })
                    Toggle("Talking over him stops him", isOn: .init(get: { room.interrupt }, set: { on in Task { await set("interrupt", on ? "on" : "off") } })).row()
                } header: { Text("Listening in the room") } footer: { Text("\(room.echoCancelled ? "His own voice is taken out of what he hears. " : "")\(room.voiceOnly ? "Only your voice may give orders." : "Anyone in the room can talk to him; teach him your voice below to allow only yours.")") }
                Section { EnrolRow(samples: room.voiceSamples ?? 0, problem: $problem) } header: { Text("Your voice") } footer: { Text("Read a sentence or two out loud near the room's microphone while it counts. Three recordings are enough. The microphone's own noise reduction, if it has any, is set on the microphone.") }
                if room.desktop { Section("Sound") { RoomSpeakers(problem: $problem) } }
                else { Section { } footer: { Text("Nobody is signed in to Ubuntu on Server 2, so its microphones and speakers can't be chosen now.") } }
            }
        }
        .jarvisList().disabled(busy)
        .navigationTitle("Room").navigationBarTitleDisplayMode(.inline)
        .toolbar { if busy { ProgressView() } }
        .refreshable { await load() }
        .task(id: model.connections) { await load() }
    }

    private func pick(_ name: String, _ what: String, _ now: String, _ all: [(String, String)]) -> some View {
        Picker(name, selection: .init(get: { now }, set: { new in Task { await set(what, new) } })) { ForEach(all, id: \.0) { Text($0.1).tag($0.0) }; if !all.contains(where: { $0.0 == now }) { Text("Not chosen").tag(now) } }.row()
    }
    private func set(_ what: String, _ value: String) async { busy = true; problem = await change(model, what, value); busy = false }
    private func load() async { if let room: Room = try? await model.get("/phone/audio") { model.room = room } }
}

/// What the microphone hears now, asked for only while this is on the screen.
private struct LevelRow: View {
    @Environment(AppModel.self) private var model
    @State private var level = 0.0

    var body: some View {
        LabeledContent("Input level") {
            GeometryReader { g in Capsule().fill(Theme.raised).overlay(alignment: .leading) { Capsule().fill(Theme.accent).frame(width: max(3, g.size.width * min(1, sqrt(level) * 1.6))) } }.frame(width: 140, height: 6).animation(.linear(duration: 0.4), value: level)
        }
        .accessibilityValue("\(Int(min(1, sqrt(level) * 1.6) * 100)) percent")
        .task { while !Task.isCancelled { if let room: Room = try? await model.get("/phone/audio", timeout: 6) { level = room.level ?? 0 }; try? await Task.sleep(for: .milliseconds(500)) } }
    }
}

private struct EnrolRow: View {
    @Environment(AppModel.self) private var model
    var samples: Int
    @Binding var problem: String?
    @State private var left = 0

    var body: some View {
        LabeledContent(samples == 0 ? "Not taught yet" : "\(samples) \(samples == 1 ? "recording" : "recordings")") {
            if left > 0 { Text("Speak now, \(left)").monospacedDigit().foregroundStyle(Theme.accent) } else { Button("Record") { Task { await record() } }.buttonStyle(.bordered) }
        }
        .row()
    }

    private func record() async {
        left = 6
        Haptic.tap()
        let counting = Task { while left > 1, !Task.isCancelled { try? await Task.sleep(for: .seconds(1)); left -= 1 } }
        problem = await change(model, "enroll", "")
        counting.cancel()
        left = 0
    }
}

/// He keeps looking by himself for a while, so "what did I just do?" can be answered. Off until it's switched on, and it ends by itself.
struct LiveVision: View {
    @Environment(AppModel.self) private var model
    var cameras: [Camera]
    @State private var roles: [String] = []
    @State private var until: String?
    @State private var said: String?
    @State private var busy = false

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Keep looking").font(.headline)
                    Text(roles.isEmpty ? "Jarvis watches until you stop him or the time is up." : "Watching now\(until.map { ", until \(Wall.time($0))" } ?? "")").font(.footnote).foregroundStyle(roles.isEmpty ? .secondary : Theme.accent)
                }
                Spacer()
                if busy { ProgressView() }
                else if roles.isEmpty {
                    Menu("Start") {
                        ForEach(cameras) { c in Button(c.title) { Task { await set([c.role]) } } }
                        if cameras.count > 1 { Button("Both") { Task { await set(cameras.map(\.role)) } } }
                    }
                    .buttonStyle(.bordered)
                } else { Button("Stop") { Task { await set([]) } }.buttonStyle(.borderedProminent).tint(Theme.bad).foregroundStyle(.black) }
            }
            if let said { Text(said).font(.subheadline).foregroundStyle(Theme.warn) }
        }
        .padding(14).background(Theme.surface, in: .rect(cornerRadius: 14))
        .onChange(of: model.phone?.live, initial: true) { if !busy { roles = model.phone?.live ?? []; if roles.isEmpty { until = nil } } }
    }

    private func set(_ on: [String]) async {
        busy = true
        defer { busy = false }
        do {
            let reply: LiveReply = try await model.post("/phone/live", ["on": !on.isEmpty, "cameras": on], timeout: 30)
            (roles, until, said) = (reply.live, reply.until, reply.problem == nil ? nil : reply.say ?? reply.problem)
            Haptic.done(reply.problem == nil)
        } catch { said = error.localizedDescription; Haptic.done(false) }
    }
}
