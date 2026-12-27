import AVFoundation
import Observation
import UIKit

/// What comes down the line (LiveVideo.cs on the server): a head of 13 bytes (what, length, when it was taken), then that many bytes.
struct VideoPacket: Equatable {
    /// 0: JSON about the picture. 1: a picture that stands on its own. 2: a change to the one before.
    var kind: UInt8
    var body: Data

    /// Takes packets off the front of what has arrived; half a packet stays for the next time.
    static func take(from buffer: inout Data) throws -> [VideoPacket] {
        var all: [VideoPacket] = []
        while buffer.count >= 13 {
            let head = [UInt8](buffer.prefix(5))
            let length = head[1...4].reduce(0) { $0 << 8 | Int($1) }
            guard head[0] <= 2, length <= 8_000_000 else { throw LinkError.badReply }
            guard buffer.count >= 13 + length else { break }
            let start = buffer.startIndex + 13
            all.append(VideoPacket(kind: head[0], body: Data(buffer[start..<start + length])))
            buffer = Data(buffer.dropFirst(13 + length))
        }
        return all
    }
}

/// H.264 as the server sends it ("Annex B": each part after 00 00 01) into what iOS shows.
struct VideoUnpacker {
    private(set) var format: CMVideoFormatDescription?

    static func parts(_ data: Data) -> [Data] {
        let b = [UInt8](data)
        var starts: [(code: Int, body: Int)] = []
        var i = 0
        while i + 2 < b.count {
            if b[i + 2] > 1 { i += 3 } else if b[i] == 0, b[i + 1] == 0, b[i + 2] == 1 { starts.append((i, i + 3)); i += 3 } else { i += 1 }
        }
        return starts.indices.compactMap { n in
            var end = n + 1 < starts.count ? starts[n + 1].code : b.count
            while end > starts[n].body, b[end - 1] == 0 { end -= 1 } // a longer start code's first zero
            return end > starts[n].body ? Data(b[starts[n].body..<end]) : nil
        }
    }

    /// Nil until a picture that stands on its own has said what the format is.
    mutating func sample(_ data: Data) -> CMSampleBuffer? {
        var (sps, pps, picture): (Data?, Data?, Data) = (nil, nil, Data())
        for part in Self.parts(data) {
            switch part[part.startIndex] & 31 {
            case 7: sps = part
            case 8: pps = part
            case 1, 5: withUnsafeBytes(of: UInt32(part.count).bigEndian) { picture.append(contentsOf: $0) }; picture.append(part)
            default: break
            }
        }
        if let sps = sps.map([UInt8].init), let pps = pps.map([UInt8].init) {
            sps.withUnsafeBufferPointer { s in
                pps.withUnsafeBufferPointer { p in
                    var new: CMVideoFormatDescription?
                    if CMVideoFormatDescriptionCreateFromH264ParameterSets(allocator: nil, parameterSetCount: 2, parameterSetPointers: [s.baseAddress!, p.baseAddress!], parameterSetSizes: [s.count, p.count], nalUnitHeaderLength: 4, formatDescriptionOut: &new) == noErr { format = new }
                }
            }
        }
        guard let format, !picture.isEmpty else { return nil }
        var block: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: picture.count, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: picture.count, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &block) == noErr, let block,
              picture.withUnsafeBytes({ CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: block, offsetIntoDestination: 0, dataLength: picture.count) }) == noErr else { return nil }
        var sample: CMSampleBuffer?
        var size = picture.count
        guard CMSampleBufferCreateReady(allocator: nil, dataBuffer: block, formatDescription: format, sampleCount: 1, sampleTimingEntryCount: 0, sampleTimingArray: nil, sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &sample) == noErr, let sample else { return nil }
        // Shown as soon as it's decoded: this is now, not a film with a clock.
        if let notes = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true), CFArrayGetCount(notes) > 0 {
            let first = unsafeBitCast(CFArrayGetValueAtIndex(notes, 0), to: CFMutableDictionary.self)
            CFDictionarySetValue(first, Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(), Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
        }
        return sample
    }
}

/// One connection carrying one live view. Works on its own queue, so a busy screen doesn't hold the pictures up.
private final class VideoConnection: NSObject, URLSessionDataDelegate, @unchecked Sendable {
    struct Word: Decodable { let camera: String?; let role: String?; let name: String?; let full: Bool?; let problem: String?; let closed: Bool? }
    enum Event: Sendable { case word(String?, String?, String?, Bool?, String?, Bool), picture, ended(LinkError?) }

    private let renderer: AVSampleBufferVideoRenderer
    private let tell: @Sendable (Event) -> Void
    private var session: URLSession?
    private var buffer = Data()
    private var unpacker = VideoUnpacker()
    private var status = 0
    private var shown = false
    private var needsWhole = true

    init(_ request: URLRequest, renderer: AVSampleBufferVideoRenderer, tell: @escaping @Sendable (Event) -> Void) {
        (self.renderer, self.tell) = (renderer, tell)
        super.init()
        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.httpCookieStorage = nil
        config.networkServiceType = .video
        let queue = OperationQueue()
        queue.maxConcurrentOperationCount = 1
        queue.qualityOfService = .userInteractive
        session = URLSession(configuration: config, delegate: self, delegateQueue: queue)
        session?.dataTask(with: request).resume()
    }

