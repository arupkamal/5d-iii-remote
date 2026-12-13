import CGPhoto2
import CoreGraphics
import Foundation

public struct FocusStep: Equatable, Sendable {
    public enum Direction: String, Sendable { case near = "Near", far = "Far" }
    public enum Size: Int, CaseIterable, Sendable { 
        case small = 1, medium, big
        public var name: String { String(describing: self) }
    }
    public let direction: Direction
    public let size: Size
    public init(_ direction: Direction, _ size: Size) {
        self.direction = direction
        self.size = size
    }
}

public enum ExposureSetting: String, CaseIterable, Sendable {
    case iso, aperture, shutterspeed
    public var label: String {
        switch self {
        case .iso: "ISO"
        case .aperture: "Aperture"
        case .shutterspeed: "Shutter speed"
        }
    }
}

public struct ExposureInfo: Equatable, Sendable {
    public struct Setting: Equatable, Sendable {
        public var value: String
        public var choices: [String]
    }
    public var mode: String
    public var settings: [ExposureSetting: Setting]

    public var modeName: String {
        ["AV": "Av (aperture priority)", "TV": "Tv (shutter priority)", "Manual": "M (manual)",
         "P": "P (program)", "Bulb": "B (bulb)", "Auto": "Scene Intelligent Auto",
         "Custom": "C1 (custom)", "C2": "C2 (custom)", "C3": "C3 (custom)"][mode] ?? mode
    }
}

public enum CameraEvent: Sendable {
    case live
    case status(String)
    case exposure(ExposureInfo)
    case captureFinished([URL])
    /// The inverted copy of a photo is on the disk. Can arrive after the session has ended.
    case copyFinished(URL)
    /// The session is over and the camera has been released. `error` is nil after a normal stop.
    case ended(error: String?)
}

/// One live view session. All camera calls happen on its own thread; the public
/// methods only queue commands and can be called from anywhere.
public final class CameraEngine: @unchecked Sendable {
    public static let photosFolder = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Pictures/5D Mark III", isDirectory: true)

    private enum Command {
        case focus(CGPoint)
        case zoom(Int, CGPoint)
        case nudge(FocusStep)
        case capture(inverted: Bool)
        case readExposure
        case setExposure(ExposureSetting, String)
    }

    /// How long the camera is given to finish focusing.
    private static let autofocusSeconds = 2.0

    public let processor: FrameProcessor
    private let onFrame: @Sendable (LiveFrame) -> Void
    private let onEvent: @Sendable (CameraEvent) -> Void

    private let lock = NSLock()
    private var commands: [Command] = []
    private var pendingNudges = 0
    private var stopping = false
    private let ended = DispatchSemaphore(value: 0)

    // Camera thread only.
    private var camera: GPhotoCamera!
    private var zoomState = (level: 1, point: CGPoint(x: 0.5, y: 0.5))
    private var autofocusReleaseAt: Date?

    /// Inverted copies are made here, one at a time, because a full-size picture takes a moment.
    private static let copies = DispatchQueue(label: "inverted copies", qos: .userInitiated)

    /// The callbacks run on the camera thread, and for inverted copies on a thread of their own.
    public init(processor: FrameProcessor, onFrame: @escaping @Sendable (LiveFrame) -> Void,
                onEvent: @escaping @Sendable (CameraEvent) -> Void) {
        self.processor = processor
        self.onFrame = onFrame
        self.onEvent = onEvent
    }

    public func start() {
        let thread = Thread {
            self.run()
            self.ended.signal()
        }
        thread.name = "Camera"
        thread.qualityOfService = .userInteractive
        thread.stackSize = 4 << 20
        thread.start()
    }

    /// Blocks until the camera has been released. Call `stop()` first.
    public func waitUntilEnded(timeout: Double) { _ = ended.wait(timeout: .now() + timeout) }
    /// Blocks until all inverted copies are on the disk.
    public static func waitForCopies() { copies.sync {} }
    public func stop() { locked { stopping = true } }
    public func focus(at point: CGPoint) { send(.focus(point)) }
    public func setZoom(_ level: Int, around point: CGPoint) { send(.zoom(level, point)) }
    /// `inverted` also saves a copy with opposite colors.
    public func takePhoto(inverted: Bool = false) { send(.capture(inverted: inverted)) }
    public func refreshExposure() { send(.readExposure) }
    public func set(_ setting: ExposureSetting, to value: String) { send(.setExposure(setting, value)) }

    public func nudge(_ step: FocusStep) {
        // A held key repeats faster than the lens can move. Don't let steps pile up
        // and keep the focus moving after the key is released.
        locked {
            guard pendingNudges < 2 else { return }
            pendingNudges += 1
            commands.append(.nudge(step))
        }
    }

