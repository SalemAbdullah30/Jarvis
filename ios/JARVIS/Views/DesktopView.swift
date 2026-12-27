import SwiftUI

/// A computer's desktop: its picture with his finger as the mouse, its windows, apps and files, and what was done there.
struct DesktopView: View {
    @Environment(AppModel.self) private var model
    /// Nil: the one his orders are for.
    var computer: String?
    var name: String?
    @State private var part = 0
    @State private var state = Loader<DesktopReply>()
    @State private var said: String?
    @State private var words = ""
    @State private var closing: DesktopReply.Window?
    @State private var asks: (say: String, body: [String: Any])?
    private var title: String { name ?? state.value?.name ?? "Computer" }

    var body: some View {
        VStack(spacing: 0) {
            Picker("Show", selection: $part) { Text("Screen").tag(0); Text("Windows").tag(1); Text("Apps").tag(2); Text("Files").tag(3); Text("Done").tag(4) }.pickerStyle(.segmented).padding(.horizontal, 16).padding(.vertical, 8)
            if let now = state.value, !now.reachable || now.locked {
                ContentUnavailableView(now.locked ? "The desktop is locked" : "The desktop can't be reached", systemImage: now.locked ? "lock.display" : "display.trianglebadge.exclamationmark", description: Text(now.locked ? "Unlock \(title) at the computer itself: Jarvis doesn't know your password." : now.problem ?? "Nobody is signed in to \(title)."))
            } else {
                switch part {
                case 0: RemoteScreen(computer: computer, name: title, live: state.value?.live)
                case 3: FolderView(computer: computer, name: title, path: "")
                default: list
                }
            }
        }
        .background(Theme.background)
        .navigationTitle(title).navigationBarTitleDisplayMode(.inline)
        .toolbar { Button("Stop everything", systemImage: "stop.circle") { Haptic.tap(); Task { await model.stopServer(); said = "Stopped."; await load() } }.tint(Theme.bad) }
        .task(id: "\(model.connections)|\(part)") { while !Task.isCancelled { await load(); try? await Task.sleep(for: .seconds(part == 0 ? 20 : 5)) } }
        .confirmationDialog("Close \(closing?.app ?? "")? Unsaved work in it may be lost.", isPresented: .init(get: { closing != nil }, set: { if !$0 { closing = nil } }), titleVisibility: .visible, presenting: closing) { w in Button("Close it", role: .destructive) { act("close", w.id, w.app) } }
        .alert("Are you sure?", isPresented: .init(get: { asks != nil }, set: { if !$0 { asks = nil } })) { Button("Cancel", role: .cancel) {}; Button("Do it", role: .destructive) { if let a = asks { send(a.body.merging(["confirmed": true]) { _, new in new }) } } } message: { Text(asks?.say ?? "") }
    }

