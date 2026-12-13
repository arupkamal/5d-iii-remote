// Command-line check of CameraKit on a real camera, without the app's window.
//   enginetest camera <folder for snapshots> [--photo]
// Or of the inverted copy, which is saved next to the photo:
//   enginetest invert <photo.CR2 or photo.JPG>
// Or of the uploads, with settings (same format as uploads.json) read from a file:
//   enginetest upload <s3|gcs|ftp> <settings.json> <file>     (secret in $UPLOAD_SECRET)
import CameraKit
import Foundation
import ImageIO
import UniformTypeIdentifiers

setvbuf(stdout, nil, _IOLBF, 0)

func savePNG(_ image: CGImage, _ path: String) {
    let url = URL(fileURLWithPath: path) as CFURL
    guard let out = CGImageDestinationCreateWithURL(url, UTType.png.identifier as CFString, 1, nil) else { return }
    CGImageDestinationAddImage(out, image, nil)
    CGImageDestinationFinalize(out)
}

func testCamera(folder: String, photo: Bool) -> Int32 {
    let start = Date()
    let lock = NSLock()
    nonisolated(unsafe) var frames = 0, last: LiveFrame?, ended = false, live = false, failure: String?
    @Sendable func log(_ text: String) { print(String(format: "%5.1f ", Date().timeIntervalSince(start)) + text) }

    log("USB: \(USBStatus.current())")
    let processor = FrameProcessor()
    let engine = CameraEngine(processor: processor, onFrame: { frame in
        lock.lock(); frames += 1; last = frame; lock.unlock()
    }, onEvent: { event in
        lock.lock(); defer { lock.unlock() }
        switch event {
        case .live: live = true; log("LIVE")
        case .status(let text): log("status: \(text)")
        case .exposure(let info):
            log("exposure: \(info.modeName) " + ExposureSetting.allCases.map {
                "\($0.rawValue)=\(info.settings[$0]?.value ?? "-")(\(info.settings[$0]?.choices.count ?? 0))" }.joined(separator: " "))
        case .captureFinished(let urls): log("captured: \(urls.map(\.path))")
        case .copyFinished(let url): log("inverted copy: \(url.path)")
        case .ended(let error): ended = true; failure = error; log("ended: \(error ?? "normally")")
        }
    })
    func wait(_ seconds: Double) { Thread.sleep(forTimeInterval: seconds) }
    func snapshot(_ name: String) {
        lock.lock(); let frame = last, count = frames; lock.unlock()
        guard let frame else { return log("no frame for \(name)") }
        savePNG(frame.image, "\(folder)/\(name).png")
        log("\(name): frame \(count), \(frame.image.width)x\(frame.image.height), score \(frame.score.map { String(format: "%.1f best %.1f", $0.current, $0.best) } ?? "settling")")
    }
    func zoom(_ level: Int, _ point: CGPoint) {
        processor.resetScore(); processor.setView(zoom: level, focus: point); engine.setZoom(level, around: point)
    }
    engine.start()
    for _ in 0..<200 where !live && !ended { wait(0.1) }
    if live {
        let centre = CGPoint(x: 0.5, y: 0.5)
        wait(3); snapshot("1x")
        engine.focus(at: centre); wait(3.5); snapshot("after_af")
        zoom(5, centre); wait(2.5); snapshot("5x")
        for step in [FocusStep(.near, .big), FocusStep(.far, .big), FocusStep(.near, .small), FocusStep(.far, .small)] {
            engine.nudge(step); wait(1.3); snapshot("\(step.direction)_\(step.size)")
        }
        zoom(10, centre); processor.setPeaking(true, sensitivity: .medium); wait(2.5); snapshot("10x_peaking")
        processor.setPeaking(false, sensitivity: .medium)
        if photo { engine.takePhoto(); wait(8); snapshot("after_photo") }
        zoom(1, centre); wait(2); snapshot("1x_end")
    }
    engine.stop()
    for _ in 0..<60 where !ended { wait(0.1) }
    return live && ended && failure == nil ? 0 : 1
}

func testUpload(_ name: String, settingsFile: String, file: String) -> Int32 {
    do {
        guard let destination = UploadDestination(rawValue: name) else { return 2 }
        let settings = try JSONDecoder().decode(UploadSettings.self, from: Data(contentsOf: URL(fileURLWithPath: settingsFile)))
        let secret = ProcessInfo.processInfo.environment["UPLOAD_SECRET"] ?? ""
        print("test:", try Uploader.test(destination, settings, secret: secret))
        try Uploader.upload(URL(fileURLWithPath: file), to: destination, settings, secret: secret)
        print("upload: ok")
        return 0
    } catch {
        print("failed:", Uploader.short(error))
        return 1
    }
}

func testInvert(_ file: String) -> Int32 {
    do {
        print("saved:", try InvertedCopy.save(URL(fileURLWithPath: file)).path)
        return 0
    } catch {
        print("failed:", error.localizedDescription)
        return 1
    }
}

let arguments = CommandLine.arguments
switch arguments.dropFirst().first {
case "camera" where arguments.count >= 3:
    exit(testCamera(folder: arguments[2], photo: arguments.contains("--photo")))
case "invert" where arguments.count == 3:
    exit(testInvert(arguments[2]))
case "upload" where arguments.count == 5:
    exit(testUpload(arguments[2], settingsFile: arguments[3], file: arguments[4]))
default:
    print("usage: enginetest camera <snapshot folder> [--photo]\n       enginetest invert <photo>\n       enginetest upload <s3|gcs|ftp> <settings.json> <file>")
    exit(2)
}