    private func locked<T>(_ body: () -> T) -> T {
        lock.lock()
        defer { lock.unlock() }
        return body()
    }

    private func send(_ command: Command) { locked { commands.append(command) } }
    private func nextCommand() -> Command? { locked { commands.isEmpty ? nil : commands.removeFirst() } }
    private var isStopping: Bool { locked { stopping } }
    private func status(_ text: String) { onEvent(.status(text)) }

    // MARK: - Camera thread

    private func run() {
        var failure: String?
        do {
            status("Connecting to camera…")
            guard let camera = try connect() else {
                onEvent(.ended(error: nil))
                return
            }
            self.camera = camera
            try stream()
        } catch {
            failure = error.localizedDescription
        }
        if camera != nil {
            releaseAutofocus()
            try? set("eoszoom", "1")
            try? set("viewfinder", "0")  // turn live view off on the camera
            camera.close()
            camera = nil
        }
        onEvent(.ended(error: failure))
    }

    /// macOS's own camera service (ptpcamerad) grabs the camera as soon as it appears and
    /// restarts right after being stopped, so connecting is a race: attempts alternate
    /// between "could not claim" and "not found" while it re-attaches. Keep trying a while.
    private func connect() throws -> GPhotoCamera? {
        let deadline = Date().addingTimeInterval(12)
        var last: Error?
        while Date() < deadline {
            if isStopping { return nil }
            do {
                return try GPhotoCamera()
            } catch let error as GPhotoError {
                last = error
                switch error.code {
                case GP_ERROR_IO_USB_CLAIM, GP_ERROR_IO_LOCK, GP_ERROR_IO:
                    status("Releasing the camera from macOS…")
                    let kill = Process()
                    kill.executableURL = URL(fileURLWithPath: "/usr/bin/killall")
                    kill.arguments = ["-9", "ptpcamerad"]
                    kill.standardError = FileHandle.nullDevice
                    kill.standardOutput = FileHandle.nullDevice
                    if (try? kill.run()) != nil { kill.waitUntilExit() }
                case GP_ERROR_MODEL_NOT_FOUND where !USBStatus.current().isConnected:
                    throw CameraError("Camera not found. Is it switched on and plugged in?")
                default:
                    break
                }
                Thread.sleep(forTimeInterval: 0.7)
            }
        }
        throw CameraError("Could not connect to the camera: \(last?.localizedDescription ?? "timed out"). "
            + "Close other apps using it, such as Photos, Image Capture or the Python version of this app.")
    }

    private func stream() throws {
        var errors = 0
        var announced = false
        while !isStopping {
            while !isStopping, let command = nextCommand() { perform(command) }
            if let release = autofocusReleaseAt, Date() >= release {
                releaseAutofocus()
                status("Focus done. Click anywhere to refocus.")
            }
            do {
                try grabFrame()
                errors = 0
                if !announced {
                    announced = true
                    onEvent(.live)
                    status("Click the picture to focus there.")
                    readExposure()
                }
            } catch {
                errors += 1
                if errors > 20 || !USBStatus.current().isConnected {
                    throw CameraError("Lost connection to the camera. It may have switched itself off.")
                }
                Thread.sleep(forTimeInterval: 0.1)
            }
        }
    }

    private func perform(_ command: Command) {
        switch command {
        case .focus(let point): focusNow(at: point)
        case .zoom(let level, let point):
            do { try zoomNow(level, around: point) } catch {
                status("Could not change zoom: \(error.localizedDescription)")
            }
        case .nudge(let step):
            locked { pendingNudges -= 1 }
            nudgeNow(step)
        case .capture(let inverted): captureNow(inverted: inverted)
        case .readExposure: readExposure()
        case .setExposure(let setting, let value):
            do {
                try set(setting.rawValue, value)
                status("\(setting.label) set to \(value).")
            } catch {
                status("Could not set \(setting.label) to \(value): \(error.localizedDescription)")
            }
            readExposure()
        }
    }

    private func grabFrame() throws {
        let jpeg = try camera.previewJPEG()
        autoreleasepool {
            if let frame = processor.process(jpeg: jpeg) { onFrame(frame) }
        }
    }

    /// The camera answers "busy" while it is focusing; keep live view flowing and retry.
    private func set(_ name: String, _ value: String) throws {
        for _ in 0..<40 {
            do {
                try camera.set(name, value)
                return
            } catch let error as GPhotoError where error.code == GP_ERROR_CAMERA_BUSY {
                try grabFrame()
            }
        }
        throw CameraError("the camera stayed busy")
    }

    private func releaseAutofocus() {
        guard autofocusReleaseAt != nil else { return }
        autofocusReleaseAt = nil
        try? set("autofocusdrive", "0")
    }

