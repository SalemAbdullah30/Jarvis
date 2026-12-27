import AVFoundation
import Observation
import SwiftUI
import UIKit

/// One exchange: what he said, and Jarvis's answer when it comes.
struct Exchange: Identifiable, Equatable {
    enum State: Equatable { case waiting, answered, failed, interrupted }
    let id = UUID()
    let said: String
    var reply = ""
    var state = State.waiting
    var at = Date()
    /// Where it was really heard; nil when it wasn't read out.
    var heardOn: String?
    var pictures: [PhoneState.Shown] = []
    var images: [String: UIImage] = [:]
    /// Of an order with several parts.
    var steps: [PhoneState.Step] = []
    /// What he sent along: a picture, or a document's name.
    var sent: UIImage?
    var file: String?
}

/// Something to look at or read for one question. Not kept on the server.
enum Attachment: Equatable {
    case picture(UIImage)
    case document(name: String, text: String)
    var name: String { switch self { case .picture: "Picture"; case .document(let name, _): name } }
}

@MainActor @Observable
final class Conversation {
    enum Phase: Equatable { case idle, listening, thinking, looking, speaking }

    private(set) var exchanges: [Exchange] = []
    private(set) var phase = Phase.idle
    private(set) var handsFree = false
    /// "2 of 4: go to YouTube", while he works through an order.
    private(set) var doing: String?
    var problem: String?

    /// "iphone", "server", or "none" to only show the answers.
    var output: String { didSet { UserDefaults.standard.set(output, forKey: "output") } }
    /// "en" or "ar": what he speaks. Typed text may be either.
    var language = UserDefaults.standard.string(forKey: "language") ?? "en" { didSet { UserDefaults.standard.set(language, forKey: "language") } }
    var ownVoice = UserDefaults.standard.object(forKey: "ownVoice") as? Bool ?? true { didSet { UserDefaults.standard.set(ownVoice, forKey: "ownVoice") } }
    var pause = UserDefaults.standard.object(forKey: "pause") as? Double ?? 1.4 { didSet { UserDefaults.standard.set(pause, forKey: "pause") } }

    let listener = Listener()
    let speaker = Speaker()
    @ObservationIgnored weak var model: AppModel?
    @ObservationIgnored private var work: Task<Void, Never>?
    @ObservationIgnored private var pressed: Date?
    @ObservationIgnored private var restored = false

    init() {
        // 0.1.0's "Answer on the phone" switch.
        output = UserDefaults.standard.string(forKey: "output") ?? (UserDefaults.standard.object(forKey: "answerOnPhone") as? Bool == false ? "server" : "iphone")
        NotificationCenter.default.addObserver(forName: AVAudioSession.interruptionNotification, object: nil, queue: .main) { [weak self] note in
            let began = (note.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt).flatMap(AVAudioSession.InterruptionType.init) == .began
            Task { @MainActor in if began, let self, self.phase == .listening || self.handsFree { self.end("A call or another app took the microphone.") } }
        }
    }

    var level: Float { phase == .listening ? listener.level : phase == .speaking ? (speaker.speaking ? speaker.level : 0.35) : 0 }
    var busy: Bool { phase != .idle }

    /// He asked back "Shall I …?": a yes or no is one tap away.
    var asksYesOrNo: Bool { phase == .idle || phase == .speaking ? exchanges.last.map { $0.state == .answered && $0.reply.hasSuffix("?") && $0.reply.contains("Shall I") } ?? false : false }

