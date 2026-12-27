import BackgroundTasks
import Observation
import UIKit
import UserNotifications

/// Notifications of this app. Two kinds work with any signature: reminders and deadlines, which iOS itself rings at their time, and what Server 2 has to say while
/// the app is open or when iOS lets it look in the background, which iOS decides. Apple's own push needs a signature that allows it and a key on Server 2;
/// whether it works is asked of iOS, never assumed.
@MainActor @Observable
final class Notifier: NSObject, UNUserNotificationCenterDelegate {
    enum Push: Equatable { case unknown, asking, working, refused(String) }
    static let shared = Notifier()
    static let task = "com.salemabdullah.jarvis.refresh"

    private(set) var allowed = false
    private(set) var push = Push.unknown
    var reminders = UserDefaults.standard.object(forKey: "localReminders") as? Bool ?? true { didSet { UserDefaults.standard.set(reminders, forKey: "localReminders") } }
    var deadlines = UserDefaults.standard.object(forKey: "localDeadlines") as? Bool ?? true { didSet { UserDefaults.standard.set(deadlines, forKey: "localDeadlines") } }
    var checks = UserDefaults.standard.object(forKey: "backgroundChecks") as? Bool ?? true { didSet { UserDefaults.standard.set(checks, forKey: "backgroundChecks") } }
    @ObservationIgnored weak var model: AppModel?
    @ObservationIgnored private var planned = Date.distantPast

    private var center: UNUserNotificationCenter { .current() }

    func start() {
        center.delegate = self
        Task { await look() }
    }

    private func look() async {
        let status = await center.notificationSettings().authorizationStatus
        allowed = status == .authorized || status == .provisional
        if allowed, push == .unknown { push = .asking; UIApplication.shared.registerForRemoteNotifications() }
    }

    func allow() async {
        _ = try? await center.requestAuthorization(options: [.alert, .sound, .badge])
        push = .unknown
        await look()
        planned = .distantPast
        await plan()
    }

    // MARK: Apple's push

    func registered(_ token: Data) {
        push = .working
        let hex = token.map { String(format: "%02x", $0) }.joined()
        Task {
            let body: [String: Any] = ["token": hex, "topic": Bundle.main.bundleIdentifier ?? "", "sandbox": Self.sandbox]
            let _: Said? = try? await model?.post("/phone/push", body)
        }
    }

    func failed(_ error: Error) { push = .refused(error.localizedDescription) }

    /// A development signature gets its notifications from Apple's test service.
    private static var sandbox: Bool {
        guard let url = Bundle.main.url(forResource: "embedded", withExtension: "mobileprovision"), let data = try? Data(contentsOf: url), let text = String(data: data, encoding: .isoLatin1),
              let key = text.range(of: "<key>aps-environment</key>") else { return false }
        return text[key.upperBound...].prefix(60).contains("development")
    }

    // MARK: what iOS rings by itself

    /// Reminders of the next week and deadlines, at the moment they're due: also when the app is closed and the server can't be reached then.
    func plan(force: Bool = false) async {
        guard allowed, let model, force || Date().timeIntervalSince(planned) > 300 else { return }
        var some: [(id: String, title: String, body: String, at: Date, group: String)] = []
        if reminders {
            guard let agenda: AgendaReply = try? await model.post("/phone/day", ["part": "agenda"]), let now = Wall.date(agenda.now) else { return }
            for item in agenda.reminders where item.kind == "remind" {
                if let due = Wall.date(item.due) { some.append(("jarvis.r.\(item.id)", "Reminder", item.text, Date().addingTimeInterval(due.timeIntervalSince(now)), "reminders")) }
            }
        }
        if deadlines {
            guard let days: CalendarReply = try? await model.post("/phone/calendar", ["from": String((model.about?.now ?? Wall.write(Date())).prefix(10)), "days": 21], timeout: 30), let now = Wall.date(days.now) else { return }
            for work in days.items where work.kind == "assignment" {
                guard var due = Wall.date(work.start) else { continue }
                if work.allDay { due = due.addingTimeInterval(20 * 3600) }
                for (hours, words) in [(24.0, "Due in a day"), (2.0, "Due in two hours")] {
                    some.append(("jarvis.d.\(work.id).\(Int(hours))", work.title, "\(words). \(work.calendarName)", Date().addingTimeInterval(due.timeIntervalSince(now) - hours * 3600), "deadlines"))
                }
            }
        }
        planned = Date()
        let old = await center.pendingNotificationRequests().map(\.identifier).filter { $0.hasPrefix("jarvis.r.") || $0.hasPrefix("jarvis.d.") }
        center.removePendingNotificationRequests(withIdentifiers: old)
        // iOS keeps 64 at most.
        for one in some.filter({ $0.at > Date().addingTimeInterval(2) }).sorted(by: { $0.at < $1.at }).prefix(60) {
            let content = Self.content(one.title, one.body, one.group, one.group == "reminders" ? "day" : "calendar")
            try? await center.add(UNNotificationRequest(identifier: one.id, content: content, trigger: UNTimeIntervalNotificationTrigger(timeInterval: one.at.timeIntervalSinceNow, repeats: false)))
        }
    }

