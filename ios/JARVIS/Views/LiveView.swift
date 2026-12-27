import AVFoundation
import SwiftUI

/// The moving picture itself. There's one layer; it's in whichever view is in use.
private struct VideoSurface: UIViewRepresentable {
    var layer: AVSampleBufferDisplayLayer

    final class Holder: UIView {
        var video: CALayer?
        override func layoutSubviews() {
            super.layoutSubviews()
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            video?.frame = bounds
            CATransaction.commit()
        }
    }
    func makeUIView(context: Context) -> Holder {
        let view = Holder()
        view.backgroundColor = .black
        view.video = layer
        view.layer.addSublayer(layer)
        return view
    }
    func updateUIView(_ view: Holder, context: Context) { if layer.superlayer !== view.layer { view.layer.addSublayer(layer) }; view.setNeedsLayout() }
}

/// Over the conversation, which goes on underneath: he can ask about what he sees.
struct LivePanel: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        ZStack { VideoSurface(layer: model.live.layer); LiveNotice() }
            .aspectRatio(16 / 9, contentMode: .fit)
            .overlay(alignment: .top) { LiveControls().padding(8) }
            .background(.black)
            .accessibilityElement(children: .contain).accessibilityIdentifier("liveVideo")
    }
}

/// The whole screen, sideways like the camera's picture. The app itself stays upright, so this turns by itself.
struct LiveFull: View {
    @Environment(AppModel.self) private var model
    @Environment(Conversation.self) private var talk

    var body: some View {
        GeometryReader { space in
            ZStack {
                VideoSurface(layer: model.live.layer)
                LiveNotice()
                VStack {
                    LiveControls()
                    Spacer()
                    HStack(alignment: .bottom, spacing: 16) {
                        if let words = caption { Text(words).font(.callout).lineLimit(3).padding(.horizontal, 12).padding(.vertical, 8).background(.black.opacity(0.6), in: .rect(cornerRadius: 12)) }
                        Spacer()
                        TalkRing(size: 60)
                    }
                }
                .padding(.horizontal, max(space.safeAreaInsets.top, space.safeAreaInsets.bottom, 16)).padding(.vertical, 14)
            }
            .frame(width: space.size.height + space.safeAreaInsets.top + space.safeAreaInsets.bottom, height: space.size.width)
            .rotationEffect(.degrees(90))
            .position(x: space.size.width / 2, y: (space.size.height + space.safeAreaInsets.top + space.safeAreaInsets.bottom) / 2 - space.safeAreaInsets.top)
        }
        .background(.black)
        .statusBarHidden()
        .accessibilityIdentifier("liveFull")
    }

    private var caption: String? {
        if let problem = talk.problem { return problem }
        if talk.phase == .listening { return talk.listener.words.isEmpty ? "Listening" : talk.listener.words }
        guard let last = talk.exchanges.last, Date().timeIntervalSince(last.at) < 60 else { return nil }
        return last.state == .waiting ? "Thinking" : last.reply.isEmpty ? nil : last.reply
    }
}

private struct LiveControls: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let live = model.live
        HStack(spacing: 8) {
            HStack(spacing: 6) {
                StatusDot(color: live.state == .live ? Theme.bad : .secondary)
                Text(live.state == .live ? "Live" : "Connecting").fontWeight(.semibold)
                Text(live.title).foregroundStyle(.secondary)
            }
            .font(.footnote).padding(.horizontal, 10).frame(height: 32).background(.black.opacity(0.6), in: .capsule)
            .accessibilityElement(children: .combine)
            Spacer()
            if live.others.count == 1, let other = live.others.first { button("arrow.triangle.2.circlepath.camera", "Switch to \(other.title)") { live.open(other) } }
            else if live.others.count > 1 { Menu { ForEach(live.others) { c in Button(c.title) { live.open(c) } } } label: { symbol("arrow.triangle.2.circlepath.camera") }.accessibilityLabel("Switch camera") }
            button(live.full ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right", live.full ? "Exit full screen" : "Full screen") { live.full.toggle() }
            button("xmark", "Close live video") { live.close() }
        }
    }

    private func symbol(_ name: String) -> some View { Image(systemName: name).font(.system(size: 14, weight: .semibold)).frame(width: 44, height: 44).background(Circle().fill(.black.opacity(0.6)).padding(4)).contentShape(.circle) }
    private func button(_ name: String, _ label: String, _ act: @escaping () -> Void) -> some View {
        Button { Haptic.light(); act() } label: { symbol(name) }.buttonStyle(.plain).accessibilityLabel(label)
    }
}

/// Why there's no picture, over where it will be.
private struct LiveNotice: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        switch model.live.state {
        case .live: EmptyView()
        case .connecting: ProgressView().tint(.white)
        case .waiting(let why): note(why) { ProgressView().tint(.white) }
        case .failed(let why): note(why) { Button("Try again") { model.live.retry() }.buttonStyle(.bordered) }
        }
    }

    private func note(_ why: String, @ViewBuilder _ more: () -> some View) -> some View {
        VStack(spacing: 10) { Text(why).font(.subheadline).multilineTextAlignment(.center); more() }.padding(16).background(.black.opacity(0.6), in: .rect(cornerRadius: 12)).padding(24)
    }
}