    func cancel() { session?.invalidateAndCancel() }

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) { completionHandler(nil) }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse, completionHandler: @escaping (URLSession.ResponseDisposition) -> Void) {
        status = (response as? HTTPURLResponse)?.statusCode ?? 0
        completionHandler(.allow)
    }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        buffer.append(data)
        guard status == 200 else { return }
        do {
            for packet in try VideoPacket.take(from: &buffer) {
                if packet.kind == 0 {
                    if let w = try? JSONDecoder().decode(Word.self, from: packet.body) { tell(.word(w.camera, w.role, w.name, w.full, w.problem, w.closed == true)) }
                    if packet.body.range(of: Data("\"camera\"".utf8)) != nil { (needsWhole, shown) = (true, false) }
                    continue
                }
                if renderer.status == .failed { renderer.flush(); needsWhole = true }
                if needsWhole, packet.kind != 1 { continue }
                guard let sample = unpacker.sample(packet.body) else { needsWhole = true; continue }
                needsWhole = false
                renderer.enqueue(sample)
                if !shown { shown = true; tell(.picture) }
            }
        } catch { tell(.ended(.badReply)); cancel() }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        session.finishTasksAndInvalidate()
        if (error as? URLError)?.code == .cancelled { return }
        let why = ((try? JSONSerialization.jsonObject(with: buffer)) as? [String: Any])?["error"] as? String
        tell(.ended(status == 200 || status == 0 ? nil : status == 404 && why == "not found" ? .tooOld : .refused(why ?? "Jarvis said no (\(status)).", status)))
    }
}

/// A camera on Server 2, live, until he closes it or tells Jarvis to stop. Nothing of it is kept on the phone.
@MainActor @Observable
final class LiveVideo {
    enum State: Equatable { case connecting, live, waiting(String), failed(String) }

    /// The camera that's open: "here:desk". Nil: closed.
    private(set) var camera: String?
    private(set) var role = ""
    private(set) var name = ""
    private(set) var state = State.connecting
    private(set) var cameras: [Camera] = []
    var full = false

    let layer = AVSampleBufferDisplayLayer()
    @ObservationIgnored weak var model: AppModel?
    @ObservationIgnored private var line: VideoConnection?
    @ObservationIgnored private var round = 0
    @ObservationIgnored private var misses = 0
    @ObservationIgnored private var again: Task<Void, Never>?
    @ObservationIgnored private var offered = 0.0

    init() { layer.videoGravity = .resizeAspect }

    var isOpen: Bool { camera != nil }
    var title: String { role == "desk" ? "Your desk" : role == "user" ? "You" : name }
    var others: [Camera] { cameras.filter { $0.connected && $0.place.isEmpty && $0.id != camera } }

    /// He asked for it, here or in the room; the server says so in its answers, once for each n.
    func offer(_ new: PhoneState.Video?) {
        guard let new, new.n > offered else { return }
        offered = new.n
        open(new.camera, role: new.role, name: new.name)
    }

    func open(_ camera: String, role: String, name: String) {
        if !isOpen { model?.tab = .jarvis }
        (self.camera, self.role, self.name, misses) = (camera, role, name, 0)
        UIApplication.shared.isIdleTimerDisabled = true
        connect()
        Task { if let all: CamerasReply = try? await model?.get("/phone/cameras") { cameras = all.cameras } }
    }

    func open(_ camera: Camera) { open(camera.id, role: camera.role, name: camera.name) }

    func close() {
        hangUp()
        (camera, full) = (nil, false)
        layer.sampleBufferRenderer.flush(removingDisplayedImage: true, completionHandler: nil)
        UIApplication.shared.isIdleTimerDisabled = model?.conversation.handsFree == true
    }

    func retry() { misses = 0; connect() }
    /// The app left the screen: the camera goes off. Back again, it goes on where it was.
    func suspend() { hangUp() }
    func resume() { if isOpen { retry() } }

    private func hangUp() { round += 1; again?.cancel(); line?.cancel(); line = nil }

    private func connect() {
        hangUp()
        guard let camera, let model else { return }
        state = .connecting
        let mine = round
        do {
            line = VideoConnection(try model.request("/phone/video", ["camera": camera], timeout: 10), renderer: layer.sampleBufferRenderer) { [weak self] event in
                Task { @MainActor in guard let self, self.round == mine else { return }; self.heard(event) }
            }
        } catch { state = .failed(error.localizedDescription) }
    }

    private func heard(_ event: VideoConnection.Event) {
        switch event {
        case .word(let camera, let role, let name, let full, let problem, let closed):
            if closed { close(); return }
            if let problem { state = .waiting(problem) }
            if let camera { if camera != self.camera { state = .connecting }; (self.camera, self.role, self.name) = (camera, role ?? "", name ?? "") }
            if let full { self.full = full }
        case .picture: (state, misses) = (.live, 0)
        case .ended(.some(let why)) where !why.isNetwork: line = nil; state = .failed(why.localizedDescription)
        case .ended:
            line = nil
            misses += 1
            state = .waiting("The connection was lost. Trying again.")
            let mine = round
            again = Task { try? await Task.sleep(for: .seconds(min(8, Double(misses)))); if !Task.isCancelled, round == mine { connect() } }
        }
    }
}
