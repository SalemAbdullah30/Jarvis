import SwiftUI

/// JARVIS's ring (the same mark as on the PC), turning while he listens or thinks. Tap it to talk.
struct Orb: View {
    var listening: Bool
    var thinking: Bool
    var level: Float
    var size: CGFloat = 220

    var body: some View {
        let unit = size / 210
        let tint = listening ? Palette.mint : Palette.cyan
        ZStack {
            Circle()
                .fill(tint.opacity(listening ? 0.18 : 0.06))
                .scaleEffect(listening ? 1.0 + CGFloat(min(level * 8, 0.35)) : 0.9)
                .animation(.easeOut(duration: 0.12), value: level)
            TimelineView(.animation(minimumInterval: 1.0 / 30.0, paused: !(listening || thinking))) { context in
                let seconds = context.date.timeIntervalSinceReferenceDate
                Circle()
                    .stroke(tint, style: StrokeStyle(lineWidth: 5 * unit, lineCap: .round, dash: [12 * unit, 10 * unit]))
                    .padding(18 * unit)
                    .rotationEffect(.degrees(listening || thinking
                        ? (seconds * (listening ? 90 : 180)).truncatingRemainder(dividingBy: 360) : 0))
            }
            Circle()
                .stroke(listening ? Palette.mint : Palette.cyanHigh, lineWidth: 5 * unit)
                .padding(52 * unit)
            Circle()
                .fill(listening ? Palette.mint : Palette.cyan)
                .padding(84 * unit)
        }
        .frame(width: size, height: size)
        .contentShape(Circle())
        .accessibilityLabel(listening ? "Listening. Tap when you're done." : "Tap to talk to JARVIS")
        .accessibilityAddTraits(.isButton)
    }
}
