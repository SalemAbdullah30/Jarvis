import SwiftUI
import UIKit

/// A picture over the whole screen: pinch or double tap to look closer. It's only saved or shared when he does it here.
struct PictureViewer: View {
    @Environment(\.dismiss) private var dismiss
    var picture: Shown
    @State private var saved: String?

    struct Shown: Identifiable { let id = UUID(); let image: UIImage; let caption: String }

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()
            ZoomingImage(image: picture.image).ignoresSafeArea().accessibilityLabel(picture.caption)
            VStack {
                HStack {
                    button("Close", "xmark") { dismiss() }
                    Spacer()
                    button("Save to Photos", "square.and.arrow.down") { save() }
                    ShareLink(item: Image(uiImage: picture.image), preview: SharePreview(picture.caption, image: Image(uiImage: picture.image))) { face("square.and.arrow.up") }.accessibilityLabel("Share")
                }
                Spacer()
                Text(saved ?? picture.caption).font(.footnote).padding(.horizontal, 14).padding(.vertical, 9).background(.black.opacity(0.65), in: .capsule)
            }
            .padding(16)
        }
        .statusBarHidden()
    }

    private func button(_ name: String, _ symbol: String, act: @escaping () -> Void) -> some View { Button(action: act) { face(symbol) }.accessibilityLabel(name) }
    private func face(_ symbol: String) -> some View { Image(systemName: symbol).font(.headline).frame(width: 44, height: 44).background(.black.opacity(0.65), in: .circle).foregroundStyle(.white) }

    private func save() {
        PhotoSaver.shared.save(picture.image) { problem in
            withAnimation { saved = problem ?? "Saved to Photos" }
            Haptic.done(problem == nil)
        }
    }
}

final class PhotoSaver: NSObject {
    static let shared = PhotoSaver()
    private var done: ((String?) -> Void)?
    func save(_ image: UIImage, _ done: @escaping (String?) -> Void) {
        self.done = done
        UIImageWriteToSavedPhotosAlbum(image, self, #selector(finished(_:error:context:)), nil)
    }
    @objc private func finished(_ image: UIImage, error: Error?, context: UnsafeMutableRawPointer?) {
        let words = error.map { "Not saved: \($0.localizedDescription)" }
        DispatchQueue.main.async { self.done?(words); self.done = nil }
    }
}

struct ZoomingImage: UIViewRepresentable {
    var image: UIImage

    func makeCoordinator() -> Coordinator { Coordinator() }
    func makeUIView(context: Context) -> UIScrollView {
        let scroll = UIScrollView()
        scroll.delegate = context.coordinator
        (scroll.maximumZoomScale, scroll.minimumZoomScale) = (6, 1)
        (scroll.showsHorizontalScrollIndicator, scroll.showsVerticalScrollIndicator) = (false, false)
        scroll.contentInsetAdjustmentBehavior = .never
        let view = context.coordinator.view
        view.contentMode = .scaleAspectFit
        view.frame = scroll.bounds
        view.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        scroll.addSubview(view)
        let twice = UITapGestureRecognizer(target: context.coordinator, action: #selector(Coordinator.twice(_:)))
        twice.numberOfTapsRequired = 2
        scroll.addGestureRecognizer(twice)
        return scroll
    }
    func updateUIView(_ scroll: UIScrollView, context: Context) { context.coordinator.view.image = image }

    final class Coordinator: NSObject, UIScrollViewDelegate {
        let view = UIImageView()
        func viewForZooming(in scrollView: UIScrollView) -> UIView? { view }
        @objc func twice(_ tap: UITapGestureRecognizer) {
            guard let scroll = tap.view as? UIScrollView else { return }
            if scroll.zoomScale > 1 { scroll.setZoomScale(1, animated: true); return }
            let at = tap.location(in: view)
            scroll.zoom(to: CGRect(x: at.x - 60, y: at.y - 60, width: 120, height: 120), animated: true)
        }
    }
}
