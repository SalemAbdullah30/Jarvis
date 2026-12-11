import SwiftUI

/// First time: connect this phone to JARVIS on the PC with the address and the 6-digit code the PC shows.
struct PairView: View {
    @EnvironmentObject var assistant: Assistant
    @State private var address = ""
    @State private var code = ""
    @State private var pairing = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                HStack(spacing: 12) {
                    Orb(active: false, thinking: pairing, level: 0, size: 56)
                    Text("JARVIS").font(.system(size: 30, weight: .bold)).tracking(6)
                }
                .padding(.top, 24)

                Text("Connect to JARVIS on your PC").font(.title2.weight(.semibold))

                VStack(alignment: .leading, spacing: 10) {
                    step(1, "On the PC, open JARVIS's window: Voice & mic.")
                    step(2, "Under iPhone app, turn on Phone link, then tap Pair a phone.")
                    step(3, "Type the address and the 6-digit code it shows. The phone and PC must be on the same Wi-Fi.")
                }
                .padding(16)
                .background(Palette.card, in: RoundedRectangle(cornerRadius: 18))
                .overlay(RoundedRectangle(cornerRadius: 18).stroke(Palette.line))

                field("PC address", "192.168.1.23:47830", text: $address, keyboard: .numbersAndPunctuation)
                field("Code", "6 numbers", text: $code, keyboard: .numberPad)

                if let problem = assistant.problem {
                    Text(problem).font(.callout).foregroundColor(Palette.coral)
                }

                Button {
                    pairing = true
                    Task {
                        await assistant.pair(address: address, code: code)
                        pairing = false
                    }
                } label: {
                    Text(pairing ? "Connecting…" : "Connect")
                        .font(.headline)
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 16)
                        .background(Palette.cyan, in: Capsule())
                        .foregroundColor(Palette.background)
                }
                .disabled(pairing || address.isEmpty || code.count < 6)
                .opacity(pairing || address.isEmpty || code.count < 6 ? 0.5 : 1)

                Text("Only your home Wi-Fi. Your words go straight to your PC; nothing goes to the internet.")
                    .font(.footnote).foregroundColor(Palette.dim)
            }
            .padding(.horizontal, 22)
        }
    }

    private func step(_ number: Int, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Text("\(number)")
                .font(.subheadline.weight(.bold))
                .frame(width: 26, height: 26)
                .background(Palette.cyan, in: Circle())
                .foregroundColor(Palette.background)
            Text(text).font(.subheadline).foregroundColor(Palette.text)
        }
    }

    private func field(_ label: String, _ placeholder: String, text: Binding<String>, keyboard: UIKeyboardType) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(label).font(.subheadline.weight(.semibold)).foregroundColor(Palette.dim)
            TextField(placeholder, text: text)
                .keyboardType(keyboard)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
                .font(.title3)
                .padding(14)
                .background(Palette.card, in: RoundedRectangle(cornerRadius: 14))
                .overlay(RoundedRectangle(cornerRadius: 14).stroke(Palette.line))
        }
    }
}
