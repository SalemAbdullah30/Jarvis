import CryptoKit
import Foundation

/// This phone's pairing with one JARVIS: where he is, and the secret every request is signed with. The names are those of version 0.1.0.
struct PairInfo: Codable, Equatable {
    var host: String
    var port: Int
    var id: String
    var token: String
    var pc: String
    var owner: String
}

enum LinkError: LocalizedError, Equatable {
    /// JARVIS answered no, in his own words.
    case refused(String, Int)
    /// Nothing answered.
    case unreachable(String)
    /// This JARVIS doesn't know what was asked: it's older than the app.
    case tooOld
    /// He doesn't know this phone any more.
    case unpaired
    case badReply

    var errorDescription: String? {
        switch self {
        case .refused(let why, _), .unreachable(let why): return why
        case .tooOld: return "Jarvis on the server is older than this app. Update him, then try again."
        case .unpaired: return "Server 2 doesn't know this iPhone any more. Pair it again in Settings."
        case .badReply: return "Jarvis answered something this app doesn't understand."
        }
    }

    var isNetwork: Bool { if case .unreachable = self { return true } else { return false } }
}

/// Talks to JARVIS on Server 2. After pairing, every request carries this phone's id, the time, a one-off nonce and an HMAC-SHA256 signature made
/// with the secret: the secret itself never crosses the network again, and an old request can't be replayed.
final class JarvisLink: Sendable {
    private let session: URLSession

    init() {
        let config = URLSessionConfiguration.ephemeral
        config.waitsForConnectivity = false
        config.httpCookieStorage = nil
        config.urlCache = nil
        session = URLSession(configuration: config, delegate: NoRedirects(), delegateQueue: nil)
    }

    /// "jarvis", "jarvis:47830", "jarvis.tailnet.ts.net" or "192.168.1.23:47830" as typed; nil when it isn't an address.
    static func parseAddress(_ text: String) -> (host: String, port: Int)? {
        let typed = text.trimmed.replacingOccurrences(of: "http://", with: "").trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-")
        let parts = typed.split(separator: ":", omittingEmptySubsequences: false).map(String.init)
        guard let host = parts.first, !host.isEmpty, host.unicodeScalars.allSatisfy(allowed.contains) else { return nil }
        if parts.count == 1 { return (host, 47830) }
        guard parts.count == 2, let port = Int(parts[1]), (1...65535).contains(port) else { return nil }
        return (host, port)
    }

    func pair(host: String, port: Int, code: String, name: String) async throws -> PairInfo {
        guard let url = URL(string: "http://\(host):\(port)/phone/pair") else { throw LinkError.unreachable("That address doesn't look right.") }
        var request = URLRequest(url: url, timeoutInterval: 10)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["code": code, "name": name])
        let (data, response) = try await send(request)
        let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        guard response.statusCode == 200, let id = object["id"] as? String, let token = object["token"] as? String else {
            throw LinkError.refused(object["error"] as? String ?? "Pairing didn't work (\(response.statusCode)).", response.statusCode)
        }
        return PairInfo(host: host, port: port, id: id, token: token, pc: object["pc"] as? String ?? "Jarvis", owner: object["owner"] as? String ?? "Sir")
    }

    /// HMAC-SHA256(secret, "METHOD\npath\ntime\nnonce\nsha256(body)") in lowercase hex: the same as PhoneAuth.Sign on the server.
    static func sign(token: String, method: String, path: String, time: String, nonce: String, body: Data) -> String {
        let bodyHash = SHA256.hash(data: body).map { String(format: "%02x", $0) }.joined()
        let message = "\(method.uppercased())\n\(path)\n\(time)\n\(nonce)\n\(bodyHash)"
        let mac = HMAC<SHA256>.authenticationCode(for: Data(message.utf8), using: SymmetricKey(data: Data(token.utf8)))
        return Data(mac).map { String(format: "%02x", $0) }.joined()
    }

    /// One signed request: GET without a body, POST with one.
    static func request(_ pairing: PairInfo, _ path: String, body: Data? = nil, timeout: TimeInterval = 15) throws -> URLRequest {
        guard let url = URL(string: "http://\(pairing.host):\(pairing.port)\(path)") else { throw LinkError.unreachable("The server's address isn't right any more. Pair again.") }
        var request = URLRequest(url: url, timeoutInterval: timeout)
        let method = body == nil ? "GET" : "POST"
        request.httpMethod = method
        if let body {
            request.httpBody = body
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        }
        let time = String(Int(Date().timeIntervalSince1970))
        let nonce = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
        request.setValue(pairing.id, forHTTPHeaderField: "X-Jarvis-Phone")
        request.setValue(time, forHTTPHeaderField: "X-Jarvis-Time")
        request.setValue(nonce, forHTTPHeaderField: "X-Jarvis-Nonce")
        request.setValue("video", forHTTPHeaderField: "X-Jarvis-Can") // what this version can show
        request.setValue(sign(token: pairing.token, method: method, path: path, time: time, nonce: nonce, body: body ?? Data()), forHTTPHeaderField: "X-Jarvis-Sign")
        return request
    }

    func call(_ pairing: PairInfo, _ path: String, body: Data? = nil, timeout: TimeInterval = 15) async throws -> Data {
        let (data, response) = try await send(Self.request(pairing, path, body: body, timeout: timeout))
        guard response.statusCode != 200 else { return data }
        let why = ((try? JSONSerialization.jsonObject(with: data)) as? [String: Any])?["error"] as? String
        switch response.statusCode {
        case 401 where why?.contains("unknown phone") == true: throw LinkError.unpaired
        case 404 where why == nil || why == "not found": throw LinkError.tooOld
        default: throw LinkError.refused(why ?? "Jarvis said no (\(response.statusCode)).", response.statusCode)
        }
    }

    private func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        do {
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else { throw LinkError.badReply }
            return (data, http)
        } catch let error as URLError {
            if error.code == .cancelled { throw CancellationError() }
            throw LinkError.unreachable(Self.reason(error, host: request.url?.host() ?? "the server"))
        }
    }

    private static func reason(_ error: URLError, host: String) -> String {
        switch error.code {
        case .notConnectedToInternet: return "This iPhone is offline."
        case .cannotFindHost, .dnsLookupFailed: return "\(host) can't be found. Is Tailscale on, on this iPhone?"
        case .timedOut: return "\(host) didn't answer in time. Is Tailscale on, and is Server 2 running?"
        case .appTransportSecurityRequiresSecureConnection: return "iOS blocks this address. Pair with the server's Tailscale name, like jarvis:47830."
        default: return "\(host) can't be reached. Is Tailscale on, and is Server 2 running?"
        }
    }
}

/// A signed request goes where it was sent, never on to somewhere else.
private final class NoRedirects: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) { completionHandler(nil) }
}