    /// Where the next answer will be heard, checked against what the server says is there.
    var destination: (name: String, note: String?) {
        switch output {
        case "none": return ("Silent", nil)
        case "iphone": return (Speaker.route, nil)
        default:
            guard let place = model?.about?.outputs.first(where: { $0.id == output }) else { return ("Server 2", nil) }
            return place.available ? (Self.room(place, model), nil) : (Speaker.route, "\(place.name) can't be used: \(place.problem ?? "it isn't there")")
        }
    }
    /// "Server 2, the TV": also which of its speakers, when the server knows.
    private static func room(_ place: About.Output, _ model: AppModel?) -> String { place.id == "server" ? model?.room?.speaker.map { "\(place.name), \($0)" } ?? place.name : place.name }
    private var onServer: Bool { output != "none" && output != "iphone" && (model?.about?.outputs.first { $0.id == output }?.available ?? (output == "server")) }

    // MARK: talking

    /// Holding: he listens until it's let go. A short tap: until he pauses.
    func press() {
        guard pressed == nil else { return }
        pressed = Date()
        if handsFree { end(); pressed = nil; return }
        interrupt()
        Haptic.tap()
        work = Task { await self.listenOnce() }
    }

    func release() {
        guard let since = pressed else { return }
        pressed = nil
        guard Date().timeIntervalSince(since) > 0.35, phase == .listening else { return } // tapped: listenOnce ends it at a pause
        work?.cancel()
        work = Task {
            let words = await listener.finish()
            Haptic.light()
            if words.isEmpty { phase = .idle; problem = "I didn't catch anything." } else { await exchange(words) }
            phase = .idle
        }
    }

    private func listenOnce() async {
        do {
            try await listener.permissions()
            try Task.checkCancellation()
            try listener.start(language)
            phase = .listening
            while pressed != nil { try await Task.sleep(for: .milliseconds(50)) }
            let words = try await listener.untilPause(pause, patience: 8)
            if !words.isEmpty { Haptic.light(); await exchange(words) }
        } catch is CancellationError { return } catch {
            pressed = nil
            listener.cancel()
            problem = error.localizedDescription
            Haptic.done(false)
        }
        phase = .idle
    }

    /// Several turns without touching the phone, while the app is open and on the screen. iOS doesn't allow more, and nothing here claims it.
    func startHandsFree() {
        interrupt()
        problem = nil
        handsFree = true
        UIApplication.shared.isIdleTimerDisabled = true
        Haptic.tap()
        work = Task {
            var silent = 0
            do {
                try await listener.permissions()
                while handsFree, !Task.isCancelled {
                    try listener.start(language)
                    phase = .listening
                    let words = try await listener.untilPause(pause, patience: 30)
                    try Task.checkCancellation()
                    if words.isEmpty {
                        silent += 1
                        if silent == 2 { end("Hands-free ended after a minute of silence."); return }
                        continue
                    }
                    silent = 0
                    Haptic.light()
                    await exchange(words)
                    if exchanges.last?.reply == "Standing by." { end(); return }
                }
            } catch is CancellationError { } catch { end(error.localizedDescription) }
        }
    }

    /// Ends whatever is going on, hands-free too.
    func end(_ why: String? = nil) {
        handsFree = false
        UIApplication.shared.isIdleTimerDisabled = model?.live.isOpen == true
        interrupt()
        if let why { problem = why }
        try? AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation)
    }

    /// Stop talking, stop thinking, stop doing: here and on the server.
    func stop() {
        Haptic.tap()
        let wasOnServer = phase == .thinking || phase == .looking || phase == .speaking && !speaker.speaking
        let on = handsFree
        interrupt()
        if wasOnServer || model?.phone?.speaking == true { Task { await model?.stopServer() } }
        if on { startHandsFree() } // he interrupted the answer, not the conversation
    }

    private func interrupt() {
        work?.cancel()
        work = nil
        listener.cancel()
        speaker.stop()
        problem = nil
        if let i = exchanges.indices.last, exchanges[i].state == .waiting { exchanges[i].state = .interrupted }
        phase = .idle
    }

    func send(_ text: String) {
        let words = text.trimmed
        guard !words.isEmpty else { return }
        let on = handsFree
        interrupt()
        Haptic.light()
        work = Task {
            await exchange(words)
            guard !Task.isCancelled else { return }
            phase = .idle
            if on { startHandsFree() }
        }
    }

