import CryptoKit
import Foundation

/// This phone's pairing with one PC: where JARVIS is, and the secret every request is signed with.
struct PairInfo: Codable, Equatable {
    var host: String
    var port: Int
    var id: String
    var token: String
    var pc: String
    var owner: String
}

/// What JARVIS on the PC is doing, and the last thing he heard and said.
struct PhoneState: Decodable {
    struct Last: Decodable {
        let heard: String?
        let reply: String?
        let problem: String?
        let at: String?
    }

    let state: String
    let turn: Int
    let owner: String?
    let pc: String?
    let mode: String?
    let gaming: Bool?
    let last: Last
}

enum LinkError: LocalizedError {
    case server(String)
    case network(String)
    case badReply

    var errorDescription: String? {
        switch self {
        case .server(let message), .network(let message): return message
        case .badReply: return "JARVIS answered something this app doesn't understand. Update the app or JARVIS."
        }
    }
}

/// Talks to JARVIS on the PC (the phone link, home Wi-Fi only). After pairing, every request carries this phone's id,
/// the time, a one-off nonce and an HMAC-SHA256 signature made with the secret: the secret itself never crosses the
/// network again, and an old request can't be replayed.
final class JarvisLink {
    private let session: URLSession

    init() {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 8
        config.waitsForConnectivity = false
        session = URLSession(configuration: config)
    }

    /// "192.168.1.23:47830" or "192.168.1.23" (port 47830) as typed; nil when it isn't an address.
    static func parseAddress(_ text: String) -> (host: String, port: Int)? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "http://", with: "")
            .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard !trimmed.isEmpty, !trimmed.contains(" ") else { return nil }
        let parts = trimmed.split(separator: ":", omittingEmptySubsequences: false)
        if parts.count == 2, let port = Int(parts[1]), (1...65535).contains(port), !parts[0].isEmpty {
            return (String(parts[0]), port)
        }
        if parts.count == 1 { return (trimmed, 47830) }
        return nil
    }

    func pair(host: String, port: Int, code: String, name: String) async throws -> PairInfo {
        guard let url = URL(string: "http://\(host):\(port)/phone/pair") else {
            throw LinkError.network("That address doesn't look right. It's like 192.168.1.23:47830.")
        }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["code": code, "name": name])
        let (data, response) = try await send(request)
        let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        guard response.statusCode == 200, let id = object["id"] as? String, let token = object["token"] as? String else {
            throw LinkError.server(object["error"] as? String ?? "Pairing didn't work (\(response.statusCode)).")
        }
        return PairInfo(host: host, port: port, id: id, token: token,
                        pc: object["pc"] as? String ?? "your PC", owner: object["owner"] as? String ?? "Sir")
    }

    func state(_ pairing: PairInfo) async throws -> PhoneState {
        let data = try await signed(pairing, method: "GET", path: "/phone/state", body: nil)
        do {
            return try JSONDecoder().decode(PhoneState.self, from: data)
        } catch {
            throw LinkError.badReply
        }
    }

    /// Asks JARVIS something. Returns the turn count before it, so the answer is the first turn after that number.
    func ask(_ pairing: PairInfo, text: String, pcQuiet: Bool) async throws -> Int {
        let body = try JSONSerialization.data(withJSONObject: ["text": text, "pc_quiet": pcQuiet])
        let data = try await signed(pairing, method: "POST", path: "/phone/ask", body: body)
        guard let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let after = object["after"] as? Int else { throw LinkError.badReply }
        return after
    }

    func stopSpeaking(_ pairing: PairInfo) async {
        _ = try? await signed(pairing, method: "POST", path: "/phone/stop", body: Data("{}".utf8))
    }

    /// HMAC-SHA256(secret, "METHOD\npath\ntime\nnonce\nsha256(body)") in lowercase hex: the same as PhoneAuth.Sign on the PC.
    static func sign(token: String, method: String, path: String, time: String, nonce: String, body: Data) -> String {
        let bodyHash = SHA256.hash(data: body).map { String(format: "%02x", $0) }.joined()
        let message = "\(method.uppercased())\n\(path)\n\(time)\n\(nonce)\n\(bodyHash)"
        let mac = HMAC<SHA256>.authenticationCode(for: Data(message.utf8), using: SymmetricKey(data: Data(token.utf8)))
        return Data(mac).map { String(format: "%02x", $0) }.joined()
    }

    private func signed(_ pairing: PairInfo, method: String, path: String, body: Data?) async throws -> Data {
        guard let url = URL(string: "http://\(pairing.host):\(pairing.port)\(path)") else {
            throw LinkError.network("This PC's address isn't right any more. Pair again.")
        }
        var request = URLRequest(url: url)
        request.httpMethod = method
        let payload = body ?? Data()
        if method == "POST" {
            request.httpBody = payload
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        }
        let time = String(Int(Date().timeIntervalSince1970))
        let nonce = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
        request.setValue(pairing.id, forHTTPHeaderField: "X-Jarvis-Phone")
        request.setValue(time, forHTTPHeaderField: "X-Jarvis-Time")
        request.setValue(nonce, forHTTPHeaderField: "X-Jarvis-Nonce")
        request.setValue(JarvisLink.sign(token: pairing.token, method: method, path: path, time: time, nonce: nonce, body: payload),
                         forHTTPHeaderField: "X-Jarvis-Sign")
        let (data, response) = try await send(request)
        guard response.statusCode == 200 else {
            let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
            let reason = object?["error"] as? String ?? "JARVIS said no (\(response.statusCode))."
            if response.statusCode == 401, reason.contains("pair") {
                throw LinkError.server("This PC doesn't know this phone any more. Pair again.")
            }
            throw LinkError.server(reason)
        }
        return data
    }

    private func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        do {
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else { throw LinkError.badReply }
            return (data, http)
        } catch let error as LinkError {
            throw error
        } catch {
            throw LinkError.network("Can't reach JARVIS on your PC. Is the phone on the same Wi-Fi, and is the phone link on (HUD > Voice & mic > iPhone app)?")
        }
    }
}
