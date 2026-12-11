import SwiftUI

/// The talk button: JARVIS's ring (the same mark as on the PC), turning while he listens or thinks.
struct Orb: View {
    var active: Bool
    var thinking: Bool
    var level: Float
    var size: CGFloat = 210

    var body: some View {
        let unit = size / 210
        ZStack {
            Circle()
                .fill(Palette.cyan.opacity(active ? 0.18 : 0.06))
                .scaleEffect(active ? 1.0 + CGFloat(min(level * 8, 0.35)) : 0.9)
                .animation(.easeOut(duration: 0.12), value: level)
            TimelineView(.animation(minimumInterval: 1.0 / 30.0, paused: !(active || thinking))) { context in
                let seconds = context.date.timeIntervalSinceReferenceDate
                Circle()
                    .stroke(Palette.cyan, style: StrokeStyle(lineWidth: 5 * unit, lineCap: .round, dash: [12 * unit, 10 * unit]))
                    .padding(18 * unit)
                    .rotationEffect(.degrees(active || thinking ? (seconds * (active ? 90 : 180)).truncatingRemainder(dividingBy: 360) : 0))
            }
            Circle()
                .stroke(Palette.cyanHigh, lineWidth: 5 * unit)
                .padding(52 * unit)
            Circle()
                .fill(active ? Palette.cyanHigh : Palette.cyan)
                .padding(84 * unit)
        }
        .frame(width: size, height: size)
        .accessibilityLabel(active ? "Listening. Let go when you're done." : "Hold to talk to JARVIS")
    }
}
