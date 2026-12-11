import SwiftUI

@main
struct JarvisPhoneApp: App {
    @StateObject private var assistant = Assistant()

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(assistant)
                .environmentObject(assistant.listener)
                .preferredColorScheme(.dark)
        }
    }
}

/// JARVIS's own colours, the same as the HUD on the PC.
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

struct RootView: View {
    @EnvironmentObject var assistant: Assistant

    var body: some View {
        ZStack {
            Palette.background.ignoresSafeArea()
            if assistant.pairing == nil {
                PairView()
            } else {
                TalkView()
            }
        }
        .foregroundColor(Palette.text)
    }
}
