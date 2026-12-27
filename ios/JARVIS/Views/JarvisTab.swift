import AVKit
import PDFKit
import PhotosUI
import SwiftUI
import UniformTypeIdentifiers

struct JarvisTab: View {
    @Environment(AppModel.self) private var model
    @Environment(Conversation.self) private var talk
    @State private var typed = ""
    @State private var showOutput = false
    @State private var showComputers = false
    @State private var attachment: Attachment?
    @State private var taking = false
    @State private var picking = false
    @State private var filing = false
    @State private var picked: PhotosPickerItem?
    @FocusState private var typing: Bool

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                if let why = model.offlineReason { banner(why, "wifi.slash", Theme.warn) }
                else if model.serverTooOld { banner("Server 2 needs an update for Vision, Devices and My Day.", "arrow.down.circle", .secondary) }
                if model.live.isOpen, !model.live.full { LivePanel() }
                transcript
                dock
            }
            .background(Theme.background)
            .navigationTitle("Jarvis")
            .navigationBarTitleDisplayMode(.inline)
            .toolbarBackground(Theme.background, for: .navigationBar).toolbarBackground(.visible, for: .navigationBar)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) { NavigationLink { HistoryView() } label: { Label("Conversation history", systemImage: "clock.arrow.circlepath") } }
                ToolbarItem(placement: .topBarLeading) { Button("New conversation", systemImage: "square.and.pencil") { Task { await talk.new() } }.disabled(talk.exchanges.isEmpty || !model.isOnline) }
                ToolbarItem(placement: .principal) {
                    Button { showComputers = true } label: {
                        VStack(spacing: 1) {
                            Text("Jarvis").font(.headline).foregroundStyle(.white)
                            HStack(spacing: 5) {
                                StatusDot(color: model.isOnline ? Theme.good : model.offlineReason == nil ? .secondary : Theme.bad)
                                Text(!model.isOnline ? model.offlineReason == nil ? "Connecting" : "Reconnecting" : "Controls \(model.computer ?? "Server 2")").font(.caption2).foregroundStyle(.secondary)
                                if model.isOnline { Image(systemName: "chevron.down").font(.system(size: 8, weight: .bold)).foregroundStyle(.secondary) }
                            }
                        }
                    }
                    .disabled(!model.ready)
                    .accessibilityElement(children: .combine).accessibilityHint("Chooses the computer")
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button { showOutput = true } label: { Label("Voice output: \(talk.destination.name)", systemImage: talk.output == "none" ? "speaker.slash" : talk.output == "iphone" ? "speaker.wave.2" : "hifispeaker") }
                }
            }
            .sheet(isPresented: $showOutput) { OutputSheet().presentationDetents([.medium, .large]) }
            .sheet(isPresented: $showComputers) { NavigationStack { ComputersView().toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { showComputers = false } } } } }
            .fullScreenCover(isPresented: $taking) { PhoneCamera { if let image = $0 { attachment = .picture(image) } }.ignoresSafeArea() }
            .photosPicker(isPresented: $picking, selection: $picked, matching: .images, preferredItemEncoding: .compatible)
            .fileImporter(isPresented: $filing, allowedContentTypes: [.pdf, .plainText, .text, .rtf, .commaSeparatedText, .json, .sourceCode, .image]) { result in if case .success(let url) = result { read(url) } }
            .onChange(of: picked) { Task { await usePhoto() } }
        }
    }

    private func banner(_ text: String, _ symbol: String, _ color: Color) -> some View {
        Label(text, systemImage: symbol).font(.footnote).foregroundStyle(color).fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16).padding(.vertical, 10).background(Theme.surface)
    }

    // MARK: what was said

    private var transcript: some View {
        ScrollViewReader { scroller in
            ScrollView {
                if talk.exchanges.isEmpty { welcome } else {
                    // Not lazy: there are few, and a list that guesses its heights jumps about when an answer grows.
                    VStack(spacing: 22) { ForEach(talk.exchanges) { ExchangeView(exchange: $0) } }.padding(.horizontal, 16).padding(.top, 18)
                    Color.clear.frame(height: 14).id("end")
                }
            }
            .scrollDismissesKeyboard(.interactively)
            .task(id: End(last: talk.exchanges.last?.id, length: (talk.exchanges.last?.reply.count ?? 0) + (talk.exchanges.last?.images.count ?? 0), asks: talk.asksYesOrNo, typing: typing)) {
                try? await Task.sleep(for: .milliseconds(60)) // after the new text and the controls have their size
                guard !Task.isCancelled, !talk.exchanges.isEmpty else { return }
                withAnimation(.smooth(duration: 0.25)) { scroller.scrollTo("end", anchor: .bottom) }
            }
        }
    }

    /// Anything that moves the end of the conversation.
    private struct End: Equatable { var last: UUID?; var length: Int; var asks: Bool; var typing: Bool }

    private var welcome: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("What do you need, \(model.about?.owner ?? model.pairing?.owner ?? "sir")?").font(.title2.weight(.semibold)).padding(.bottom, 6)
            ForEach(talk.language == "ar" ? ["كيف حال السيرفرات؟", "وش عندي اليوم؟", "وش الجو بكرة؟"] : ["How are both servers?", "What do I have today?", "What's on my desk?"], id: \.self) { idea in
                Button { talk.send(idea) } label: {
                    HStack { Text(idea).foregroundStyle(.primary); Spacer(); Image(systemName: "arrow.up.right").font(.footnote).foregroundStyle(.secondary) }
                        .padding(.vertical, 13).padding(.horizontal, 14).background(Theme.surface, in: .rect(cornerRadius: 12))
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 16).padding(.top, 28)
    }

    // MARK: talking and typing

    private var dock: some View {
        VStack(spacing: 12) {
            if talk.asksYesOrNo {
                HStack(spacing: 10) {
                    Button("No") { talk.send("no") }.buttonStyle(.bordered)
                    Button("Yes") { talk.send("yes") }.buttonStyle(.borderedProminent).foregroundStyle(.black)
                }
                .controlSize(.large)
            }
            StatusLine()
            if !typing { controls }
            if let attachment { chip(attachment) }
            field
        }
        .padding(.top, 10).padding(.bottom, 8)
        .background(alignment: .top) { Divider() }
        .animation(.snappy(duration: 0.25), value: typing)
        .animation(.snappy(duration: 0.25), value: talk.asksYesOrNo)
    }

    private var controls: some View {
        HStack {
            Button { talk.handsFree ? talk.end() : talk.startHandsFree() } label: {
                side(talk.handsFree ? "End" : "Hands-free", talk.handsFree ? "xmark" : "person.wave.2", on: talk.handsFree)
            }
            .disabled(!model.isOnline && !talk.handsFree)
            .frame(maxWidth: .infinity)

            TalkRing(size: 92)

            Button { talk.stop() } label: { side("Stop", "stop.fill", on: false) }
                .disabled(!talk.busy && model.phone?.speaking != true)
                .frame(maxWidth: .infinity)
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 12)
    }

    private func side(_ text: String, _ symbol: String, on: Bool) -> some View {
        VStack(spacing: 5) {
            Image(systemName: symbol).font(.system(size: 17, weight: .semibold)).frame(width: 46, height: 46).background(on ? Theme.accent : Theme.raised, in: .circle).foregroundStyle(on ? .black : .primary)
            Text(text).font(.caption2).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.7)
        }
        .contentShape(.rect)
    }

    private var field: some View {
        HStack(alignment: .bottom, spacing: 8) {
            Menu {
                Button("Take a picture", systemImage: "camera") { taking = true }.disabled(!UIImagePickerController.isSourceTypeAvailable(.camera))
                Button("Photo library", systemImage: "photo") { picking = true }
                Button("File", systemImage: "doc") { filing = true }
            } label: { Image(systemName: "plus").font(.headline).frame(width: 44, height: 44).background(Theme.surface, in: .circle).foregroundStyle(.secondary) }
                .accessibilityLabel("Attach a picture or a file").disabled(!model.ready)
            TextField(attachment == nil ? "Message Jarvis" : "Ask about it", text: $typed, axis: .vertical)
                .lineLimit(1...5).focused($typing).submitLabel(.send)
                .onChange(of: typed) { if typed.hasSuffix("\n") { typed.removeLast(); send() } } // Return sends, long text wraps
                .padding(.horizontal, 15).padding(.vertical, 11)
                .background(Theme.surface, in: .rect(cornerRadius: 21))
                .overlay { RoundedRectangle(cornerRadius: 21).stroke(Theme.line) }
                .accessibilityIdentifier("message")
            if !typed.trimmed.isEmpty || attachment != nil {
                Button(action: send) { Image(systemName: "arrow.up").font(.headline).frame(width: 44, height: 44).background(Theme.accent, in: .circle).foregroundStyle(.black) }
                    .accessibilityLabel("Send").accessibilityIdentifier("sendMessage")
                    .disabled(!model.isOnline)
                    .transition(.scale.combined(with: .opacity))
            }
        }
        .padding(.horizontal, 14)
        .animation(.snappy(duration: 0.2), value: typed.isEmpty)
    }

    private func send() {
        guard model.isOnline else { return }
        if let attachment { talk.send(typed, with: attachment) } else { talk.send(typed) }
        (typed, attachment, typing) = ("", nil, false)
    }

    private func chip(_ a: Attachment) -> some View {
        HStack(spacing: 10) {
            if case .picture(let image) = a { Image(uiImage: image).resizable().scaledToFill().frame(width: 40, height: 40).clipShape(.rect(cornerRadius: 8)) } else { Image(systemName: "doc.text").frame(width: 40, height: 40) }
            Text(a.name).font(.subheadline).lineLimit(1)
            Spacer()
            Button("Remove", systemImage: "xmark.circle.fill") { attachment = nil }.labelStyle(.iconOnly).foregroundStyle(.secondary).frame(width: 40, height: 40)
        }
        .padding(.leading, 6).background(Theme.surface, in: .rect(cornerRadius: 12)).padding(.horizontal, 14)
    }

    private func usePhoto() async {
        guard let picked else { return }
        self.picked = nil
        if let data = try? await picked.loadTransferable(type: Data.self), let image = UIImage(data: data) { attachment = .picture(image) } else { talk.problem = "That photo couldn't be opened." }
    }

    /// The text is taken out here, so only words go to the server. A scanned page has none: its first page is looked at as a picture.
    private func read(_ url: URL) {
        let open = url.startAccessingSecurityScopedResource()
        defer { if open { url.stopAccessingSecurityScopedResource() } }
        let name = url.lastPathComponent
        guard let data = try? Data(contentsOf: url), data.count < 60_000_000 else { talk.problem = "That file couldn't be opened, or it's too big."; return }
        if let image = UIImage(data: data) { attachment = .picture(image); return }
        var text = ""
        if let pdf = PDFDocument(data: data) {
            text = pdf.string ?? ""
            if text.trimmed.count < 20, let page = pdf.page(at: 0) { attachment = .picture(page.thumbnail(of: CGSize(width: 1600, height: 2200), for: .mediaBox)); talk.problem = "This PDF is a scan, so only its first page is looked at."; return }
        } else if url.pathExtension.lowercased() == "rtf" { text = (try? NSAttributedString(data: data, options: [.documentType: NSAttributedString.DocumentType.rtf], documentAttributes: nil))?.string ?? "" }
        else { text = String(data: data, encoding: .utf8) ?? "" }
        guard !text.trimmed.isEmpty else { talk.problem = "There's no text in \(name) that can be read. PDF, text and picture files work."; return }
        attachment = .document(name: name, text: String(text.prefix(600_000)))
    }
}