    /// A question about a picture or a document of his.
    func send(_ text: String, with attachment: Attachment) {
        let on = handsFree
        interrupt()
        Haptic.light()
        work = Task {
            await examine(text.trimmed, attachment)
            guard !Task.isCancelled else { return }
            phase = .idle
            if on { startHandsFree() }
        }
    }

    private func examine(_ words: String, _ attachment: Attachment) async {
        guard let model else { return }
        var new = Exchange(said: words.isEmpty ? attachment.name == "Picture" ? "What is this?" : "Summarise this document." : words)
        var body: [String: Any]
        let path: String
        switch attachment {
        case .picture(let image):
            new.sent = image
            (phase, path) = (.looking, "/phone/look")
            body = ["kind": "ask", "question": words, "jpeg": VisionTab.jpeg(image, longest: 1280)?.base64EncodedString() ?? ""]
        case .document(let name, let text):
            new.file = name
            (phase, path, doing) = (.thinking, "/phone/document", "Reading \(name)")
            body = ["name": name, "text": text, "question": words]
        }
        defer { doing = nil }
        let id = new.id
        withAnimation(.snappy) { exchanges = exchanges.suffix(40) + [new] }
        do {
            var (reply, failed): (String, Bool)
            if path == "/phone/look" { let r: LookReply = try await model.post(path, body, timeout: 90); (reply, failed) = (r.answer, r.problem != nil) }
            else { let r: Said = try await model.post(path, body, timeout: 150); (reply, failed) = (r.say ?? "", r.ok != true) }
            try Task.checkCancellation()
            if let i = exchanges.firstIndex(where: { $0.id == id }) { withAnimation(.snappy) { (exchanges[i].reply, exchanges[i].state, exchanges[i].at) = (reply, failed ? .failed : .answered, Date()) } }
            Haptic.done(!failed)
            if output != "none" { await aloud(reply, id: id) }
        } catch is CancellationError { } catch {
            if let i = exchanges.firstIndex(where: { $0.id == id }) { (exchanges[i].reply, exchanges[i].state) = (error.localizedDescription, .failed) }
            Haptic.done(false)
        }
    }

    /// Nothing of the last conversation in his mind; it stays in the history, and his memories stay.
    func new() async {
        end()
        exchanges = []
        let _: Said? = try? await model?.post("/phone/session", ["what": "new"])
        Haptic.light()
    }

    /// Going on with an older one: he has it in mind again.
    func goOn(_ session: PastSession) async -> String? {
        end()
        do {
            let r: Said = try await model!.post("/phone/session", ["what": "continue", "id": session.id])
            if r.ok != true { return r.say }
            show(session, now: Wall.date(model?.about?.now) ?? Date())
            return nil
        } catch { return error.localizedDescription }
    }

    private func show(_ session: PastSession, now: Date) {
        restored = true
        exchanges = session.turns.suffix(12).map { turn in
            var e = Exchange(said: turn.said)
            (e.reply, e.state, e.at) = (turn.reply, .answered, Date().addingTimeInterval((Wall.date(turn.at) ?? now).timeIntervalSince(now)))
            return e
        }
    }

    func again(_ exchange: Exchange) {
        exchanges.removeAll { $0.id == exchange.id }
        if let sent = exchange.sent { send(exchange.said, with: .picture(sent)) } else { send(exchange.said) }
    }

    func sayAgain(_ text: String) {
        interrupt()
        work = Task { await aloud(text, id: nil); if !Task.isCancelled { phase = .idle } }
    }

