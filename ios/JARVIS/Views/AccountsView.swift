import AuthenticationServices
import SwiftUI

/// His email, calendars and Canvas. Signing in happens on Google's or Microsoft's own page, opened by iOS: this app never sees a password. What's kept is on Server 2 only.
struct AccountsView: View {
    @Environment(AppModel.self) private var model
    @State private var all = Loader<AccountsReply>()
    @State private var problem: String?
    @State private var said: String?
    @State private var busy = false
    @State private var asks: Ask?
    @State private var text = ""
    @State private var second = ""
    @State private var leaving: (id: String, name: String)?
    @State private var web = WebSignIn()

    enum Ask: Identifiable, Equatable { case canvas, feed, client(String), rename(String); var id: String { "\(self)" } }

    var body: some View {
        List {
            if let problem = problem ?? all.problem { ProblemRow(text: problem).row() }
            if let said { Label(said, systemImage: "checkmark.circle").font(.subheadline).foregroundStyle(Theme.good).row() }
            if let now = all.value {
                canvas(now.canvas)
                Section {
                    ForEach(now.accounts) { a in
                        VStack(alignment: .leading, spacing: 4) {
                            HStack {
                                VStack(alignment: .leading, spacing: 2) { Text(a.name); Text(a.address.isEmpty ? a.provider == "feed" ? "Calendar feed" : "Connected on Server 2" : a.address).font(.caption).foregroundStyle(.secondary) }
                                Spacer()
                                Menu {
                                    Button("Rename", systemImage: "pencil") { text = a.name; asks = .rename(a.id) }
                                    if a.provider != "feed" {
                                        Button(a.notify ? "Don't notify about it" : "Notify about it", systemImage: a.notify ? "bell.slash" : "bell") { change(["what": "notify", "id": a.id, "on": !a.notify]) }
                                        Button(a.write ? "Sign in again, read only" : "Allow drafts, sending and events", systemImage: a.write ? "eye" : "square.and.pencil") { signIn(a.provider, write: !a.write) }
                                        if a.problem != nil { Button("Sign in again", systemImage: "arrow.clockwise") { signIn(a.provider, write: a.write) } }
                                    }
                                    Button("Disconnect", systemImage: "xmark.circle", role: .destructive) { leaving = (a.id, a.name) }
                                } label: { Image(systemName: "ellipsis.circle").frame(width: 40, height: 40) }.accessibilityLabel("Actions for \(a.name)")
                            }
                            if let why = a.problem { Text(why).font(.footnote).foregroundStyle(Theme.warn) }
                            else { Text("\(a.write ? "Reading, and drafts, sending and events when you confirm" : "Read only")\(a.notify || a.provider == "feed" ? "" : ", no notifications")").font(.caption).foregroundStyle(.secondary) }
                        }
                        .row()
                    }
                    if now.accounts.isEmpty { Text("None connected yet").foregroundStyle(.secondary).row() }
                } header: { Text("Email and calendars") }
                Section {
                    add("Google or Google Workspace", "g.circle", "google", now.googleReady)
                    add("Hotmail, Outlook or Microsoft 365", "envelope", "microsoft", now.microsoftReady)
                    Button("Other calendar (iCal link)", systemImage: "calendar.badge.plus") { (text, second) = ("", ""); asks = .feed }.row()
                } header: { Text("Add") } footer: { Text("A new account is read only until you allow more. Many universities have to approve apps like this one before their accounts can be connected.") }
                Section("One-time registration") {
                    NavigationLink { RegistrationView(provider: "google") } label: { LabeledContent("Google", value: now.googleReady ? "Done" : "Needed") }.row()
                    NavigationLink { RegistrationView(provider: "microsoft") } label: { LabeledContent("Microsoft", value: now.microsoftReady ? "Done" : "Needed") }.row()
                }
            }
        }
        .jarvisList().disabled(busy)
        .overlay { if !model.ready { Unavailable().background(Theme.background) } else if all.value == nil, all.problem == nil { ProgressView() } }
        .navigationTitle("Accounts").navigationBarTitleDisplayMode(.inline)
        .toolbar { if busy { ProgressView() } }
        .refreshable { await load() }
        .task(id: model.connections) { await load() }
        .alert(title, isPresented: .init(get: { asks != nil }, set: { if !$0 { asks = nil } }), presenting: asks) { ask in
            if ask == .feed { TextField("Name", text: $second) }
            TextField(ask == .canvas || ask == .feed ? "https://…" : "Name", text: $text).textInputAutocapitalization(.never).autocorrectionDisabled()
            Button("Cancel", role: .cancel) {}
            Button(ask == .canvas || ask == .feed ? "Connect" : "Save") { answer(ask) }
        } message: { ask in
            switch ask {
            case .canvas: Text("In Canvas, open Calendar, tap Calendar Feed at the bottom right and copy the link. It goes to Server 2 only and isn't shown again.")
            case .feed: Text("The https or webcal link of a calendar.")
            default: Text("")
            }
        }
        .confirmationDialog("Disconnect \(leaving?.name ?? "")? What Server 2 keeps to sign in is erased.", isPresented: .init(get: { leaving != nil }, set: { if !$0 { leaving = nil } }), titleVisibility: .visible) {
            Button("Disconnect", role: .destructive) { if let leaving { change(["what": "disconnect", "id": leaving.id]) } }
        }
    }

