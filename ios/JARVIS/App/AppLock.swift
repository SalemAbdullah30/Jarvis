import LocalAuthentication
import Observation
import Foundation

/// Optional: Face ID (or the passcode) before anything is shown, again each time the app has been left.
@MainActor @Observable
final class AppLock {
    private(set) var enabled = UserDefaults.standard.bool(forKey: "lock")
    private(set) var locked = UserDefaults.standard.bool(forKey: "lock")
    private(set) var problem: String?
    private var asking = false

    var kind: String {
        let context = LAContext()
        _ = context.canEvaluatePolicy(.deviceOwnerAuthentication, error: nil)
        switch context.biometryType {
        case .faceID: return "Face ID"
        case .touchID: return "Touch ID"
        default: return "passcode"
        }
    }

    func left() { if enabled { locked = true } }
    func appeared() { if enabled, locked { unlock() } }

    func unlock() {
        Task { if await check("Open Jarvis") { locked = false } }
    }

    /// Turning it on or off both need the owner.
    func set(_ on: Bool) async {
        guard on != enabled, await check(on ? "Lock Jarvis with \(kind)" : "Turn off the lock") else { return }
        enabled = on
        locked = false
        UserDefaults.standard.set(on, forKey: "lock")
    }

    private func check(_ reason: String) async -> Bool {
        guard !asking else { return false }
        asking = true
        defer { asking = false }
        let context = LAContext()
        var error: NSError?
        guard context.canEvaluatePolicy(.deviceOwnerAuthentication, error: &error) else {
            problem = "This iPhone has no passcode or Face ID set up."
            return false
        }
        do {
            problem = nil
            return try await context.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: reason)
        } catch {
            problem = "That didn't work. Try again."
            return false
        }
    }
}
