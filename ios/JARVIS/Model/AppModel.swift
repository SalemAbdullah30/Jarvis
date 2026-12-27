import Network
import Observation
import SwiftUI
import UIKit

/// The pairing and the connection to Server 2. Everything else in the app asks through here.
@MainActor @Observable
final class AppModel {
    enum Status: Equatable { case connecting, online, offline(String) }

    private(set) var pairing: PairInfo? = PairStore.load()
    private(set) var status: Status = .connecting
    private(set) var about: About?
    private(set) var serverTooOld = false
    private(set) var phone: PhoneState?
    /// Server 2's microphone and speakers, when it can tell (nil for an older one).
    var room: Room?
    /// Goes up each time the connection comes back, so an open screen loads again by itself.
    private(set) var connections = 0
    var tab: AppTab = .jarvis
    /// Where a notification, a quick action or a shortcut leads; the screen it's for takes it.
    var route: String?
    /// The computer his orders are for, as Server 2 last said.
    var computer: String?
    static let shared = AppModel()

    let conversation = Conversation()
    let live = LiveVideo()
    @ObservationIgnored private let link = JarvisLink()
    @ObservationIgnored private var poller: Task<Void, Never>?
    @ObservationIgnored private let path = NWPathMonitor()
    @ObservationIgnored private var aboutAt = Date.distantPast
    @ObservationIgnored private var active = false

    init() {
        conversation.model = self
        Notifier.shared.model = self
        live.model = self
        path.pathUpdateHandler = { [weak self] path in
            guard path.status == .satisfied else { return }
            Task { @MainActor in self?.reconnect() } // another Wi-Fi, mobile data, Tailscale turned on: tried at once
        }
        path.start(queue: .main)
    }

    var isOnline: Bool { status == .online }
    var offlineReason: String? { if case .offline(let why) = status { return why } else { return nil } }
    /// The new screens can be filled.
    var ready: Bool { about != nil && !serverTooOld }

    // MARK: pairing

    func pair(address: String, code: String) async -> String? {
        guard let (host, port) = JarvisLink.parseAddress(address) else { return "Type the server's name, like jarvis or jarvis:47830." }
        let digits = code.filter(\.isNumber)
        guard digits.count == 6 else { return "The code is the 6 numbers the server shows." }
        do {
            let new = try await link.pair(host: host, port: port, code: digits, name: UIDevice.current.name)
            guard PairStore.save(new) else { return "This iPhone couldn't keep the pairing safely, so it wasn't used. Restart the app and try again." }
            pairing = new
            begin()
            return nil
        } catch { return error.localizedDescription }
    }

    func forget() {
        conversation.end()
        live.close()
        poller?.cancel()
        PairStore.clear()
        (pairing, about, phone, room, serverTooOld, status) = (nil, nil, nil, nil, false, .connecting)
        conversation.clear()
        tab = .jarvis
    }

    // MARK: the connection

    func resume() { active = true; if pairing != nil { begin(); live.resume() } }
    func pause() { active = false; poller?.cancel(); poller = nil; conversation.left(); live.suspend() }
    func reconnect() { if active, pairing != nil, !isOnline { begin() } }

    private func begin() {
        poller?.cancel()
        aboutAt = .distantPast
        poller = Task { [weak self] in
            var misses = 0
            while !Task.isCancelled {
                guard let self else { return }
                let fine = await self.refresh()
                if Task.isCancelled { return }
                misses = fine ? 0 : misses + 1
                // Straight away at first, then less and less often: 1, 2, 4, 8, at most 15 seconds.
                try? await Task.sleep(for: .seconds(fine ? 4 : min(15, pow(2, Double(misses - 1)))))
            }
        }
    }