// These two change many times a second while he talks or listens; on their own, the rest of the screen isn't drawn again with them.

private struct StatusLine: View {
    @Environment(Conversation.self) private var talk

    var body: some View {
        Group {
            if let problem = talk.problem { Text(problem).foregroundStyle(Theme.warn) }
            else if talk.phase == .listening, !talk.listener.words.isEmpty { Text(talk.listener.words).foregroundStyle(.primary) }
            else {
                Text(talk.label).foregroundStyle(.secondary)
            }
        }
        .font(.callout).multilineTextAlignment(.center).lineLimit(3).padding(.horizontal, 20)
        .frame(maxWidth: .infinity, minHeight: 24)
        .accessibilityAddTraits(.updatesFrequently)
    }
}

/// Hold it to talk, or tap once.
struct TalkRing: View {
    @Environment(AppModel.self) private var model
    @Environment(Conversation.self) private var talk
    var size: CGFloat

    var body: some View {
        LiveRing()
            .frame(width: size, height: size)
            .contentShape(.circle)
            .gesture(DragGesture(minimumDistance: 0).onChanged { _ in talk.press() }.onEnded { _ in talk.release() })
            .opacity(model.isOnline ? 1 : 0.4)
            .allowsHitTesting(model.isOnline)
            .accessibilityElement()
            .accessibilityLabel("Talk to Jarvis")
            .accessibilityValue(talk.label)
            .accessibilityAddTraits(.isButton)
            .accessibilityAction { talk.press(); talk.release() } // like a tap: he listens until there's a pause
    }
}

