import SwiftUI

/// The TV, and which computer is on it. Everything shown is what the TV reported; which HDMI input is showing it can't report, so that's asked here.
struct TvView: View {
    @Environment(AppModel.self) private var model
    @State private var tv: Tv?
    @State private var problem: String?
    @State private var said: String?
    @State private var asking = false
    @State private var busy = false
    @State private var volume = 0.0

    var body: some View {
        List {
            if let problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let tv {
                state(tv)
                if tv.connected { screen(tv); if tv.on == true { sound(tv); remote; apps(tv) } }
            }
        }
        .jarvisList()
        .overlay { if tv == nil, problem == nil { ProgressView() } }
        .navigationTitle("TV").navigationBarTitleDisplayMode(.inline)
        .toolbar { if busy { ProgressView() } }
        .refreshable { await load() }
        .task(id: model.connections) { while !Task.isCancelled { if !busy { await load() }; try? await Task.sleep(for: .seconds(4)) } }
    }

    @ViewBuilder private func state(_ tv: Tv) -> some View {
        Section {
            HStack(spacing: 8) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(tv.name).font(.headline)
                    HStack(spacing: 6) {
                        StatusDot(color: !tv.connected ? Theme.bad : tv.on == true ? Theme.good : .secondary)
                        Text(!tv.paired ? "Not paired" : !tv.connected ? "Can't be reached" : tv.on == true ? tv.front.map { "On, showing \($0)" } ?? "On" : "Off").font(.subheadline).foregroundStyle(.secondary)
                    }
                }
                Spacer()
                if tv.connected { Button(tv.on == true ? "Turn off" : "Turn on") { send("power", tv.on == true ? "off" : "on") }.buttonStyle(.bordered).disabled(busy) }
            }
            .row()
            if !tv.paired { Text("On Server 2, run: jarvis tv pair").font(.subheadline).foregroundStyle(Theme.warn).row() }
            else if let why = tv.problem { Text(why.prefix(1).uppercased() + why.dropFirst() + ".").font(.subheadline).foregroundStyle(Theme.warn).row() }
            if let said { Text(said).font(.subheadline).row() }
            if asking {
                HStack {
                    Button("Yes, I see it") { send("seen", "yes") }.buttonStyle(.borderedProminent)
                    Button("No") { send("seen", "no") }.buttonStyle(.bordered)
                }
                .disabled(busy).row()
            }
        }
    }

    private func screen(_ tv: Tv) -> some View {
        Section {
            ForEach(tv.inputs, id: \.port) { input in
                Button { send("input", input.computer) } label: {
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(input.name).foregroundStyle(.primary)
                            Text("HDMI \(input.port)\(input.seen ? "" : ", not seen working yet")").font(.caption).foregroundStyle(.secondary)
                        }
                        Spacer()
                        if input.computer == tv.active { Image(systemName: tv.confirmed ? "checkmark.circle.fill" : "circle.dotted").foregroundStyle(Theme.accent) }
                    }
                    .contentShape(.rect)
                }
                .disabled(busy).accessibilityAddTraits(input.computer == tv.active ? .isSelected : []).row()
            }
        } header: { Text("Computer on the TV") } footer: {
            Text((tv.controlsActive ? "What you ask for is done on \(tv.activeName)." : "Jarvis can't open or click anything on \(tv.activeName) yet.")
                + (tv.heard == false ? " He can't be heard in the room while the TV shows this; his answers here still speak on your iPhone." : ""))
        }
    }

    private func sound(_ tv: Tv) -> some View {
        Section("Sound") {
            HStack(spacing: 12) {
                Button { send("mute", tv.muted ? "off" : "on") } label: { Image(systemName: tv.muted ? "speaker.slash.fill" : "speaker.wave.2") }
                    .buttonStyle(.borderless).accessibilityLabel(tv.muted ? "Unmute" : "Mute")
                Slider(value: $volume, in: 0...Double(max(1, tv.volumeMax)), step: 1) { Text("Volume") } onEditingChanged: { if !$0 { send("volume", "\(Int(volume * 100 / Double(max(1, tv.volumeMax))))") } }
                Text("\(Int(volume))").monospacedDigit().foregroundStyle(.secondary)
            }
            .disabled(busy).row()
        }
    }

    private var remote: some View {
        Section("Remote") {
            VStack(spacing: 10) {
                key("up", "chevron.up", "Up")
                HStack(spacing: 10) { key("left", "chevron.left", "Left"); key("ok", "circle", "OK"); key("right", "chevron.right", "Right") }
                key("down", "chevron.down", "Down")
                HStack(spacing: 10) { key("back", "arrow.uturn.backward", "Back"); key("home", "house", "Home"); key("settings", "gearshape", "TV settings") }
            }
            .frame(maxWidth: .infinity).padding(.vertical, 6).row()
        }
    }

    private func key(_ value: String, _ symbol: String, _ label: String) -> some View {
        Button { Haptic.light(); send("key", value) } label: { Image(systemName: symbol).frame(width: 60, height: 36) }.buttonStyle(.bordered).disabled(busy).accessibilityLabel(label)
    }

    private func apps(_ tv: Tv) -> some View {
        Section("Apps") { ForEach(tv.apps, id: \.self) { app in Button(app) { send("app", app) }.disabled(busy).row() } }
    }

    private func send(_ what: String, _ value: String) {
        Task {
            busy = true
            defer { busy = false }
            do {
                let now: Tv = try await model.post("/phone/tv", ["what": what, "value": value], timeout: 40)
                take(now)
                // An arrow shows its effect on the TV; the rest is worth a sentence.
                said = what == "key" && now.ok == true ? nil : now.say
                asking = what == "input" && now.ok == true
                if what != "key" { Haptic.done(now.ok == true) }
            } catch { problem = error.localizedDescription; Haptic.done(false) }
        }
    }

    private func load() async {
        do { take(try await model.get("/phone/tv")) } catch is CancellationError { } catch { problem = error.localizedDescription }
    }

    private func take(_ now: Tv) {
        if now.volume != tv?.volume, let v = now.volume { volume = Double(v) }
        (tv, problem) = (now, nil)
    }
}