    private static func content(_ title: String, _ body: String, _ group: String, _ link: String) -> UNMutableNotificationContent {
        let c = UNMutableNotificationContent()
        (c.title, c.body, c.sound, c.threadIdentifier, c.userInfo) = (title, body, .default, group, ["link": link])
        return c
    }

    // MARK: looking in the background, when iOS allows it

    func schedule() {
        guard checks, model?.pairing != nil else { return }
        let request = BGAppRefreshTaskRequest(identifier: Self.task)
        request.earliestBeginDate = Date().addingTimeInterval(15 * 60)
        try? BGTaskScheduler.shared.submit(request)
    }

    func refreshed() async {
        schedule()
        guard allowed, checks, push != .working, let model, let now: NoticesReply = try? await model.get("/phone/notices", timeout: 12) else { return }
        var shown = Set(UserDefaults.standard.stringArray(forKey: "shownNotices") ?? [])
        // Reminders and deadlines were rung by iOS at their time.
        for one in now.items.prefix(20) where !one.read && !shown.contains(one.id) && !(one.group == "reminders" && reminders) && !(one.group == "deadlines" && deadlines) && !now.inAppOnly.contains(one.group) && recent(one.made, now.now) {
            shown.insert(one.id)
            try? await center.add(UNNotificationRequest(identifier: "jarvis.n.\(one.id)", content: Self.content(one.title, one.body, one.group, one.link), trigger: nil))
        }
        UserDefaults.standard.set(Array(shown.suffix(200)), forKey: "shownNotices")
        await plan(force: true)
    }

    private func recent(_ made: String, _ now: String) -> Bool { guard let a = Wall.date(made), let b = Wall.date(now) else { return false }; return b.timeIntervalSince(a) < 6 * 3600 }

    func badge(_ n: Int) { if allowed { center.setBadgeCount(n) } }

    // MARK: shown while the app is open, and tapped

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification) async -> UNNotificationPresentationOptions { [.banner, .sound, .list] }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        let info = response.notification.request.content.userInfo
        let link = info["link"] as? String ?? "notices"
        await MainActor.run { AppModel.shared.open(link) }
    }
}

/// What only UIKit is told: Apple's answer about push, and the quick actions of the app's icon.
final class AppDelegate: NSObject, UIApplicationDelegate {
    func application(_ application: UIApplication, didFinishLaunchingWithOptions options: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        Notifier.shared.start()
        return true
    }
    func application(_ application: UIApplication, didRegisterForRemoteNotificationsWithDeviceToken token: Data) { Notifier.shared.registered(token) }
    func application(_ application: UIApplication, didFailToRegisterForRemoteNotificationsWithError error: Error) { Notifier.shared.failed(error) }
    func application(_ application: UIApplication, configurationForConnecting session: UISceneSession, options: UIScene.ConnectionOptions) -> UISceneConfiguration {
        if let item = options.shortcutItem { AppModel.shared.open(item.type) }
        let config = UISceneConfiguration(name: nil, sessionRole: session.role)
        config.delegateClass = SceneDelegate.self
        return config
    }
}

final class SceneDelegate: NSObject, UIWindowSceneDelegate {
    func windowScene(_ scene: UIWindowScene, performActionFor item: UIApplicationShortcutItem, completionHandler: @escaping (Bool) -> Void) {
        AppModel.shared.open(item.type)
        completionHandler(true)
    }
}
