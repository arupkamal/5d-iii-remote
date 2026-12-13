import Foundation

/// Uploads photos one at a time in the background, so live view keeps running.
public final class Uploader: @unchecked Sendable {
    private let queue = DispatchQueue(label: "uploads", qos: .utility)
    private let lock = NSLock()
    private var jobs = 0

    public init() {}

    public var isBusy: Bool {
        lock.lock()
        defer { lock.unlock() }
        return jobs > 0
    }

    private func count(_ change: Int) {
        lock.lock()
        jobs += change
        lock.unlock()
    }

    /// `onStatus` runs on the upload thread; `failed` is true if any destination failed.
    public func upload(_ files: [URL], onStatus: @escaping @Sendable (_ text: String, _ failed: Bool) -> Void) {
        guard !files.isEmpty, !UploadSettings.load().enabled.isEmpty else { return }
        count(1)
        queue.async {
            let settings = UploadSettings.load()  // pick up changes made since the photo was taken
            var results: [String] = [], failed = false
            for destination in settings.enabled {
                onStatus("Uploading to \(destination.label)…", false)
                do {
                    let secret = Secrets.get(destination)
                    for file in files { try Self.upload(file, to: destination, settings, secret: secret) }
                    results.append("\(destination.label) ✓")
                } catch {
                    failed = true
                    results.append("\(destination.label) failed (\(Self.short(error)))")
                }
            }
            let names = files.map(\.lastPathComponent).joined(separator: ", ")
            self.count(-1)
            onStatus("\(names): " + results.joined(separator: "; "), failed)
        }
    }

    public static func upload(_ file: URL, to destination: UploadDestination, _ settings: UploadSettings, secret: String) throws {
        if let problem = settings.problem(destination) { throw CameraError(problem) }
        switch destination {
        case .s3: try S3Client(settings.s3, secret: secret).upload(file, key: remoteName(prefix: settings.s3.prefix, file: file))
        case .gcs: try GCSClient(settings: settings.gcs).upload(file, name: remoteName(prefix: settings.gcs.prefix, file: file))
        case .ftp: try FTPClient(settings: settings.ftp, password: secret).upload(file)
        }
    }

    /// Checks sign-in and that the bucket or folder is reachable. Blocks: call off the main thread.
    public static func test(_ destination: UploadDestination, _ settings: UploadSettings, secret: String) throws -> String {
        if let problem = settings.problem(destination) { throw CameraError(problem) }
        switch destination {
        case .s3:
            try S3Client(settings.s3, secret: secret).test()
            return "Connected to bucket \(settings.s3.bucket)."
        case .gcs:
            try GCSClient(settings: settings.gcs).test()
            return "Connected to bucket \(settings.gcs.bucket)."
        case .ftp:
            let folderExists = try FTPClient(settings: settings.ftp, password: secret).test()
            return "Signed in to \(settings.ftp.host)."
                + (folderExists ? "" : " The folder is not there yet; the first upload will try to create it.")
        }
    }

    public static func short(_ error: Error) -> String {
        let text = error.localizedDescription
        return text.count <= 160 ? text : text.prefix(157) + "…"
    }
}
