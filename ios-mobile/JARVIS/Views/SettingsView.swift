import JarvisMobileCore
import SwiftUI

struct SettingsView: View {
    @EnvironmentObject var assistant: Assistant
    @Environment(\.dismiss) private var dismiss
    @AppStorage("speak") private var speak = true
    @AppStorage("countryCode") private var countryCode = ""
    @AppStorage("customApps") private var customApps = ""

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    LabeledContent("Apple Intelligence", value: assistant.brain.available ? "Ready" : "Off")
                    if !assistant.brain.available {
                        Text(assistant.brain.status).font(.footnote).foregroundColor(Palette.dim)
                    }
                    Toggle("Speak replies", isOn: $speak)
                } header: {
                    Text("JARVIS")
                } footer: {
                    Text("With Apple Intelligence on, JARVIS understands anything you say, on this iPhone. Without it he knows set phrases (say \"help\").")
                }

                Section {
                    step(1, "Settings > Action Button > swipe to Shortcut > choose JARVIS > Talk to JARVIS.")
                    step(2, "For Back Tap: in the Shortcuts app, make a shortcut with JARVIS's \"Talk to JARVIS\" action.")
                    step(3, "Then Settings > Accessibility > Touch > Back Tap > Double Tap > pick that shortcut.")
                    step(4, "Or just say \"Hey Siri, talk to JARVIS\".")
                } header: {
                    Text("Wake him with a button")
                }

                Section {
                    TextField("Country code, like 1 or 965", text: $countryCode)
                        .keyboardType(.numberPad)
                    Text("Added in front of contacts' numbers saved without one, for WhatsApp. Now: +\(Settings.countryCode)")
                        .font(.footnote).foregroundColor(Palette.dim)
                } header: {
                    Text("WhatsApp")
                }

                Section {
                    TextEditor(text: $customApps)
                        .font(.system(.footnote, design: .monospaced))
                        .frame(minHeight: 90)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                } header: {
                    Text("My apps")
                } footer: {
                    Text("For apps JARVIS doesn't know, one per line as Name = link, like Canvas = canvas-student:// (find an app's link online by searching its name and \"URL scheme\").")
                }

                Section {
                    Text("iOS doesn't let any app close other apps, press buttons in them, or type into them. JARVIS opens apps, writes messages ready to send, copies text for you to paste, and runs your Shortcuts for the rest (Wi-Fi, Clock alarms, Focus).")
                        .font(.footnote).foregroundColor(Palette.dim)
                    Button("Clear the conversation", role: .destructive) { assistant.clearHistory() }
                } header: {
                    Text("Good to know")
                }
            }
            .scrollContentBackground(.hidden)
            .background(Palette.background)
            .navigationTitle("Settings")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
        }
        .preferredColorScheme(.dark)
    }

    private func step(_ number: Int, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Text("\(number)").font(.footnote.bold()).foregroundColor(Palette.background)
                .frame(width: 22, height: 22).background(Palette.cyan, in: Circle())
            Text(text).font(.footnote)
        }
    }
}
