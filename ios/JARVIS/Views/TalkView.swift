import SwiftUI

/// Hold the ring and talk (or type): JARVIS on the PC does it, and his answer shows here (and is read out).
struct TalkView: View {
    @EnvironmentObject var assistant: Assistant
    @EnvironmentObject var listener: Listener
    @State private var typed = ""
    @State private var pressing = false
    @State private var showSettings = false

    var body: some View {
        VStack(spacing: 0) {
            header
            conversation
            talkArea
        }
        .sheet(isPresented: $showSettings) { SettingsSheet().environmentObject(assistant) }
    }

    private var header: some View {
        HStack {
            VStack(alignment: .leading, spacing: 4) {
                Text("JARVIS").font(.system(size: 22, weight: .bold)).tracking(5)
                HStack(spacing: 6) {
                    Circle().fill(assistant.connected ? Palette.mint : Palette.coral).frame(width: 8, height: 8)
                    Text(statusText).font(.footnote).foregroundColor(Palette.dim)
                }
            }
            Spacer()
            Button { showSettings = true } label: {
                Image(systemName: "gearshape").font(.title3).foregroundColor(Palette.dim)
                    .frame(width: 44, height: 44)
            }
            .accessibilityLabel("Settings")
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
    }

    private var statusText: String {
        guard let pairing = assistant.pairing else { return "" }
        if !assistant.connected { return "Can't reach \(pairing.pc)" }
        switch assistant.pcState {
        case "thinking": return "\(pairing.pc): thinking"
        case "speaking": return "\(pairing.pc): speaking"
        case "listening": return "\(pairing.pc): listening"
        case "paused": return "\(pairing.pc): paused"
        default: return "Connected to \(pairing.pc)"
        }
    }

    private var conversation: some View {
        ScrollViewReader { scroller in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 14) {
                    if assistant.turns.isEmpty {
                        Text("Hold the ring and talk, like \"open Steam\" or \"what's using my RAM?\"")
                            .font(.callout).foregroundColor(Palette.dim)
                            .padding(.top, 30)
                    }
                    ForEach(assistant.turns) { turn in
                        bubble(turn).id(turn.id)
                    }
                }
                .padding(.horizontal, 20)
                .padding(.vertical, 12)
            }
            .onChange(of: assistant.turns.count) { _ in
                if let last = assistant.turns.last { withAnimation { scroller.scrollTo(last.id, anchor: .bottom) } }
            }
        }
    }

    private func bubble(_ turn: Turn) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(turn.you)
                .padding(12)
                .background(Palette.card, in: RoundedRectangle(cornerRadius: 16))
                .frame(maxWidth: .infinity, alignment: .trailing)
            if let answer = turn.jarvis {
                Text(answer)
                    .foregroundColor(turn.failed ? Palette.coral : Palette.cyanHigh)
                    .padding(12)
                    .overlay(RoundedRectangle(cornerRadius: 16).stroke(turn.failed ? Palette.coral.opacity(0.5) : Palette.line))
            } else {
                HStack(spacing: 8) {
                    ProgressView().tint(Palette.cyan)
                    Text("Thinking…").foregroundColor(Palette.dim)
                }
                .padding(.leading, 4)
            }
        }
    }

    private var talkArea: some View {
        VStack(spacing: 10) {
            if let problem = assistant.problem {
                Text(problem).font(.footnote).foregroundColor(Palette.coral).multilineTextAlignment(.center)
                    .padding(.horizontal, 20)
            }
            Text(listener.listening ? (listener.words.isEmpty ? "Listening…" : listener.words) : (assistant.busy ? "Working on it…" : "Hold to talk"))
                .font(.callout)
                .foregroundColor(listener.listening ? Palette.text : Palette.dim)
                .lineLimit(2)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 24)
                .frame(minHeight: 40)
            Orb(active: listener.listening, thinking: assistant.busy, level: listener.level)
                .opacity(assistant.busy ? 0.6 : 1)
                .gesture(
                    DragGesture(minimumDistance: 0)
                        .onChanged { _ in
                            if !pressing {
                                pressing = true
                                assistant.pressTalk()
                            }
                        }
                        .onEnded { _ in
                            pressing = false
                            assistant.releaseTalk()
                        }
                )
            HStack(spacing: 10) {
                TextField("Or type to JARVIS…", text: $typed)
                    .submitLabel(.send)
                    .onSubmit(sendTyped)
                    .padding(12)
                    .background(Palette.card, in: Capsule())
                    .overlay(Capsule().stroke(Palette.line))
                Button(action: sendTyped) {
                    Image(systemName: "arrow.up").font(.headline)
                        .frame(width: 44, height: 44)
                        .background(Palette.cyan, in: Circle())
                        .foregroundColor(Palette.background)
                }
                .disabled(typed.trimmingCharacters(in: .whitespaces).isEmpty || assistant.busy)
                .accessibilityLabel("Send")
            }
            .padding(.horizontal, 16)
            .padding(.bottom, 10)
        }
        .padding(.top, 6)
        .background(Palette.background)
    }

    private func sendTyped() {
        let words = typed
        typed = ""
        Task { await assistant.send(words) }
    }
}

struct SettingsSheet: View {
    @EnvironmentObject var assistant: Assistant
    @Environment(\.dismiss) private var dismiss
    @State private var confirmForget = false

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Toggle("Answer on the phone", isOn: $assistant.answerOnPhone)
                } footer: {
                    Text("On: the phone reads his answers out and the PC stays quiet. Off: he answers out loud on the PC.")
                }
                Section {
                    Button("Stop him talking") { assistant.stopSpeaking() }
                }
                if let pairing = assistant.pairing {
                    Section("Paired PC") {
                        LabeledContent("PC", value: pairing.pc)
                        LabeledContent("Address", value: "\(pairing.host):\(pairing.port)")
                        Button("Forget this PC", role: .destructive) { confirmForget = true }
                    }
                }
                Section {
                    LabeledContent("Version", value: Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "")
                }
            }
            .navigationTitle("Settings")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
            .confirmationDialog("Forget this PC? You'll need a new code from the PC to connect again.", isPresented: $confirmForget, titleVisibility: .visible) {
                Button("Forget this PC", role: .destructive) {
                    assistant.forgetPC()
                    dismiss()
                }
            }
        }
        .preferredColorScheme(.dark)
    }
}