    private func exchange(_ words: String) async {
        guard let model else { return }
        problem = nil
        doing = nil
        defer { doing = nil }
        let new = Exchange(said: words)
        withAnimation(.snappy) { exchanges = exchanges.suffix(40) + [new] } // older ones are in the history
        phase = .thinking
        let server = onServer
        func change(_ edit: (inout Exchange) -> Void) { if let i = exchanges.firstIndex(where: { $0.id == new.id }), exchanges[i].state != .interrupted { edit(&exchanges[i]) } }
        do {
            let answer = try await model.ask(words, aloudOnServer: server) { [weak self] state in
                guard let self, self.phase == .thinking || self.phase == .looking else { return }
                self.phase = state.looking == true && state.live?.isEmpty != false ? .looking : .thinking
                self.doing = state.doing.map { $0.of > 1 ? "\($0.step) of \($0.of): \($0.what)" : $0.what }
            }
            try Task.checkCancellation()
            withAnimation(.snappy) { change { ($0.reply, $0.state, $0.at, $0.pictures, $0.steps) = (answer.reply, answer.failed ? .failed : .answered, Date(), answer.pictures, answer.steps.count > 1 ? answer.steps : []) } }
            Haptic.done(!answer.failed)
            for picture in answer.pictures { Task { await fetch(picture, new.id) } }
            if server { await followServer(new.id) } else if output != "none" { await aloud(answer.reply, id: new.id) }
        } catch is CancellationError { } catch {
            change { ($0.reply, $0.state) = (error.localizedDescription, .failed) }
            Haptic.done(false)
        }
    }

    private func fetch(_ picture: PhoneState.Shown, _ id: UUID) async {
        guard let whole: PhoneState.Shown = try? await model?.post("/phone/picture", ["id": picture.id], timeout: 30), let data = whole.jpeg.flatMap({ Data(base64Encoded: $0) }), let image = UIImage(data: data),
              let i = exchanges.firstIndex(where: { $0.id == id }) else { return }
        withAnimation(.snappy) { exchanges[i].images[picture.id] = image }
    }

    private func aloud(_ text: String, id: UUID?) async {
        guard !text.isEmpty, !Task.isCancelled else { return }
        phase = .speaking
        let render: ((String) async throws -> Data)? = ownVoice && model?.ready == true ? { [weak model] part in
            guard let model else { throw CancellationError() }
            return try await model.postData("/phone/speech", ["text": part], timeout: 30)
        } : nil
        if let i = exchanges.firstIndex(where: { $0.id == id }) { exchanges[i].heardOn = Speaker.route }
        await speaker.say(text, keepMic: handsFree, render: render)
        if let i = exchanges.firstIndex(where: { $0.id == id }) { exchanges[i].heardOn = Speaker.route }
    }

    /// He speaks in the room: this only shows it, and waits for the end so hands-free doesn't hear him.
    private func followServer(_ id: UUID) async {
        phase = .speaking
        var heard = false
        var problem: String?
        for turn in 0..<600 {
            guard !Task.isCancelled, let state: PhoneState = try? await model?.get("/phone/state", timeout: 6) else { return }
            if state.speaking == true { heard = true } else if heard || turn > 12 || state.voiceProblem != nil { problem = state.voiceProblem; break }
            try? await Task.sleep(for: .milliseconds(300))
        }
        guard let i = exchanges.firstIndex(where: { $0.id == id }) else { return }
        exchanges[i].heardOn = heard ? model?.room?.speaker.map { "Server 2, \($0)" } ?? "Server 2" : nil
        if !heard { self.problem = "Server 2 didn't say it out loud\(problem.map { ": \($0)" } ?? ".")" }
    }

    // MARK: around it

    func left() { if busy || handsFree { let was = handsFree; end(was ? "Hands-free ended because the app was left." : nil) } }

    /// What was said in the last half hour is still the same conversation for him, so it's shown again.
    func connected() {
        guard !restored, exchanges.isEmpty else { return }
        restored = true
        Task {
            guard let past: HistoryReply = try? await model?.post("/phone/history", ["query": ""]), let last = past.sessions.first, exchanges.isEmpty, !last.turns.isEmpty,
                  let ended = Wall.date(last.ended), let now = Wall.date(model?.about?.now), now.timeIntervalSince(ended) < 1800 else { return }
            show(last, now: now)
        }
    }

    func clear() { exchanges = []; problem = nil }
}
