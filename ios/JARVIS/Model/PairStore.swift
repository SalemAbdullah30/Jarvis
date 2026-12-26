import Foundation
import Security

/// Keeps the pairing (with its secret) in the iPhone's Keychain, this device only, under the same name as version 0.1.0, so an update keeps it.
/// When re-signing has taken the Keychain away, a file only this app can read, encrypted by iOS and left out of backups, stands in; Settings says so.
enum PairStore {
    private static let service = "JARVIS.pairing"
    private static let account = "pc"
    private static let oldKey = "jarvis.pairing"
    private static var file: URL { URL.applicationSupportDirectory.appending(path: "pairing") }

    static private(set) var inKeychain = true

    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: account]
    }

    static func load() -> PairInfo? {
        var ask = query
        ask[kSecReturnData as String] = true
        ask[kSecMatchLimit as String] = kSecMatchLimitOne
        var item: CFTypeRef?
        if SecItemCopyMatching(ask as CFDictionary, &item) == errSecSuccess, let data = item as? Data {
            return try? JSONDecoder().decode(PairInfo.self, from: data)
        }
        // 0.1.0 put it in the app's settings when the Keychain refused: moved to where it belongs.
        if let data = UserDefaults.standard.data(forKey: oldKey), let old = try? JSONDecoder().decode(PairInfo.self, from: data) {
            save(old)
            return old
        }
        guard let data = try? Data(contentsOf: file) else { return nil }
        inKeychain = false
        return try? JSONDecoder().decode(PairInfo.self, from: data)
    }

    @discardableResult
    static func save(_ pairing: PairInfo) -> Bool {
        guard let data = try? JSONEncoder().encode(pairing) else { return false }
        clear()
        var add = query
        add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        add[kSecValueData as String] = data
        inKeychain = SecItemAdd(add as CFDictionary, nil) == errSecSuccess
        if inKeychain { return true }
        do {
            try FileManager.default.createDirectory(at: .applicationSupportDirectory, withIntermediateDirectories: true)
            try data.write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
            var url = file
            var values = URLResourceValues()
            values.isExcludedFromBackup = true
            try url.setResourceValues(values)
            return true
        } catch { return false }
    }

    static func clear() {
        SecItemDelete(query as CFDictionary)
        UserDefaults.standard.removeObject(forKey: oldKey)
        try? FileManager.default.removeItem(at: file)
    }
}
