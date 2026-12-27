import PhotosUI
import SwiftUI

/// Looking through his cameras, only while he's here and asks. No picture is kept, on the phone or on the server.
struct VisionTab: View {
    /// One answer, with the very picture it was given for.
    struct Look: Identifiable {
        let id = UUID()
        let question: String
        let answer: String
        let failed: Bool
        let image: UIImage?
        let source: String
        let clock: String
        let at = Date()
    }
    enum Source: Hashable { case camera(String), iphone, photo }

    @Environment(AppModel.self) private var model
    @State private var cameras = Loader<CamerasReply>()
    @State private var source: Source = .camera("here:user")
    @State private var live = false
    @State private var shown: UIImage?
    @State private var shownAt: String?
    @State private var problem: String?
    @State private var question = ""
    @State private var looks: [Look] = []
    @State private var looking = false
    @State private var work: Task<Void, Never>?
    @State private var taking = false
    @State private var picked: PhotosPickerItem?
    @State private var both = false
    @State private var full: PictureViewer.Shown?
    @FocusState private var typing: Bool

    private var chosen: Camera? { if case .camera(let id) = source { return cameras.value?.cameras.first { $0.id == id } } else { return nil } }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    sources
                    if both { BothCameras(cameras: cameras.value?.cameras ?? []) } else { preview; actions }
                    if let problem { Label(problem, systemImage: "exclamationmark.triangle").font(.subheadline).foregroundStyle(Theme.warn) }
                    results
                    if model.about?.pictures == true, let all = cameras.value?.cameras.filter({ $0.connected && $0.place.isEmpty }), !all.isEmpty { LiveVision(cameras: all) }
                    Text("Pictures are taken only when you ask, looked at on Server 2, and not saved. What you see here is gone when you close the app.").font(.footnote).foregroundStyle(.secondary)
                }
                .padding(16)
            }
            .scrollDismissesKeyboard(.interactively)
            .background(Theme.background)
            .overlay { if !model.ready { Unavailable().background(Theme.background) } }
            .navigationTitle("Vision")
            .refreshable { await load() }
            .task(id: model.connections) { await load() }
            .task(id: live ? source : nil) { if live { await stream() } }
            .onDisappear { live = false; work?.cancel() }
            .fullScreenCover(item: $full) { PictureViewer(picture: $0) }
            .onChange(of: source) { (shown, shownAt, problem, live) = (nil, nil, nil, false) }
            .onChange(of: picked) { Task { await usePhoto() } }
            .fullScreenCover(isPresented: $taking) { PhoneCamera { image in if let image { use(image, "iPhone camera") } }.ignoresSafeArea() }
        }
    }

    // MARK: which camera

    private var sources: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                if (cameras.value?.cameras.filter(\.connected).count ?? 0) > 1 { chip("Both", "rectangle.split.2x1", on: both) { both = true; live = false } }
                ForEach(cameras.value?.cameras ?? []) { camera in
                    chip(camera.title, camera.role == "user" ? "web.camera" : "lamp.desk", dot: camera.connected ? Theme.good : Theme.bad, on: !both && source == .camera(camera.id)) { both = false; source = .camera(camera.id) }
                        .accessibilityValue(camera.connected ? "Connected, \(camera.faces)" : "Not connected")
                }
                chip("iPhone", "camera", on: !both && source == .iphone) { both = false; source = .iphone; if UIImagePickerController.isSourceTypeAvailable(.camera) { taking = true } else { problem = "This device has no camera." } }
                PhotosPicker(selection: $picked, matching: .images, preferredItemEncoding: .compatible) { chipLabel("Photo", "photo", dot: nil, on: !both && source == .photo) }.buttonStyle(.plain)
            }
        }
        .scrollClipDisabled()
    }

    private func chip(_ name: String, _ symbol: String, dot: Color? = nil, on: Bool, act: @escaping () -> Void) -> some View {
        Button { Haptic.light(); act() } label: { chipLabel(name, symbol, dot: dot, on: on) }.buttonStyle(.plain).accessibilityAddTraits(on ? .isSelected : [])
    }

    private func chipLabel(_ name: String, _ symbol: String, dot: Color?, on: Bool) -> some View {
        HStack(spacing: 7) {
            Image(systemName: symbol)
            Text(name)
            if let dot { StatusDot(color: dot) }
        }
        .font(.subheadline.weight(on ? .semibold : .regular)).padding(.horizontal, 14).frame(minHeight: 44)
        .background(on ? Theme.raised : Theme.surface, in: .capsule).overlay { Capsule().stroke(on ? Theme.accent : Theme.line) }
    }

    // MARK: the picture

    private var preview: some View {
        VStack(alignment: .leading, spacing: 10) {
            ZStack {
                Theme.surface
                if let shown { Image(uiImage: shown).resizable().scaledToFit().accessibilityLabel("Picture from \(sourceName)").accessibilityAddTraits(.isButton).onTapGesture { full = .init(image: shown, caption: "\(sourceName)\(shownAt.map { ", \($0)" } ?? "")") } } else { placeholder }
                if looking { Rectangle().fill(.black.opacity(0.45)); VoiceRing(mode: .looking, level: 0.4).frame(width: 72, height: 72) }
            }
            .aspectRatio(16 / 9, contentMode: .fit)
            .clipShape(.rect(cornerRadius: 14))
            HStack {
                if live { Label("Live", systemImage: "record.circle").foregroundStyle(Theme.bad) }
                else if shown != nil { Text(chosen == nil ? "Ready to look at" : "Still picture").foregroundStyle(.secondary) }
                if let shownAt { Text("Taken \(shownAt)").foregroundStyle(.secondary).monospacedDigit() }
                Spacer()
                if let chosen, chosen.connected {
                    Button(live ? "Stop" : "Show live") { live.toggle(); Haptic.light() }.buttonStyle(.bordered).buttonBorderShape(.capsule)
                } else if source == .iphone { Button("Take a picture") { taking = true }.buttonStyle(.bordered).buttonBorderShape(.capsule).disabled(!UIImagePickerController.isSourceTypeAvailable(.camera)) }
            }
            .font(.footnote)
        }
    }

    @ViewBuilder private var placeholder: some View {
        VStack(spacing: 8) {
            Image(systemName: chosen?.connected == false ? "video.slash" : "eye").font(.title2)
            Text(chosen.map { $0.connected ? "\($0.faces). The camera is off until you ask." : $0.problem ?? "Not connected." } ?? (cameras.value == nil && cameras.problem == nil ? "Checking the cameras" : cameras.problem ?? "Take or choose a picture."))
                .font(.subheadline).multilineTextAlignment(.center)
        }
        .foregroundStyle(.secondary).padding(20)
    }

    private var sourceName: String { chosen?.title ?? (source == .iphone ? "iPhone camera" : "Photo library") }

    // MARK: asking

    private var canLook: Bool { !looking && (chosen?.connected == true || (chosen == nil && shown != nil)) }

    private var actions: some View {
        VStack(spacing: 12) {
            HStack(spacing: 10) {
                action("Describe", "text.viewfinder", "ask", "What do you see?")
                action("Identify", "cube.transparent", "identify", "What is this?")
                action("Read text", "doc.text.magnifyingglass", "read", "Read this")
            }
            HStack(alignment: .bottom, spacing: 8) {
                TextField("Ask about this view", text: $question, axis: .vertical).lineLimit(1...4).focused($typing).submitLabel(.send)
                    .onChange(of: question) { if question.hasSuffix("\n") { question.removeLast(); ask() } }
                    .padding(.horizontal, 15).padding(.vertical, 11).background(Theme.surface, in: .rect(cornerRadius: 21)).overlay { RoundedRectangle(cornerRadius: 21).stroke(Theme.line) }
                Button(action: ask) { Image(systemName: "arrow.up").font(.headline).frame(width: 44, height: 44).background(Theme.accent, in: .circle).foregroundStyle(.black) }
                    .accessibilityLabel("Ask").disabled(question.trimmed.isEmpty || !canLook).opacity(question.trimmed.isEmpty || !canLook ? 0.35 : 1)
            }
        }
    }

    private func action(_ name: String, _ symbol: String, _ kind: String, _ words: String) -> some View {
        Button { look(kind, words) } label: {
            VStack(spacing: 6) { Image(systemName: symbol).font(.title3); Text(name).font(.footnote).lineLimit(1).minimumScaleFactor(0.7) }
                .frame(maxWidth: .infinity, minHeight: 62).background(Theme.surface, in: .rect(cornerRadius: 12))
        }
        .buttonStyle(.plain).disabled(!canLook).opacity(canLook ? 1 : 0.4)
    }

    private func ask() {
        guard canLook, !question.trimmed.isEmpty else { return }
        typing = false
        look("ask", question.trimmed)
        question = ""
    }

    /// The server takes a new picture for each question; one from the phone goes along with it.
    private func look(_ kind: String, _ words: String) {
        live = false
        problem = nil
        looking = true
        Haptic.tap()
        let (name, own) = (sourceName, chosen == nil ? shown : nil)
        var body: [String: Any] = ["kind": kind, "question": kind == "ask" && words == "What do you see?" ? "" : words]
        if let chosen { body["camera"] = chosen.id }
        work = Task {
            defer { looking = false }
            do {
                if let own { body["jpeg"] = Self.jpeg(own, longest: kind == "read" ? 1920 : 1280)?.base64EncodedString() ?? "" }
                let reply: LookReply = try await model.post("/phone/look", body, timeout: 90)
                let image = reply.jpeg.flatMap { Data(base64Encoded: $0) }.flatMap(UIImage.init) ?? own
                if let image { shown = image }
                if let taken = reply.taken { shownAt = Wall.exactTime(taken) }
                withAnimation(.snappy) { looks.insert(Look(question: words, answer: reply.answer, failed: reply.problem != nil, image: image, source: name, clock: reply.taken.map(Wall.exactTime) ?? Date().formatted(date: .omitted, time: .standard)), at: 0) }
                Haptic.done(reply.problem == nil)
            } catch is CancellationError { } catch { problem = error.localizedDescription; Haptic.done(false) }
        }
    }

    // MARK: answers

    @ViewBuilder private var results: some View {
        if let now = looks.first {
            TimelineView(.periodic(from: .now, by: 15)) { time in
                VStack(alignment: .leading, spacing: 8) {
                    let old = time.date.timeIntervalSince(now.at) > 60
                    Label(now.failed ? "Couldn't look" : old ? "Seen \(Int(time.date.timeIntervalSince(now.at) / 60)) min ago" : "Seen just now", systemImage: now.failed ? "eye.slash" : "eye")
                        .font(.footnote.weight(.semibold)).foregroundStyle(now.failed ? Theme.warn : old ? .secondary : Theme.accent)
                    Text(now.question).font(.subheadline).foregroundStyle(.secondary)
                    Text(now.answer).font(.body).textSelection(.enabled)
                    Text("\(now.source), \(now.clock)").font(.caption).foregroundStyle(.secondary).monospacedDigit()
                }
                .frame(maxWidth: .infinity, alignment: .leading).padding(14).background(Theme.surface, in: .rect(cornerRadius: 14))
            }
        }
        if looks.count > 1 {
            VStack(alignment: .leading, spacing: 0) {
                HStack {
                    Text("Earlier, no longer current").font(.footnote.weight(.semibold)).foregroundStyle(.secondary)
                    Spacer()
                    Button("Clear") { withAnimation { looks.removeAll() } }.font(.footnote)
                }
                .padding(.bottom, 8)
                ForEach(looks.dropFirst()) { past in
                    HStack(alignment: .top, spacing: 12) {
                        if let image = past.image { Image(uiImage: image).resizable().scaledToFill().frame(width: 64, height: 44).clipShape(.rect(cornerRadius: 6)).opacity(0.7).accessibilityHidden(true) }
                        VStack(alignment: .leading, spacing: 3) {
                            Text(past.answer).font(.subheadline)
                            Text("\(past.source), \(past.clock)").font(.caption).foregroundStyle(.secondary).monospacedDigit()
                        }
                    }
                    .padding(.vertical, 10)
                    if past.id != looks.last?.id { Divider() }
                }
            }
        }
    }

    // MARK: work

    private func load() async {
        guard model.ready else { return }
        await cameras.load { try await model.get("/phone/cameras") }
        // The first look at the tab: a camera that's there rather than one that isn't.
        if let all = cameras.value?.cameras, case .camera = source, chosen?.connected != true, let up = all.first(where: \.connected) ?? (chosen == nil ? all.first : nil) { source = .camera(up.id) }
    }

    /// One picture after the other while he looks, for a minute at most; then the camera goes off by itself.
    private func stream() async {
        guard let id = chosen?.id else { live = false; return }
        problem = nil
        let until = Date().addingTimeInterval(60)
        while !Task.isCancelled, Date() < until {
            do {
                let began = Date()
                let picture: PictureReply = try await model.post("/phone/camera", ["camera": id], timeout: 20)
                try Task.checkCancellation()
                if let data = Data(base64Encoded: picture.jpeg), let image = UIImage(data: data) { (shown, shownAt) = (image, Wall.exactTime(picture.taken)) }
                try await Task.sleep(for: .seconds(max(0.05, 0.4 - Date().timeIntervalSince(began))))
            } catch is CancellationError { return } catch { problem = error.localizedDescription; break }
        }
        if !Task.isCancelled { live = false }
    }

    private func usePhoto() async {
        guard let picked else { return }
        self.picked = nil
        if let data = try? await picked.loadTransferable(type: Data.self), let image = UIImage(data: data) { use(image, "Photo library") } else { problem = "That photo couldn't be opened." }
    }

    private func use(_ image: UIImage, _ from: String) {
        both = false
        source = from == "iPhone camera" ? .iphone : .photo
        Task { (shown, shownAt, problem) = (image, from == "iPhone camera" ? Date().formatted(date: .omitted, time: .standard) : nil, nil) } // after the change of source has cleared the last one
    }

    /// Smaller, upright, and without where and when it was taken.
    static func jpeg(_ image: UIImage, longest: CGFloat) -> Data? {
        let scale = min(1, longest / max(image.size.width, image.size.height))
        let size = CGSize(width: (image.size.width * scale).rounded(), height: (image.size.height * scale).rounded())
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        format.opaque = true
        return UIGraphicsImageRenderer(size: size, format: format).image { _ in image.draw(in: CGRect(origin: .zero, size: size)) }.jpegData(compressionQuality: 0.82)
    }
}

