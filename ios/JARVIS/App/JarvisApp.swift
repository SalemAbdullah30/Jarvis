import SwiftUI

@main
struct JarvisApp: App {
    @State private var model = AppModel()
    @State private var lock = AppLock()
    @Environment(\.scenePhase) private var phase

    var body: some Scene {
        WindowGroup {
            RootView()
                .environment(model)
                .environment(model.conversation)
                .environment(lock)
                .preferredColorScheme(.dark)
                .tint(Theme.accent)
                .onChange(of: phase, initial: true) { _, now in
                    switch now {
                    case .active:
                        model.resume()
                        lock.appeared()
                    case .background:
                        model.pause()
                        lock.left()
                    default: break
                    }
                }
        }
    }
}

enum AppTab: String, Hashable { case jarvis, vision, devices, day, settings }

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(AppLock.self) private var lock
    @Environment(\.scenePhase) private var phase

    var body: some View {
        @Bindable var model = model
        ZStack {
            Theme.background.ignoresSafeArea()
            if model.pairing == nil {
                PairView()
            } else {
                TabView(selection: $model.tab) {
                    JarvisTab().tabItem { Label("Jarvis", systemImage: "waveform") }.tag(AppTab.jarvis)
                    VisionTab().tabItem { Label("Vision", systemImage: "eye") }.tag(AppTab.vision)
                    DevicesTab().tabItem { Label("Devices", systemImage: "server.rack") }.tag(AppTab.devices)
                    MyDayTab().tabItem { Label("My Day", systemImage: "calendar") }.tag(AppTab.day)
                    SettingsTab().tabItem { Label("Settings", systemImage: "gearshape") }.tag(AppTab.settings)
                }
            }
            if model.live.isOpen, model.live.full { LiveFull().transition(.opacity) }
            // Also over the app switcher's picture of the app.
            if lock.enabled, lock.locked || phase != .active { LockView() }
        }
    }
}

struct LockView: View {
    @Environment(AppLock.self) private var lock

    var body: some View {
        ZStack {
            Theme.background.ignoresSafeArea()
            VStack(spacing: 28) {
                VoiceRing(mode: .idle, level: 0).frame(width: 112, height: 112)
                if lock.locked {
                    Button("Unlock Jarvis") { lock.unlock() }.buttonStyle(.bordered).controlSize(.large)
                    if let problem = lock.problem {
                        Text(problem).font(.footnote).foregroundStyle(.secondary).multilineTextAlignment(.center).padding(.horizontal, 32)
                    }
                }
            }
        }
    }
}
