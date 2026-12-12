import SwiftUI

/// One screen: the ring to talk, what you said and what JARVIS did, a box to type instead, and settings.
struct MainView: View {
    @EnvironmentObject var assistant: Assistant
    @EnvironmentObject var listener: Listener
    @State private var typed = ""
    @State private var showSettings = false
    @FocusState private var typing: Bool

    private let examples = [
        "Open WhatsApp", "Set an alarm for 7 AM", "What's on my calendar today?", "Set a timer for 10 minutes",
        "Remind me to call Mom at 5", "Flashlight on",
    ]

    var body: some View {
        ZStack {
            Palette.background.ignoresSafeArea()
            VStack(spacing: 0) {
                header
                conversation
                talkArea
            }
        }
        .foregroundColor(Palette.text)
        .sheet(isPresented: $showSettings) { SettingsView().environmentObject(assistant) }
    }

    private var header: some View {
        HStack {
            VStack(alignment: .leading, spacing: 4) {
                Text("JARVIS").font(.system(size: 22, weight: .bold)).tracking(5)
                Text("On this iPhone").font(.footnote).foregroundColor(Palette.dim)
            }
            Spacer()
            Button { showSettings = true } label: {
                Image(systemName: "gearshape").font(.title3).foregroundColor(Palette.dim).frame(width: 44, height: 44)
            }
            .accessibilityLabel("Settings")
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
    }

    private var conversation: some View {
        ScrollViewReader { scroller in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 14) {
                    if assistant.turns.isEmpty { welcome }
                    ForEach(assistant.turns) { turn in bubble(turn).id(turn.id) }
                }
                .padding(.horizontal, 20)
                .padding(.vertical, 12)
            }
            .scrollDismissesKeyboard(.interactively)
            .onChange(of: assistant.turns.count) {
                if let last = assistant.turns.last { withAnimation { scroller.scrollTo(last.id, anchor: .bottom) } }
            }
        }
    }

    private var welcome: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Tap the ring, or press the Action Button, and say what you want.")
                .font(.callout).foregroundColor(Palette.dim)
            FlowLayout(spacing: 8) {
                ForEach(examples, id: \.self) { example in
                    Button {
                        Task { await assistant.handle(example) }
                    } label: {
                        Text(example).font(.footnote)
                            .padding(.horizontal, 12).padding(.vertical, 8)
                            .overlay(Capsule().stroke(Palette.line))
                    }
                    .foregroundColor(Palette.cyanHigh)
                }
            }
        }
        .padding(.top, 24)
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
                    .textSelection(.enabled)
            } else {
                HStack(spacing: 8) {
                    ProgressView().tint(Palette.cyan)
                    Text("Working on it…").foregroundColor(Palette.dim)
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
            Text(hint)
                .font(.callout)
                .foregroundColor(listener.listening ? Palette.text : Palette.dim)
                .lineLimit(3)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 24)
                .frame(minHeight: 44)
            Orb(listening: listener.listening, thinking: assistant.busy, level: listener.level, size: typing ? 120 : 200)
                .opacity(assistant.busy ? 0.6 : 1)
                .onTapGesture {
                    typing = false
                    assistant.tapOrb()
                }
                .animation(.easeOut(duration: 0.2), value: typing)
            HStack(spacing: 10) {
                TextField("Or type it…", text: $typed)
                    .focused($typing)
                    .submitLabel(.send)
                    .onSubmit(sendTyped)
                    .padding(.horizontal, 14).padding(.vertical, 11)
                    .background(Palette.card, in: RoundedRectangle(cornerRadius: 14))
                Button(action: sendTyped) {
                    Image(systemName: "arrow.up.circle.fill").font(.system(size: 32))
                }
                .foregroundColor(typed.isEmpty ? Palette.dim : Palette.cyan)
                .disabled(typed.isEmpty || assistant.busy)
                .accessibilityLabel("Send")
            }
            .padding(.horizontal, 16)
            .padding(.bottom, 10)
        }
    }

    private var hint: String {
        if listener.listening { return listener.words.isEmpty ? "Listening…" : listener.words }
        if assistant.busy { return "Working on it…" }
        return "Tap to talk"
    }

    private func sendTyped() {
        let text = typed
        typed = ""
        Task { await assistant.handle(text) }
    }
}

/// Lays out the example buttons in rows that wrap.
struct FlowLayout: Layout {
    var spacing: CGFloat = 8

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width ?? 360
        var x: CGFloat = 0, y: CGFloat = 0, row: CGFloat = 0
        for view in subviews {
            let size = view.sizeThatFits(.unspecified)
            if x + size.width > width && x > 0 {
                x = 0
                y += row + spacing
                row = 0
            }
            x += size.width + spacing
            row = max(row, size.height)
        }
        return CGSize(width: width, height: y + row)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX, y = bounds.minY, row: CGFloat = 0
        for view in subviews {
            let size = view.sizeThatFits(.unspecified)
            if x + size.width > bounds.maxX && x > bounds.minX {
                x = bounds.minX
                y += row + spacing
                row = 0
            }
            view.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(size))
            x += size.width + spacing
            row = max(row, size.height)
        }
    }
}
