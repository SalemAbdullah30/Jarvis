import SwiftUI

struct SettingsTab: View {
    @Environment(AppModel.self) private var model
    @Environment(Conversation.self) private var talk
    @Environment(AppLock.self) private var lock
    @AppStorage("appleSpeech") private var appleSpeech = false
    @AppStorage("accent") private var accent = "ice"
    @State private var forgetting = false
    @State private var asksCity = false
    @State private var city = ""
    @State private var problem: String?

    var body: some View {
        @Bindable var talk = talk
        NavigationStack {
            List {
                if let problem { ProblemRow(text: problem).row() }
                Section {
                    link("Accounts: email, calendar, Canvas", "person.crop.circle") { AccountsView() }
                    link("Automations", "clock.arrow.2.circlepath") { AutomationView() }
                    link("Memory", "brain") { MemoryView() }
                    link("Notifications", "bell") { NoticesView() }
                    link("Conversation history", "text.bubble") { HistoryView() }
                    if model.room != nil { link("Room microphone and sound", "mic") { RoomView() } }
                }
                Section {
                    Picker("Language I speak", selection: $talk.language) { Text("English").tag("en"); Text("العربية").tag("ar") }.row()
                    Toggle("Jarvis's own voice", isOn: $talk.ownVoice).row()
                    VStack(alignment: .leading) {
                        LabeledContent("Pause that ends a sentence", value: String(format: "%.1f s", talk.pause)).monospacedDigit()
                        Slider(value: $talk.pause, in: 0.8...3, step: 0.2) { Text("Pause that ends a sentence") }
                    }
                    .row()
                    Toggle("Allow Apple's speech service", isOn: $appleSpeech).row()
                } header: { Text("Voice") } footer: {
                    Text("His own voice is made on Server 2 and speaks English; Arabic answers use the iPhone's voice. Your speech is recognised on this iPhone. Apple's service is only used if you allow it and the language isn't on the iPhone.\n\nHands-free works while the app is open and on the screen. iOS doesn't let it listen in the background.")
                }
                Section {
                    Toggle("Lock with \(lock.kind)", isOn: .init(get: { lock.enabled }, set: { on in Task { await lock.set(on) } })).row()
                    if let problem = lock.problem { Text(problem).font(.footnote).foregroundStyle(Theme.warn).row() }
                    LabeledContent("Pairing kept in", value: PairStore.inKeychain ? "iOS Keychain" : "Protected file").row()
                } header: { Text("Security") } footer: { if !PairStore.inKeychain { Text("The way this app was signed doesn't allow the Keychain, so the pairing is in a file only this app can read, encrypted by iOS and left out of backups.") } }
                Section("Appearance") { Picker("Accent colour", selection: $accent) { ForEach(Theme.accents, id: \.id) { Text($0.name).tag($0.id) } }.row() }
                Section("Server 2") {
                    LabeledContent("Status") { HStack(spacing: 6) { StatusDot(color: model.isOnline ? Theme.good : Theme.bad); Text(model.isOnline ? "Connected" : "Not connected") } }.row()
                    LabeledContent("Address", value: model.pairing.map { "\($0.host):\($0.port)" } ?? "").row()
                    if let about = model.about {
                        LabeledContent("Connection", value: about.private ? "Private, through Tailscale" : "Home network").row()
                        LabeledContent("Version", value: about.version).row()
                        LabeledContent("Model", value: about.model).row()
                        Button { Task { await openCity() } } label: { LabeledContent("City for weather and prayer times") { Image(systemName: "pencil") } }.foregroundStyle(.primary).row()
                    }
                    if let why = model.offlineReason { Text(why).font(.footnote).foregroundStyle(Theme.warn).row(); Button("Try again") { model.reconnect() }.row() }
                    link("Connection check", "stethoscope") { DiagnosticsView() }
                    Button("Unpair this iPhone", role: .destructive) { forgetting = true }.row()
                }
                Section { } footer: { Text("For Siri, the Shortcuts app and the Action Button: look for Jarvis in Shortcuts. The Action Button is set in iOS Settings, Action Button, Shortcut.") }
                Section { LabeledContent("App version", value: "\(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "") (\(Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? ""))").row() }
            }
            .jarvisList()
            .navigationTitle("Settings")
            .confirmationDialog("Unpair this iPhone? You need a new code from Server 2 to connect again. Your conversations and memories stay on the server.", isPresented: $forgetting, titleVisibility: .visible) { Button("Unpair", role: .destructive) { model.forget() } }
            .alert("Your city", isPresented: $asksCity) { TextField("Kuwait City", text: $city); Button("Cancel", role: .cancel) {}; Button("Save") { Task { await saveCity() } } } message: { Text("Weather and prayer times are for there.") }
        }
    }

    private func link(_ name: String, _ symbol: String, @ViewBuilder _ to: @escaping () -> some View) -> some View { NavigationLink(destination: to) { Label(name, systemImage: symbol) }.row() }