    private func refresh() async -> Bool {
        guard let pairing else { return false }
        do {
            let now: PhoneState = try decode(await link.call(pairing, "/phone/state", timeout: 8))
            phone = now
            live.offer(now.video)
            if Date().timeIntervalSince(aboutAt) > 30 {
                do {
                    about = try decode(await link.call(pairing, "/phone/about", timeout: 8))
                    serverTooOld = false
                    if about?.private == true { room = (try? decode(await link.call(pairing, "/phone/audio", timeout: 10))) ?? room }
                } catch LinkError.tooOld { (about, serverTooOld) = (nil, true) }
                aboutAt = Date()
            }
            if status != .online {
                withAnimation { status = .online }
                connections += 1
                conversation.connected()
                listen()
                Task { await Notifier.shared.plan(); let now: ComputersReply? = try? await self.get("/phone/computers"); self.computer = now?.activeName }
            }
            return true
        } catch is CancellationError {
            return false
        } catch {
            withAnimation { status = .offline(error.localizedDescription) }
            return false
        }
    }

    // MARK: getting around

    /// "talk", "cameras", "servers", "notices", "email", "calendar", "day", "automations" or "device/…".
    func open(_ link: String) {
        switch link {
        case "talk": tab = .jarvis; route = "talk"; if isOnline { listen() }
        case "cameras": tab = .vision
        case "automations": tab = .settings
        case let l where l == "servers" || l.hasPrefix("device/"): tab = .devices
        default: tab = .day; route = link
        }
    }

    private func listen() { guard route == "talk" else { return }; route = nil; if !conversation.busy { conversation.startHandsFree() } }

    /// Something to say to him from another screen: it's asked, and seen, in the conversation.
    func tell(_ words: String) { tab = .jarvis; conversation.send(words) }

    // MARK: asking

    private func decode<T: Decodable>(_ data: Data) throws -> T {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        do { return try decoder.decode(T.self, from: data) } catch { throw LinkError.badReply }
    }

    func get<T: Decodable>(_ path: String, timeout: TimeInterval = 20) async throws -> T {
        guard let pairing else { throw LinkError.unpaired }
        return try decode(await link.call(pairing, path, timeout: timeout))
    }

    func post<T: Decodable>(_ path: String, _ body: [String: Any], timeout: TimeInterval = 20) async throws -> T {
        try decode(await postData(path, body, timeout: timeout))
    }

    func postData(_ path: String, _ body: [String: Any], timeout: TimeInterval = 20) async throws -> Data {
        guard let pairing else { throw LinkError.unpaired }
        return try await link.call(pairing, path, body: try JSONSerialization.data(withJSONObject: body), timeout: timeout)
    }

    func request(_ path: String, _ body: [String: Any], timeout: TimeInterval) throws -> URLRequest {
        guard let pairing else { throw LinkError.unpaired }
        return try JarvisLink.request(pairing, path, body: try JSONSerialization.data(withJSONObject: body), timeout: timeout)
    }

    struct Answer { let reply: String; let failed: Bool; var pictures: [PhoneState.Shown] = []; var steps: [PhoneState.Step] = [] }
    private struct Asked: Decodable { let after: Int }

    /// A request in words, and his answer to exactly that one. A connection that breaks off while he works is waited out: the server keeps the answer.
    func ask(_ text: String, aloudOnServer: Bool, progress: (@MainActor (PhoneState) -> Void)? = nil) async throws -> Answer {
        let asked: Asked = try await post("/phone/ask", ["text": text, "pc_quiet": !aloudOnServer, "pictures": about?.pictures == true], timeout: 12)
        let limit = Date().addingTimeInterval(180)
        while Date() < limit {
            try await Task.sleep(for: .milliseconds(350))
            let now: PhoneState
            do { now = try await get("/phone/state", timeout: 8) } catch let error as LinkError where error.isNetwork { try await Task.sleep(for: .seconds(1)); continue }
            progress?(now)
            live.offer(now.video)
            if now.turn > asked.after { return Answer(reply: now.last.problem ?? now.last.reply ?? "Done.", failed: now.last.problem != nil, pictures: now.last.pictures ?? [], steps: now.last.steps ?? []) }
            if now.turn < asked.after, now.state == "ready" { throw LinkError.refused("Server 2 restarted before he answered. Ask again.", 0) }
        }
        throw LinkError.refused("He's still working on it. The answer will be in the history.", 0)
    }

    func stopServer() async { let _: Empty? = try? await post("/phone/stop", [:], timeout: 5) }
}
