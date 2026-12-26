import SwiftUI

/// Jarvis: his ring of segments, inner circle and core, drawn from what is really happening. It moves only while he listens, thinks, looks or speaks.
struct VoiceRing: View {
    enum Mode: Equatable { case idle, listening, thinking, looking, speaking }
    var mode: Mode
    var level: Float
    @Environment(\.accessibilityReduceMotion) private var still

    private static let count = 12

    var body: some View {
        TimelineView(.animation(minimumInterval: 1 / 30, paused: mode == .idle || still)) { time in
            Canvas { context, size in draw(&context, size, time.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 3600)) }
        }
        .aspectRatio(1, contentMode: .fit)
        .animation(.smooth(duration: 0.3), value: mode)
        .accessibilityHidden(true)
    }

    private func draw(_ context: inout GraphicsContext, _ size: CGSize, _ t: Double) {
        let radius = min(size.width, size.height) / 2
        let centre = CGPoint(x: size.width / 2, y: size.height / 2)
        let loud = Double(level)

        for i in 0..<Self.count {
            let share = Double(i) / Double(Self.count)
            let angle = (share + 0.5 / Double(Self.count)) * 2 * .pi - .pi / 2
            var length = 0.13, light = 0.5
            switch mode {
            case .idle: break
            case .listening: // each segment answers the voice in its own measure
                let own = 0.55 + 0.45 * sin(t * 9 + Double(i * 7 % 11))
                (length, light) = (0.12 + 0.2 * loud * own, 0.75 + 0.25 * loud)
            case .thinking: // a light going round, with a tail
                let behind = (still ? 0 : t * 0.75 - share).truncatingRemainder(dividingBy: 1)
                let tail = pow(1 - (behind < 0 ? behind + 1 : behind), 2.4)
                (length, light) = (0.1 + 0.08 * tail, still ? 0.7 : 0.2 + 0.8 * tail)
            case .looking: // an iris that opens and closes
                (length, light) = (0.15 + (still ? 0 : 0.07 * sin(t * 2.4)), i % 3 == 0 ? 1 : 0.35)
            case .speaking: // the voice spreads evenly from the core
                let wave = 0.5 + 0.5 * sin(t * 6 - abs(share - 0.5) * 12)
                (length, light) = (0.12 + 0.16 * loud * wave, 0.6 + 0.4 * loud)
            }
            // Segments along the ring, as in his mark; they swell inwards from a fixed edge, so the ring never leaves its frame.
            let thick = radius * length, middle = radius * 0.97 - thick / 2, half = .pi / Double(Self.count) * 0.68
            var arc = Path()
            arc.addArc(center: centre, radius: middle, startAngle: .radians(angle - half), endAngle: .radians(angle + half), clockwise: false)
            context.stroke(arc, with: .color(Theme.accent.opacity(light)), lineWidth: thick)
        }

        func circle(_ r: Double) -> Path { Path(ellipseIn: CGRect(x: centre.x - r, y: centre.y - r, width: r * 2, height: r * 2)) }
        let ring = mode == .looking ? 0.46 : mode == .speaking ? 0.5 + 0.05 * loud : 0.5
        context.stroke(circle(radius * ring), with: .color(Theme.accent.opacity(mode == .idle ? 0.7 : 0.95)), lineWidth: radius * 0.045)
        let core = mode == .looking ? 0.24 : mode == .idle ? 0.15 : 0.15 + 0.09 * loud
        context.fill(circle(radius * core), with: .color(mode == .idle ? Theme.accent.opacity(0.8) : Theme.accent))
    }
}