    private var list: some View {
        List {
            if let problem = state.problem { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let said { Text(said).font(.subheadline).row() }
            if let now = state.value {
                switch part {
                case 1:
                    Section {
                        if now.windows.isEmpty { Text("No windows are open").foregroundStyle(.secondary).row() }
                        ForEach(now.windows) { w in
                            HStack {
                                Button { act("focus", w.id, w.app) } label: {
                                    VStack(alignment: .leading, spacing: 2) { Text(w.app); Text(w.title).font(.caption).foregroundStyle(.secondary).lineLimit(1); if w.focused || w.minimized { Text(w.focused ? "In front" : "Minimized").font(.caption2).foregroundStyle(w.focused ? Theme.accent : .secondary) } }.frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                                }
                                .buttonStyle(.plain)
                                Menu {
                                    Button("Bring to the front", systemImage: "macwindow") { act("focus", w.id, w.app) }
                                    Button("Full screen", systemImage: "arrow.up.left.and.arrow.down.right") { act("fullscreen", w.id, w.app) }
                                    Button("Maximize", systemImage: "rectangle.expand.vertical") { act("maximize", w.id, w.app) }
                                    Button("Minimize", systemImage: "minus") { act("minimize", w.id, w.app) }
                                    Button("Close", systemImage: "xmark", role: .destructive) { closing = w }
                                } label: { Image(systemName: "ellipsis.circle").frame(width: 40, height: 40) }.accessibilityLabel("Actions for \(w.app)")
                            }
                            .row()
                        }
                    }
                    Section("Media and sound") {
                        HStack { media("backward.fill", "Previous", "previous"); media("playpause.fill", "Play or pause", "play_pause"); media("forward.fill", "Next", "next"); media("speaker.minus", "Quieter", "volume_down"); media("speaker.plus", "Louder", "volume_up"); media("speaker.slash", "Mute", "mute") }.row()
                    }
                    Section { Button("Which browser tabs are open?", systemImage: "square.on.square") { model.tell("which tabs are open") }.row() } footer: { Text("Browser tabs, pages and longer orders go through Jarvis in the conversation.") }
                case 2:
                    Section {
                        TextField("Search apps", text: $words).autocorrectionDisabled().row()
                        ForEach(now.apps.filter { words.trimmed.isEmpty || $0.name.localizedCaseInsensitiveContains(words.trimmed) }.sorted { $0.name < $1.name }) { app in Button(app.name) { act("open", app.id, app.name) }.foregroundStyle(.primary).row() }
                    }
                default:
                    Section {
                        if now.history.isEmpty { Text("Nothing yet").foregroundStyle(.secondary).row() }
                        ForEach(now.history, id: \.self) { d in
                            VStack(alignment: .leading, spacing: 2) {
                                Label(d.what.prefix(1).uppercased() + d.what.dropFirst(), systemImage: d.ok ? "checkmark.circle" : "xmark.circle").foregroundStyle(d.ok ? .primary : Theme.warn)
                                if !d.result.isEmpty { Text(d.result).font(.caption).foregroundStyle(.secondary).lineLimit(3) }
                                Text("\(Wall.moment(d.at, now: model.about?.now))\(d.device == "pc" ? ", on the PC" : "")").font(.caption).foregroundStyle(.secondary)
                            }
                            .row()
                        }
                    } footer: { Text("The last things done on a computer, by voice or from here. Say \"undo that\" to take back the last one.") }
                }
            } else if state.problem == nil { ProgressView().row() }
        }
        .jarvisList()
    }

    private func media(_ symbol: String, _ name: String, _ what: String) -> some View { Button { Haptic.light(); act(what, "", "") } label: { Image(systemName: symbol).frame(maxWidth: .infinity, minHeight: 40) }.buttonStyle(.borderless).accessibilityLabel(name) }

    private func act(_ what: String, _ id: String, _ name: String) { send(["what": what, "id": id, "name": name]) }

    private func send(_ body: [String: Any]) {
        Task {
            do {
                let a: Answered<DesktopReply> = try await model.post("/phone/desktop", meant(computer, body), timeout: 30)
                if a.confirm { asks = (a.say ?? "", body); return }
                if let now = a.value { (state.value, said) = (now, now.say) }
                Haptic.done(a.value?.ok != false)
            } catch { said = error.localizedDescription; Haptic.done(false) }
        }
    }

    private func load() async {
        guard model.ready else { return }
        if let computer { await state.load { try await model.post("/phone/desktop", ["what": "state", "computer": computer]) } } else { await state.load { try await model.get("/phone/desktop") } }
    }
}

/// Which computer it's for; without one Server 2 takes the one that's chosen.
private func meant(_ computer: String?, _ body: [String: Any]) -> [String: Any] {
    var all = body
    if let computer { all["computer"] = computer }
    return all
}

/// The screen as a picture every second or so, only while it's looked at. Tap to click, hold for the right button, drag up or down with the scroll buttons.
private struct RemoteScreen: View {
    @Environment(AppModel.self) private var model
    var computer: String?
    var name: String
    var live: String?
    @State private var image: UIImage?
    @State private var taken = ""
    @State private var problem: String?
    @State private var control = false
    @State private var typed = ""
    @State private var mark: CGPoint?
    @State private var zoom: CGFloat = 1
    @GestureState private var pinch: CGFloat = 1
    @State private var full: PictureViewer.Shown?
    @FocusState private var typing: Bool

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                if let image {
                    let ratio = image.size.width / max(1, image.size.height)
                    ScrollView([.horizontal, .vertical], showsIndicators: false) {
                        GeometryReader { g in
                            Image(uiImage: image).resizable()
                                .overlay { if let mark { Circle().stroke(Theme.accent, lineWidth: 2).frame(width: 24, height: 24).position(mark) } }
                                .contentShape(.rect)
                                .onTapGesture(count: 2, coordinateSpace: .local) { at in touch(at, g.size, "double") }
                                .onTapGesture(coordinateSpace: .local) { at in touch(at, g.size, "left") }
                        }
                        .frame(width: (UIScreen.main.bounds.width - 32) * zoom * pinch, height: (UIScreen.main.bounds.width - 32) * zoom * pinch / ratio)
                    }
                    .frame(height: min(420, (UIScreen.main.bounds.width - 32) / ratio * max(1, min(1.6, zoom))))
                    .simultaneousGesture(MagnifyGesture().updating($pinch) { now, state, _ in state = now.magnification }.onEnded { zoom = min(5, max(1, zoom * $0.magnification)) })
                    .clipShape(.rect(cornerRadius: 12))
                    .accessibilityLabel("The screen of \(name)")
                    HStack { Text("Taken \(taken)").monospacedDigit(); Spacer(); if zoom > 1 { Button("Whole screen") { withAnimation { zoom = 1 } } }; Button("Full screen", systemImage: "arrow.up.left.and.arrow.down.right") { full = .init(image: image, caption: "\(name), \(taken)") }.labelStyle(.iconOnly) }.font(.footnote).foregroundStyle(.secondary)
                } else if problem == nil { ProgressView().frame(maxWidth: .infinity, minHeight: 200) }
                if let problem { ProblemRow(text: problem) { self.problem = nil; Task { await shoot() } } }
                if let live, model.about?.video == true { Button("Watch live", systemImage: "play.display") { model.live.open(live, role: "", name: name) }.buttonStyle(.bordered) }
                Toggle("Control with touch", isOn: $control).padding(14).background(Theme.surface, in: .rect(cornerRadius: 12))
                if control {
                    HStack(spacing: 8) { key("Right click", "contextualmenu.and.cursorarrow") { if let place { send(["type": "click", "x": place.x, "y": place.y, "button": "right"]) } }; key("Scroll up", "arrow.up") { send(["type": "scroll", "direction": "up", "steps": 4]) }; key("Scroll down", "arrow.down") { send(["type": "scroll", "direction": "down", "steps": 4]) }; key("Escape", "escape") { press("escape") }; key("Enter", "return") { press("enter") } }
                    HStack(spacing: 8) {
                        TextField("Type on \(name)", text: $typed).focused($typing).autocorrectionDisabled().textInputAutocapitalization(.never).submitLabel(.send).onSubmit(type)
                            .padding(.horizontal, 15).padding(.vertical, 11).background(Theme.surface, in: .rect(cornerRadius: 21)).overlay { RoundedRectangle(cornerRadius: 21).stroke(Theme.line) }
                        Button("Type", action: type).disabled(typed.isEmpty)
                    }
                    ScrollView(.horizontal, showsIndicators: false) { HStack(spacing: 8) { ForEach(["tab", "backspace", "ctrl+c", "ctrl+v", "ctrl+z", "ctrl+l", "ctrl+t", "ctrl+w", "alt+tab", "up", "down", "left", "right"], id: \.self) { k in Button(k) { press(k) }.buttonStyle(.bordered).font(.footnote) } } }
                    Text("Tap to click, tap twice to double-click. Right click is where you tapped last. Don't type passwords here unless you must: they go to the window in front.").font(.footnote).foregroundStyle(.secondary)
                }
            }
            .padding(16)
        }
        .scrollDismissesKeyboard(.interactively)
        .task(id: model.connections) { while !Task.isCancelled { await shoot(); try? await Task.sleep(for: .seconds(problem == nil ? 1.2 : 8)) } }
        .fullScreenCover(item: $full) { PictureViewer(picture: $0) }
    }

    @State private var place: CGPoint?

    private func key(_ name: String, _ symbol: String, act: @escaping () -> Void) -> some View { Button { Haptic.light(); act() } label: { Image(systemName: symbol).frame(maxWidth: .infinity, minHeight: 34) }.buttonStyle(.bordered).accessibilityLabel(name) }
    private func press(_ keys: String) { send(["type": "keys", "keys": keys]) }
    private func type() { guard !typed.isEmpty else { return }; send(["type": "text", "text": typed]); typed = "" }

    private func touch(_ at: CGPoint, _ size: CGSize, _ button: String) {
        guard control else { return }
        let where_ = CGPoint(x: min(1, max(0, at.x / size.width)), y: min(1, max(0, at.y / size.height)))
        (mark, place) = (at, where_)
        Haptic.light()
        send(["type": "click", "x": where_.x, "y": where_.y, "button": button])
        Task { try? await Task.sleep(for: .seconds(0.7)); mark = nil }
    }

    private func send(_ body: [String: Any]) {
        Task {
            do { let done: Said = try await model.post("/phone/touch", meant(computer, body), timeout: 10); problem = done.ok == true ? nil : done.say; if done.ok != true { Haptic.done(false) } } catch { problem = error.localizedDescription }
            await shoot()
        }
    }

    private func shoot() async {
        do {
            let now: ScreenReply = try await model.post("/phone/screen", meant(computer, [:]), timeout: 20)
            if let data = Data(base64Encoded: now.jpeg), let picture = UIImage(data: data) { (image, taken) = (picture, Wall.exactTime(now.taken)) }
        } catch is CancellationError { } catch { if image == nil { problem = error.localizedDescription } }
    }
}

