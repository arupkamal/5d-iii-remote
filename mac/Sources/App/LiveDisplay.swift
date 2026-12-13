import AppKit
import CameraKit
import SwiftUI

/// Hands frames from the camera thread to the screen. If the main thread falls behind,
/// older frames are dropped, so the picture never lags.
final class FrameDisplay: ObservableObject, @unchecked Sendable {
    @MainActor @Published private(set) var score: SharpnessScore?
    @MainActor private(set) var image: CGImage?
    @MainActor weak var view: NSView? { didSet { view?.layer?.contents = image } }

    private let lock = NSLock()
    private var waiting: LiveFrame?

    func show(_ frame: LiveFrame) {
        lock.lock()
        let alreadyScheduled = waiting != nil
        waiting = frame
        lock.unlock()
        guard !alreadyScheduled else { return }
        DispatchQueue.main.async { MainActor.assumeIsolated { self.flush() } }
    }

    @MainActor private func flush() {
        lock.lock()
        let frame = waiting
        waiting = nil
        lock.unlock()
        guard let frame else { return }
        setImage(frame.image)
        if frame.score != score { score = frame.score }
    }

    @MainActor func clear() {
        lock.lock()
        waiting = nil
        lock.unlock()
        setImage(nil)
        score = nil
    }

    @MainActor private func setImage(_ new: CGImage?) {
        image = new
        CATransaction.begin()
        CATransaction.setDisableActions(true)  // no cross-fade between frames
        view?.layer?.contents = new
        CATransaction.commit()
    }
}

struct LivePicture: NSViewRepresentable {
    let display: FrameDisplay

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        view.wantsLayer = true
        view.layer?.contentsGravity = .resize
        view.layer?.backgroundColor = .black
        display.view = view
        return view
    }

    func updateNSView(_ view: NSView, context: Context) {}
}
