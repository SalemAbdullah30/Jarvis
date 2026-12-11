import Foundation
import Security

/// Keeps the pairing (with its secret) in the iPhone's Keychain, this device only. If the Keychain isn't available
/// (some re-signing tools change the app's keychain access), it falls back to the app's own storage.
enum PairStore {
    private static let service = "JARVIS.pairing"
    private static let account = "pc"
    private static let fallbackKey = "jarvis.pairing"

    static func load() -> PairInfo? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        if SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess, let data = item as? Data {
            return try? JSONDecoder().decode(PairInfo.self, from: data)
        }
        if let data = UserDefaults.standard.data(forKey: fallbackKey) {
            return try? JSONDecoder().decode(PairInfo.self, from: data)
        }
        return nil
    }

    static func save(_ pairing: PairInfo) {
        guard let data = try? JSONEncoder().encode(pairing) else { return }
        clear()
        let add: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
            kSecValueData as String: data,
        ]
        if SecItemAdd(add as CFDictionary, nil) != errSecSuccess {
            UserDefaults.standard.set(data, forKey: fallbackKey)
        }
    }

    static func clear() {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        SecItemDelete(query as CFDictionary)
        UserDefaults.standard.removeObject(forKey: fallbackKey)
    }
}
