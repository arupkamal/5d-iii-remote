import AppKit
import CameraKit
import SwiftUI

@MainActor
final class AppModel: ObservableObject {
    static let shared = AppModel()

    enum Session { case off, connecting, live, stopping }

    @Published private(set) var usb = USBStatus.missing
    @Published private(set) var session = Session.off
    @Published private(set) var status = ""
    @Published private(set) var problem: String?
    @Published private(set) var zoom = 1
    @Published private(set) var focusPoint = CGPoint(x: 0.5, y: 0.5)
    @Published private(set) var showsFocusFrame = false
    @Published private(set) var isCapturing = false
    @Published private(set) var exposure: ExposureInfo?
    @Published private(set) var lastPhoto: URL?
    @Published private(set) var uploadStatus = ""
    @Published private(set) var uploadFailed = false
    @Published var peaking = true { didSet { processor.setPeaking(peaking, sensitivity: sensitivity) } }
    @Published var sensitivity = PeakingSensitivity.medium {
        didSet { processor.setPeaking(peaking, sensitivity: sensitivity) }
    }
    @Published var inverted = false { didSet { processor.setInverted(inverted) } }
    @Published var showsControls = true

    let processor = FrameProcessor()
    let uploader = Uploader()
    let display = FrameDisplay()

    private var engine: CameraEngine?
    private var activity: NSObjectProtocol?
    private var usbTimer: Timer?

    var canToggleLiveView: Bool {
        switch session {
        case .off: usb.isConnected
        case .connecting, .live: true
        case .stopping: false
        }
    }
    var canShoot: Bool { session == .live && !isCapturing }

    func watchUSB() {
        usb = USBStatus.current()
        usbTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                let now = USBStatus.current()
                if now != self.usb {
                    self.usb = now
                    if now.isConnected { self.problem = nil }
                }
            }
        }
    }

    // MARK: - Live view

    func toggleLiveView() { session == .off ? start() : stop() }

    func start() {
        guard session == .off else { return }
        session = .connecting
        problem = nil
        zoom = 1
        focusPoint = CGPoint(x: 0.5, y: 0.5)
        showsFocusFrame = false
        exposure = nil
        processor.setView(zoom: 1, focus: focusPoint)
        processor.setPeaking(peaking, sensitivity: sensitivity)
        processor.resetScore()
        // Keep the Mac awake and the app at full speed while shooting.
        activity = ProcessInfo.processInfo.beginActivity(options: [.userInitiated, .idleDisplaySleepDisabled],
                                                         reason: "Camera live view")
        let display = self.display
        let engine = CameraEngine(processor: processor, onFrame: { display.show($0) }, onEvent: { event in
            DispatchQueue.main.async { MainActor.assumeIsolated { AppModel.shared.handle(event) } }
        })
        self.engine = engine
        engine.start()
    }

    func stop() {
        guard session == .live || session == .connecting else { return }
        session = .stopping
        engine?.stop()
    }

    func stopAndWait() {
        engine?.stop()
        engine?.waitUntilEnded(timeout: 12)  // long enough for a photo in progress to be saved
        CameraEngine.waitForCopies()
    }

    private func handle(_ event: CameraEvent) {
        switch event {
        case .live:
            if session == .connecting { session = .live }
        case .status(let text):
            status = text
        case .exposure(let info):
            exposure = info
        case .captureFinished(let files):
            isCapturing = false
            guard let photo = files.first else { return }
            lastPhoto = photo
            upload(files)
        case .copyFinished(let copy):
            upload([copy])
        case .ended(let error):
            usb = USBStatus.current()
            // "Not found" adds nothing when the window already says the camera is not connected.
            problem = usb.isConnected || session == .live ? error : nil
            engine = nil
            session = .off
            isCapturing = false
            status = ""
            if let activity { ProcessInfo.processInfo.endActivity(activity) }
            activity = nil
            display.clear()
        }
    }

    private func upload(_ files: [URL]) {
        uploader.upload(files) { text, failed in
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    AppModel.shared.uploadStatus = text
                    AppModel.shared.uploadFailed = failed
                }
            }
        }
    }

    // MARK: - Controls

    /// `click` is 0...1 across the picture on screen.
    func focus(click: CGPoint) {
        guard session == .live else { return }
        focusPoint = FrameGeometry.framePoint(click: click, zoom: zoom, focus: focusPoint)
        showsFocusFrame = true
        processor.setView(zoom: zoom, focus: focusPoint)
        processor.resetScore()
        engine?.focus(at: focusPoint)
    }

    func setZoom(_ level: Int) {
        guard session == .live, level != zoom else { return }
        if (level == 1) != (zoom == 1) { processor.resetScore() }  // the two scales differ
        zoom = level
        processor.setView(zoom: level, focus: focusPoint)
        engine?.setZoom(level, around: focusPoint)
    }

    func nudge(_ step: FocusStep) {
        guard session == .live else { return }
        engine?.nudge(step)
    }

    func takePhoto() {
        guard canShoot else { return }
        isCapturing = true
        engine?.takePhoto(inverted: inverted)
    }

    func set(_ setting: ExposureSetting, to value: String) {
        exposure?.settings[setting]?.value = value
        engine?.set(setting, to: value)
    }

    func refreshExposure() { engine?.refreshExposure() }

    func openPhotosFolder() {
        try? FileManager.default.createDirectory(at: CameraEngine.photosFolder, withIntermediateDirectories: true)
        if let lastPhoto, FileManager.default.fileExists(atPath: lastPhoto.path) {
            NSWorkspace.shared.activateFileViewerSelecting([lastPhoto])
        } else {
            NSWorkspace.shared.open(CameraEngine.photosFolder)
        }
    }
}