private struct LiveRing: View {
    @Environment(Conversation.self) private var talk

    var body: some View {
        let mode: VoiceRing.Mode = switch talk.phase { case .idle: .idle; case .listening: .listening; case .thinking: .thinking; case .looking: .looking; case .speaking: .speaking }
        VoiceRing(mode: mode, level: talk.level)
    }
}

private extension Conversation {
    /// What he's doing now, in a few words.
    var label: String {
        switch phase {
        case .idle: return "Hold to talk, or tap once"
        case .listening: return handsFree ? "Listening. Just speak" : "Listening"
        case .thinking: return doing ?? "Thinking"
        case .looking: return "Looking"
        case .speaking: return speaker.speaking ? "Speaking on \(Speaker.route)" : "Speaking on \(model?.room?.speaker.map { "Server 2, \($0)" } ?? "Server 2")"
        }
    }
}

struct ExchangeView: View {
    @Environment(Conversation.self) private var talk
    var exchange: Exchange
    @State private var full: PictureViewer.Shown?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let sent = exchange.sent { Button { full = .init(image: sent, caption: "Your picture") } label: { Image(uiImage: sent).resizable().scaledToFit().frame(maxHeight: 180).clipShape(.rect(cornerRadius: 12)) }.buttonStyle(.plain).frame(maxWidth: .infinity, alignment: .trailing).accessibilityLabel("Your picture, opens it") }
            if let file = exchange.file { Label(file, systemImage: "doc.text").font(.subheadline).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .trailing) }
            Text(exchange.said)
                .padding(.horizontal, 14).padding(.vertical, 10)
                .background(Theme.raised, in: .rect(cornerRadius: 18))
                .frame(maxWidth: .infinity, alignment: .trailing).padding(.leading, 48)
                .environment(\.layoutDirection, .leftToRight)
                .accessibilityLabel("You said: \(exchange.said)")
            switch exchange.state {
            case .waiting: EmptyView()
            case .interrupted: note("Interrupted")
            case .answered, .failed:
                VStack(alignment: .leading, spacing: 6) {
                    Text(exchange.reply)
                        .foregroundStyle(exchange.state == .failed ? Theme.warn : .primary)
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .environment(\.layoutDirection, exchange.reply.isArabic ? .rightToLeft : .leftToRight)
                        .accessibilityLabel("Jarvis: \(exchange.reply)")
                    ForEach(exchange.steps.indices, id: \.self) { i in
                        let step = exchange.steps[i]
                        Label(step.asked, systemImage: step.status == "done" ? "checkmark.circle" : step.status == "failed" ? "xmark.circle" : step.status == "asked" ? "questionmark.circle" : "circle.dashed")
                            .font(.subheadline).foregroundStyle(step.status == "failed" ? Theme.warn : .secondary).accessibilityValue(step.status == "left" ? "not started" : step.status == "asked" ? "waits for your answer" : step.status)
                    }
                    ForEach(exchange.pictures) { picture in
                        VStack(alignment: .leading, spacing: 5) {
                            if let image = exchange.images[picture.id] { Button { full = .init(image: image, caption: "\(picture.caption.isEmpty ? picture.source : picture.caption), \(Wall.exactTime(picture.taken))") } label: { Image(uiImage: image).resizable().scaledToFit().clipShape(.rect(cornerRadius: 12)) }.buttonStyle(.plain).accessibilityLabel(picture.caption).accessibilityHint("Opens it full screen") }
                            else { RoundedRectangle(cornerRadius: 12).fill(Theme.surface).aspectRatio(16 / 9, contentMode: .fit).overlay { ProgressView() } }
                            note("\(picture.caption.isEmpty ? picture.source : picture.caption), \(Wall.exactTime(picture.taken))")
                        }
                    }
                    HStack(spacing: 14) {
                        note("\(exchange.at.formatted(date: .omitted, time: .shortened))\(exchange.heardOn.map { " · heard on \($0)" } ?? "")")
                        Button { talk.sayAgain(exchange.reply) } label: { Image(systemName: "speaker.wave.2") }.accessibilityLabel("Say it again on this iPhone")
                        Button { UIPasteboard.general.string = exchange.reply; Haptic.light() } label: { Image(systemName: "doc.on.doc") }.accessibilityLabel("Copy the answer")
                        ShareLink(item: exchange.reply) { Image(systemName: "square.and.arrow.up") }.accessibilityLabel("Share the answer")
                        // Only an answer in words: an order would be carried out a second time.
                        if exchange.state == .answered, exchange.steps.isEmpty, exchange.pictures.isEmpty, exchange.file == nil, exchange.id == talk.exchanges.last?.id, exchange.reply.count > 60 { Button { talk.again(exchange) } label: { Image(systemName: "arrow.clockwise") }.accessibilityLabel("Answer again") }
                        if exchange.state == .failed, exchange.file == nil { Button { talk.again(exchange) } label: { Label("Ask again", systemImage: "arrow.clockwise") } }
                    }
                    .font(.caption).buttonStyle(.borderless)
                }
            }
        }
        .fullScreenCover(item: $full) { PictureViewer(picture: $0) }
    }

    private func note(_ text: String) -> some View { Text(text).font(.caption).foregroundStyle(.secondary) }
}