    private func openCity() async {
        let now: ManageReply? = try? await model.get("/phone/manage")
        city = now?.city ?? ""
        asksCity = true
    }

    private func saveCity() async {
        do { let after: ManageReply = try await model.post("/phone/manage", ["what": "city", "value": city.trimmed]); problem = after.problem } catch { problem = error.localizedDescription }
    }
}

struct PairView: View {
    @Environment(AppModel.self) private var model
    @State private var address = "jarvis"
    @State private var code = ""
    @State private var problem: String?
    @State private var busy = false
    @FocusState private var focus: Int?

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                VoiceRing(mode: busy ? .thinking : .idle, level: 0).frame(width: 84, height: 84).padding(.top, 36)
                VStack(alignment: .leading, spacing: 8) {
                    Text("Connect to Jarvis").font(.largeTitle.weight(.bold))
                    Text("Turn on Tailscale on this iPhone. Then run this on Server 2 to get a code:").foregroundStyle(.secondary)
                }
                CommandRow(command: "jarvis pair").padding(14).background(Theme.surface, in: .rect(cornerRadius: 12))
                VStack(spacing: 12) {
                    field("Server's Tailscale name", "jarvis") { TextField("jarvis", text: $address).keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled().focused($focus, equals: 0).submitLabel(.next).onSubmit { focus = 1 }.accessibilityIdentifier("address") }
                    field("6-digit code", "") { TextField("000000", text: $code).keyboardType(.numberPad).textContentType(.oneTimeCode).monospacedDigit().focused($focus, equals: 1).accessibilityIdentifier("code") }
                }
                if let problem { Label(problem, systemImage: "exclamationmark.triangle").font(.subheadline).foregroundStyle(Theme.warn) }
                Button { Task { await connect() } } label: { Text(busy ? "Connecting" : "Connect").font(.headline).frame(maxWidth: .infinity, minHeight: 34).foregroundStyle(complete ? .black : .secondary) }
                    .buttonStyle(.borderedProminent).controlSize(.large).disabled(!complete)
                Text("The code works once, for 3 minutes. After that every request is signed with a key kept on this iPhone.").font(.footnote).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 22).padding(.bottom, 24)
        }
        .scrollDismissesKeyboard(.interactively)
    }

    private var complete: Bool { !busy && !address.trimmed.isEmpty && code.filter(\.isNumber).count == 6 }

    private func field(_ name: String, _ hint: String, @ViewBuilder _ input: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 6) { Text(name).font(.subheadline).foregroundStyle(.secondary); input().font(.title3).padding(13).background(Theme.surface, in: .rect(cornerRadius: 12)).overlay { RoundedRectangle(cornerRadius: 12).stroke(Theme.line) } }
    }

    private func connect() async {
        focus = nil
        busy = true
        problem = await model.pair(address: address, code: code)
        busy = false
        Haptic.done(problem == nil)
    }
}

/// Each step to Server 2 on its own, so it's clear which one doesn't work.
struct DiagnosticsView: View {
    @Environment(AppModel.self) private var model
    @State private var lines: [(name: String, value: String, ok: Bool)] = []
    @State private var busy = false

    var body: some View {
        List {
            ForEach(lines, id: \.name) { l in LabeledContent { Text(l.value).multilineTextAlignment(.trailing) } label: { Label(l.name, systemImage: l.ok ? "checkmark.circle" : "xmark.circle").foregroundStyle(l.ok ? .primary : Theme.warn) }.row() }
            if busy { HStack { Text("Checking"); Spacer(); ProgressView() }.foregroundStyle(.secondary).row() }
            else { Button("Check again") { Task { await run() } }.row(); if !lines.isEmpty { Button("Copy", systemImage: "doc.on.doc") { UIPasteboard.general.string = lines.map { "\($0.name): \($0.value)" }.joined(separator: "\n") }.row() } }
        }
        .jarvisList().navigationTitle("Connection check").navigationBarTitleDisplayMode(.inline)
        .task { await run() }
    }

    private func run() async {
        (busy, lines) = (true, [])
        defer { busy = false }
        await check("Server 2 answers", "/phone/state")
        guard lines.last?.ok == true else { lines.append(("What to try", "Turn Tailscale on. Is Server 2 on?", false)); return }
        if let about = model.about { lines.append(("Tailscale", about.private ? "Private connection" : "Not used: this is the home network", about.private)); lines.append(("Server version", about.version, about.api >= 3)) }
        for (name, path) in [("Cameras", "/phone/cameras"), ("Room and sound", "/phone/audio"), ("Desktop", "/phone/desktop"), ("TV", "/phone/tv"), ("Accounts", "/phone/accounts"), ("Notifications", "/phone/notices")] { await check(name, path) }
    }

    private func check(_ name: String, _ path: String) async {
        let began = Date()
        do { let _: Empty = try await model.get(path, timeout: 15); lines.append((name, "\(Int(Date().timeIntervalSince(began) * 1000)) ms", true)) } catch { lines.append((name, error.localizedDescription, false)) }
    }
}
