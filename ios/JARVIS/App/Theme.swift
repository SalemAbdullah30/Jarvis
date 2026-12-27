import SwiftUI
import UIKit

/// Black and graphite, with one restrained accent. Colour never says something alone: there's always a word or symbol with it.
enum Theme {
    static let background = Color.black
    static let surface = Color(red: 0.075, green: 0.082, blue: 0.09)
    static let raised = Color(red: 0.125, green: 0.135, blue: 0.148)
    static let line = Color.white.opacity(0.09)
    /// The one colour he can choose.
    static let accents: [(id: String, name: String, color: Color)] = [("ice", "Ice blue", Color(red: 0.498, green: 0.859, blue: 1)), ("mint", "Mint", Color(red: 0.55, green: 0.93, blue: 0.78)), ("amber", "Amber", Color(red: 1, green: 0.8, blue: 0.5)), ("white", "White", Color(white: 0.92))]
    static var accent: Color { let id = UserDefaults.standard.string(forKey: "accent") ?? "ice"; return accents.first { $0.id == id }?.color ?? accents[0].color }
    static let good = Color(red: 0.36, green: 0.84, blue: 0.62)
    static let warn = Color(red: 0.98, green: 0.78, blue: 0.42)
    static let bad = Color(red: 1, green: 0.5, blue: 0.44)
}

enum Haptic {
    static func tap() { UIImpactFeedbackGenerator(style: .medium).impactOccurred() }
    static func light() { UIImpactFeedbackGenerator(style: .light).impactOccurred() }
    static func done(_ ok: Bool) { UINotificationFeedbackGenerator().notificationOccurred(ok ? .success : .error) }
}

extension View {
    /// A native grouped list on this app's black.
    func jarvisList() -> some View {
        listStyle(.insetGrouped).scrollContentBackground(.hidden).background(Theme.background)
    }

    func row() -> some View { listRowBackground(Theme.surface) }
}

extension String {
    var isArabic: Bool { unicodeScalars.contains { (0x0600...0x06FF).contains($0.value) } }
    var trimmed: String { trimmingCharacters(in: .whitespacesAndNewlines) }
}

struct StatusDot: View {
    var color: Color
    var body: some View { Circle().fill(color).frame(width: 8, height: 8).accessibilityHidden(true) }
}

/// Something couldn't be loaded: why, and a way to try again.
struct ProblemRow: View {
    var text: String
    var retry: (() -> Void)?

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Label(text, systemImage: "exclamationmark.triangle").font(.subheadline).foregroundStyle(Theme.warn)
            if let retry { Button("Try again", action: retry).font(.subheadline).buttonStyle(.borderless) }
        }
        .padding(.vertical, 2)
    }
}

/// Instead of a screen that Server 2 can't fill yet.
struct Unavailable: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if model.serverTooOld {
            ContentUnavailableView("Update Jarvis on Server 2", systemImage: "arrow.down.circle",
                                   description: Text("Conversation works. This screen needs the server version that comes with this app."))
        } else if let why = model.offlineReason {
            ContentUnavailableView {
                Label("Can't reach Server 2", systemImage: "wifi.slash")
            } description: { Text(why) } actions: {
                Button("Try again") { model.reconnect() }.buttonStyle(.bordered)
            }
        }
    }
}