/// Where he's heard. A place that can't speak is listed with the reason, not offered.
struct OutputSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(Conversation.self) private var talk
    @Environment(\.dismiss) private var dismiss
    @State private var problem: String?

    var body: some View {
        NavigationStack {
            List {
                Section {
                    choice("iphone", "This iPhone", "iphone", detail: Speaker.route, problem: nil)
                    ForEach(model.about?.outputs ?? []) { place in
                        choice(place.id, place.name, symbol(place.kind), detail: "Out loud in the room", problem: place.available ? nil : place.problem)
                    }
                    choice("none", "Silent", "speaker.slash", detail: "Answers are only shown", problem: nil)
                } footer: {
                    Text("Now: \(talk.destination.name).\(talk.destination.note.map { " \($0)" } ?? "")")
                }
                .row()
                if talk.output == "server", let room = model.room, !room.outputs.isEmpty {
                    Section("Server 2 plays on") { RoomSpeakers(problem: $problem) }
                    if let problem { ProblemRow(text: problem).row() }
                }
                Section {
                    HStack {
                        Text("AirPods, Bluetooth, AirPlay")
                        Spacer()
                        RoutePicker().frame(width: 34, height: 34)
                    }
                } footer: { Text("Changes where this iPhone's own sound goes. A TV with AirPlay appears here.") }
                .row()
            }
            .jarvisList()
            .navigationTitle("Voice output").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
        }
    }

    private func symbol(_ kind: String) -> String { kind == "tv" ? "tv" : kind == "pc" ? "desktopcomputer" : "hifispeaker" }

    private func choice(_ id: String, _ name: String, _ symbol: String, detail: String, problem: String?) -> some View {
        Button { talk.output = id; Haptic.light() } label: {
            HStack {
                Label { VStack(alignment: .leading, spacing: 2) { Text(name); Text(problem ?? detail).font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: symbol) }
                Spacer()
                if talk.output == id { Image(systemName: "checkmark").foregroundStyle(Theme.accent) }
            }
            .contentShape(.rect)
        }
        .foregroundStyle(problem == nil ? .primary : .secondary)
        .disabled(problem != nil)
        .accessibilityAddTraits(talk.output == id ? .isSelected : [])
    }
}

struct RoutePicker: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.tintColor = UIColor(Theme.accent)
        view.activeTintColor = UIColor(Theme.accent)
        return view
    }
    func updateUIView(_ view: AVRoutePickerView, context: Context) {}
}