    private func moveFrame(to point: CGPoint) throws {
        let (x, y) = FrameGeometry.topLeft(point)
        try set("eoszoomposition", "\(x),\(y)")
        try grabFrame()  // give the camera a moment to move the frame
    }

    private func focusNow(at point: CGPoint) {
        releaseAutofocus()  // finish any focus that is still running
        status("Focusing…")
        do {
            try moveFrame(to: point)
            zoomState.point = point
            try set("autofocusdrive", "1")
            // Autofocus runs on the camera while live view keeps streaming. Setting
            // autofocusdrive back to 0 cancels it, so wait before releasing.
            autofocusReleaseAt = Date().addingTimeInterval(Self.autofocusSeconds)
        } catch {
            status("Focus failed: \(error.localizedDescription). Check the lens switch is on AF.")
        }
    }

    private func zoomNow(_ level: Int, around point: CGPoint) throws {
        releaseAutofocus()
        if level != 1 { try moveFrame(to: point) }
        try set("eoszoom", level == 1 ? "1" : "5")  // 10x is cropped from 5x, see FrameProcessor
        zoomState = (level, point)
        status(level == 1 ? "Zoom 1×." : "Zoom \(level)×. Click to focus at that spot.")
    }

    private func nudgeNow(_ step: FocusStep) {
        releaseAutofocus()
        do {
            try set("manualfocusdrive", "\(step.direction.rawValue) \(step.size.rawValue)")
            try grabFrame()
            try set("manualfocusdrive", "None")
            status("Focus moved \(step.direction == .near ? "nearer" : "farther") (\(step.size.name) step).")
        } catch {
            status("Could not move focus: \(error.localizedDescription). Check the lens switch is on AF.")
        }
    }

    private func captureNow(inverted: Bool) {
        releaseAutofocus()
        status("Taking photo…")
        var saved: [URL] = []
        do {
            var files = [try camera.capture()]
            // With RAW + JPEG the camera reports the second file as an event.
            let end = Date().addingTimeInterval(1.5)
            while Date() < end {
                if let file = try camera.waitForFile(milliseconds: 100) { files.append(file) }
            }
            try FileManager.default.createDirectory(at: Self.photosFolder, withIntermediateDirectories: true)
            let formatter = DateFormatter()
            formatter.locale = Locale(identifier: "en_US_POSIX")
            formatter.dateFormat = "yyyyMMdd_HHmmss"
            let stamp = formatter.string(from: Date())
            for file in files {
                let ext = (file.name as NSString).pathExtension.uppercased()
                let url = Self.freeURL("IMG_\(stamp)", ext.isEmpty ? "JPG" : ext)
                try camera.download(file, to: url.path)
                saved.append(url)
            }
            status("Saved \(saved.map(\.lastPathComponent).joined(separator: ", ")) to Pictures/5D Mark III.")
        } catch {
            status("Could not take the photo: \(error.localizedDescription). "
                + "If the lens is on AF, the camera may not have been able to focus.")
        }
        onEvent(.captureFinished(saved))
        // With RAW + JPEG, the JPEG is the better start.
        if inverted, let photo = saved.first(where: { $0.pathExtension == "JPG" }) ?? saved.first { makeCopy(of: photo) }
        // Live view restarts unmagnified after a shot; put the zoom back.
        if zoomState.level != 1 { try? zoomNow(zoomState.level, around: zoomState.point) }
    }

    private func makeCopy(of photo: URL) {
        Self.copies.async { [onEvent] in
            do {
                let copy = try autoreleasepool { try InvertedCopy.save(photo) }
                onEvent(.copyFinished(copy))
                onEvent(.status("Saved \(photo.lastPathComponent) and \(copy.lastPathComponent)."))
            } catch {
                onEvent(.status("Saved \(photo.lastPathComponent), but could not make the inverted copy: "
                    + error.localizedDescription))
            }
        }
    }

    static func freeURL(_ base: String, _ ext: String, in folder: URL = CameraEngine.photosFolder) -> URL {
        var url = folder.appendingPathComponent("\(base).\(ext)")
        var n = 2
        while FileManager.default.fileExists(atPath: url.path) {
            url = folder.appendingPathComponent("\(base)_\(n).\(ext)")
            n += 1
        }
        return url
    }

    private func readExposure() {
        var info = ExposureInfo(mode: (try? camera.choices("autoexposuremode").value) ?? "?", settings: [:])
        for setting in ExposureSetting.allCases {
            if let (value, choices) = try? camera.choices(setting.rawValue) {
                info.settings[setting] = .init(value: value, choices: choices)
            }
        }
        onEvent(.exposure(info))
    }
}