/// The two webcams next to each other, a new picture of each in turn, for as long as it's switched on: two minutes at most.
struct BothCameras: View {
    @Environment(AppModel.self) private var model
    var cameras: [Camera]
    @State private var pictures: [String: (UIImage, String)] = [:]
    @State private var problems: [String: String] = [:]
    @State private var on = false
    @State private var full: PictureViewer.Shown?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .top, spacing: 10) {
                ForEach(cameras.prefix(2)) { c in
                    VStack(alignment: .leading, spacing: 6) {
                        ZStack {
                            Theme.surface
                            if let (image, at) = pictures[c.id] { Image(uiImage: image).resizable().scaledToFit().onTapGesture { full = .init(image: image, caption: "\(c.title), \(at)") }.accessibilityLabel("Picture from \(c.title)").accessibilityAddTraits(.isButton) }
                            else { Image(systemName: c.connected ? "web.camera" : "video.slash").foregroundStyle(.secondary) }
                        }
                        .aspectRatio(4 / 3, contentMode: .fit).clipShape(.rect(cornerRadius: 12))
                        HStack(spacing: 5) { StatusDot(color: c.connected ? Theme.good : Theme.bad); Text(c.name).font(.footnote.weight(.semibold)).lineLimit(1) }
                        Text(problems[c.id] ?? pictures[c.id].map { "Taken \($0.1)" } ?? (c.connected ? c.faces : c.problem ?? "Not connected")).font(.caption2).foregroundStyle(problems[c.id] == nil ? .secondary : Theme.warn).monospacedDigit()
                    }
                }
            }
            HStack {
                if on { Label("Live", systemImage: "record.circle").foregroundStyle(Theme.bad).font(.footnote) }
                Spacer()
                Button(on ? "Stop" : "Show both live") { on.toggle(); Haptic.light() }.buttonStyle(.bordered).buttonBorderShape(.capsule).font(.footnote)
            }
        }
        .fullScreenCover(item: $full) { PictureViewer(picture: $0) }
        .onDisappear { on = false }
        .task(id: on) {
            guard on else { return }
            let until = Date().addingTimeInterval(120)
            while !Task.isCancelled, Date() < until {
                for c in cameras.prefix(2) where c.connected {
                    do {
                        let now: PictureReply = try await model.post("/phone/camera", ["camera": c.id], timeout: 20)
                        if let data = Data(base64Encoded: now.jpeg), let image = UIImage(data: data) { pictures[c.id] = (image, Wall.exactTime(now.taken)); problems[c.id] = nil }
                    } catch is CancellationError { return } catch { problems[c.id] = error.localizedDescription; try? await Task.sleep(for: .seconds(2)) }
                }
                try? await Task.sleep(for: .milliseconds(150))
            }
            if !Task.isCancelled { on = false }
        }
    }
}

/// iOS's own camera screen: one picture, handed over and not saved to Photos.
struct PhoneCamera: UIViewControllerRepresentable {
    var done: (UIImage?) -> Void
    @Environment(\.dismiss) private var dismiss

    func makeUIViewController(context: Context) -> UIImagePickerController {
        let camera = UIImagePickerController()
        camera.sourceType = .camera
        camera.delegate = context.coordinator
        return camera
    }
    func updateUIViewController(_ controller: UIImagePickerController, context: Context) {}
    func makeCoordinator() -> Coordinator { Coordinator(self) }

    final class Coordinator: NSObject, UIImagePickerControllerDelegate, UINavigationControllerDelegate {
        let parent: PhoneCamera
        init(_ parent: PhoneCamera) { self.parent = parent }
        func imagePickerController(_ picker: UIImagePickerController, didFinishPickingMediaWithInfo info: [UIImagePickerController.InfoKey: Any]) {
            parent.done(info[.originalImage] as? UIImage)
            parent.dismiss()
        }
        func imagePickerControllerDidCancel(_ picker: UIImagePickerController) { parent.done(nil); parent.dismiss() }
    }
}
