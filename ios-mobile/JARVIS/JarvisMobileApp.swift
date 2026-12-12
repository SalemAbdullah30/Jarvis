import JarvisMobileCore
import SwiftUI

@main
struct JarvisMobileApp: App {
    @StateObject private var assistant = Assistant.shared

    var body: some Scene {
        WindowGroup {
            MainView()
                .environmentObject(assistant)
                .environmentObject(assistant.listener)
                .preferredColorScheme(.dark)
                .onOpenURL { url in assistant.handleLink(url) }
        }
    }
}

/// JARVIS's colours, the same as the HUD on the PC.
enum Palette {
    static let background = Color(red: 7 / 255, green: 9 / 255, blue: 12 / 255)
    static let card = Color(red: 14 / 255, green: 18 / 255, blue: 23 / 255)
    static let line = Color(red: 26 / 255, green: 34 / 255, blue: 43 / 255)
    static let text = Color(red: 221 / 255, green: 230 / 255, blue: 238 / 255)
    static let dim = Color(red: 138 / 255, green: 151 / 255, blue: 166 / 255)
    static let cyan = Color(red: 127 / 255, green: 219 / 255, blue: 255 / 255)
    static let cyanHigh = Color(red: 181 / 255, green: 236 / 255, blue: 255 / 255)
    static let mint = Color(red: 91 / 255, green: 227 / 255, blue: 168 / 255)
    static let coral = Color(red: 255 / 255, green: 138 / 255, blue: 115 / 255)
    static let amber = Color(red: 255 / 255, green: 210 / 255, blue: 122 / 255)
}

/// What the owner set in JARVIS's settings.
enum Settings {
    static var speak: Bool { UserDefaults.standard.object(forKey: "speak") as? Bool ?? true }

    /// Added in front of numbers saved without a country code, for WhatsApp.
    static var countryCode: String {
        let saved = UserDefaults.standard.string(forKey: "countryCode") ?? ""
        return saved.isEmpty ? defaultCountryCode : saved
    }

    static var defaultCountryCode: String {
        PhoneNumbers.countryCode(region: Locale.current.region?.identifier)
    }

    /// "Name = link" per line.
    static var customApps: String { UserDefaults.standard.string(forKey: "customApps") ?? "" }
}