/// His own folders on a computer, without anything hidden.
struct FolderView: View {
    @Environment(AppModel.self) private var model
    var computer: String?
    var name: String
    var path: String
    @State private var folder = Loader<FolderReply>()
    @State private var said: String?

    var body: some View {
        List {
            if let problem = folder.problem ?? (folder.value?.ok == false ? folder.value?.say : nil) { ProblemRow(text: problem) { Task { await load() } }.row() }
            if let said { Text(said).font(.subheadline).row() }
            ForEach(folder.value?.items ?? [], id: \.self) { item in
                let to = path.isEmpty ? item.name : "\(path)/\(item.name)"
                if item.folder { NavigationLink { FolderView(computer: computer, name: name, path: to) } label: { Label(item.name, systemImage: "folder") }.row() }
                else {
                    Button { Task { await open(to) } } label: {
                        Label { VStack(alignment: .leading, spacing: 2) { Text(item.name).foregroundStyle(.primary); Text("\(ByteCountFormatter.string(fromByteCount: item.bytes ?? 0, countStyle: .file)), \(Wall.dayName(item.changed, now: model.about?.now))").font(.caption).foregroundStyle(.secondary) } } icon: { Image(systemName: "doc") }
                    }
                    .row()
                }
            }
            if let more = folder.value?.more, more > 0 { Text("and \(more) more").foregroundStyle(.secondary).row() }
            Section { } footer: { Text("Tap a file to open it on \(name). Hidden files aren't shown. To move, rename or delete, ask Jarvis: he checks first, and deleted files go to the trash.") }
        }
        .jarvisList()
        .overlay { if folder.value == nil, folder.problem == nil { ProgressView() } else if folder.value?.items?.isEmpty == true { ContentUnavailableView("Empty folder", systemImage: "folder") } }
        .navigationTitle(path.isEmpty ? name : path.split(separator: "/").last.map(String.init) ?? "").navigationBarTitleDisplayMode(.inline)
        .task { await load() }
        .refreshable { await load() }
    }

    private func load() async { await folder.load { try await model.post("/phone/desktop", meant(computer, ["what": "folder", "path": path])) } }
    private func open(_ file: String) async { do { let r: FolderReply = try await model.post("/phone/desktop", meant(computer, ["what": "open_file", "path": file])); said = r.say; Haptic.done(r.ok) } catch { said = error.localizedDescription } }
}