    private var title: String { switch asks { case .canvas: "Canvas feed link"; case .feed: "Add a calendar"; default: "Name" } }

    @ViewBuilder private func canvas(_ c: CanvasStatus) -> some View {
        Section {
            HStack(alignment: .top, spacing: 12) {
                Image(systemName: c.symbol).foregroundStyle(c.connected ? Theme.good : c.linked ? Theme.warn : .secondary).padding(.top, 2)
                VStack(alignment: .leading, spacing: 4) {
                    Text(c.say)
                    if !c.detail.isEmpty { Text(c.detail).font(.footnote).foregroundStyle(.secondary) }
                    if let at = c.synced { Text("Last synced \(Wall.moment(at, now: model.about?.now))").font(.caption).foregroundStyle(.secondary) }
                }
            }
            .row()
            if c.linked { Button("Sync now", systemImage: "arrow.clockwise") { change(["what": "sync"]) }.row() }
            Button(c.linked ? "Replace the feed link" : "Connect with a feed link", systemImage: "link") { text = ""; asks = .canvas }.row()
            if c.linked { Button("Disconnect", role: .destructive) { leaving = ("canvas", "Canvas") }.row() }
        } header: { Text("OSU Canvas") } footer: { Text("The calendar feed gives assignments, deadlines, course names and course events, and is read again every half hour. It doesn't give grades, announcements or whether something was handed in.") }
    }

    private func add(_ name: String, _ symbol: String, _ provider: String, _ ready: Bool) -> some View {
        Group {
            if ready { Button(name, systemImage: symbol) { signIn(provider, write: false) } }
            else { NavigationLink { RegistrationView(provider: provider) } label: { Label(name, systemImage: symbol) } }
        }
        .row()
    }

    private func answer(_ ask: Ask) {
        switch ask {
        case .canvas: change(["what": "canvas", "link": text.trimmed])
        case .feed: change(["what": "feed", "link": text.trimmed, "name": second.trimmed])
        case .rename(let id): change(["what": "rename", "id": id, "name": text.trimmed])
        case .client: break
        }
        text = ""
    }

    private func change(_ body: [String: Any]) {
        Task {
            busy = true
            defer { busy = false }
            do {
                let now: AccountsReply = try await model.post("/phone/accounts", body, timeout: 60)
                all.value = now
                (problem, said) = now.ok == false ? (now.say, nil) : (nil, now.say)
                Haptic.done(now.ok != false)
            } catch { problem = error.localizedDescription; Haptic.done(false) }
        }
    }

    private func signIn(_ provider: String, write: Bool) {
        Task {
            (problem, said) = (nil, nil)
            do {
                let begun: SignInReply = try await model.post("/phone/accounts", ["what": "begin", "provider": provider, "write": write])
                guard let link = begun.url.flatMap(URL.init), let scheme = begun.scheme else { problem = begun.say; return }
                let back = try await web.open(link, scheme: scheme)
                let parts = URLComponents(url: back, resolvingAgainstBaseURL: false)?.queryItems ?? []
                func value(_ name: String) -> String { parts.first { $0.name == name }?.value ?? "" }
                change(["what": "finish", "state": value("state"), "code": value("code"), "error": value("error_description").isEmpty ? value("error") : value("error_description")])
            } catch let error as ASWebAuthenticationSessionError where error.code == .canceledLogin { } catch { problem = error.localizedDescription }
        }
    }

    private func load() async { guard model.ready else { return }; await all.load { try await model.get("/phone/accounts", timeout: 30) } }
}

@MainActor
final class WebSignIn: NSObject, ASWebAuthenticationPresentationContextProviding {
    private var session: ASWebAuthenticationSession?

    func open(_ url: URL, scheme: String) async throws -> URL {
        try await withCheckedThrowingContinuation { done in
            let session = ASWebAuthenticationSession(url: url, callbackURLScheme: scheme) { back, error in
                if let back { done.resume(returning: back) } else { done.resume(throwing: error ?? LinkError.badReply) }
            }
            session.presentationContextProvider = self
            self.session = session
            if !session.start() { done.resume(throwing: LinkError.refused("iOS couldn't open the sign-in page.", 0)) }
        }
    }

    nonisolated func presentationAnchor(for session: ASWebAuthenticationSession) -> ASPresentationAnchor {
        MainActor.assumeIsolated { UIApplication.shared.connectedScenes.compactMap { ($0 as? UIWindowScene)?.keyWindow }.first ?? ASPresentationAnchor() }
    }
}

/// Google and Microsoft only let registered apps sign people in, and a private app needs a registration of his own. Once, free, and what it gives isn't a secret.
struct RegistrationView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    var provider: String
    @State private var id = ""
    @State private var problem: String?
    @State private var busy = false

    private var steps: [String] {
        provider == "google"
            ? ["At console.cloud.google.com, make a project and turn on the Gmail API and the Google Calendar API.", "Under Google Auth Platform, choose External, add your own addresses as test users, then publish the app so sign-ins don't end after 7 days.", "Under Clients, create one of the type iOS with this bundle ID:", "Copy its client ID and paste it here."]
            : ["At entra.microsoft.com, open App registrations and make a new one. Choose accounts in any organization and personal Microsoft accounts.", "Under Authentication, add the platform iOS with this bundle ID:", "Under Authentication, allow public client flows.", "Copy the Application (client) ID and paste it here."]
    }

    var body: some View {
        List {
            if let problem { ProblemRow(text: problem).row() }
            Section {
                ForEach(Array(steps.enumerated()), id: \.offset) { i, step in
                    Label { Text(step) } icon: { Text("\(i + 1)").font(.subheadline.weight(.semibold)).monospacedDigit().foregroundStyle(Theme.accent) }.row()
                    if step.hasSuffix("bundle ID:") { CommandRow(command: "com.salemabdullah.jarvis").row() }
                }
            } footer: { Text(provider == "google" ? "Free. Google shows a warning that the app isn't verified: it's yours, so continue." : "Free, but Microsoft asks for an Azure account to register an app. A university account can still need its administrator's approval.") }
            Section(provider == "google" ? "Client ID" : "Application ID") {
                TextField(provider == "google" ? "….apps.googleusercontent.com" : "00000000-0000-…", text: $id).textInputAutocapitalization(.never).autocorrectionDisabled().row()
                Button("Save") { Task { await save() } }.disabled(id.trimmed.isEmpty || busy).row()
            }
        }
        .jarvisList()
        .navigationTitle(provider == "google" ? "Google" : "Microsoft").navigationBarTitleDisplayMode(.inline)
    }

    private func save() async {
        busy = true
        defer { busy = false }
        do {
            let now: AccountsReply = try await model.post("/phone/accounts", ["what": "client", "provider": provider, "id": id.trimmed])
            if now.ok == false { problem = now.say } else { dismiss() }
            Haptic.done(now.ok != false)
        } catch { problem = error.localizedDescription }
    }
}
