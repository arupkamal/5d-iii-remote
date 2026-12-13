import CGPhoto2
import Foundation

/// An error code returned by libgphoto2.
struct GPhotoError: LocalizedError {
    let code: Int32
    var errorDescription: String? { "\(String(cString: gp_result_as_string(code))) (\(code))" }
}

struct CameraError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

@discardableResult
private func check(_ result: Int32) throws -> Int32 {
    if result < 0 { throw GPhotoError(code: result) }
    return result
}

/// Thin wrapper around one libgphoto2 camera. Not thread safe: use it from one thread.
final class GPhotoCamera {
    struct FilePath {
        let folder: String
        let name: String
    }

    private var camera: UnsafeMutablePointer<Camera>?
    private let context: OpaquePointer?

    /// Connects to the first camera found.
    init() throws {
        context = gp_context_new()
        do {
            try check(gp_camera_new(&camera))
            try check(gp_camera_init(camera, context))
        } catch {
            if let camera { gp_camera_unref(camera) }
            if let context { gp_context_unref(context) }
            camera = nil
            throw error
        }
    }

    /// Releases the camera. Do not use the object afterwards.
    func close() {
        guard let camera else { return }
        gp_camera_exit(camera, context)
        gp_camera_unref(camera)
        gp_context_unref(context)
        self.camera = nil
    }

    private func withWidget<T>(_ name: String, _ body: (OpaquePointer) throws -> T) throws -> T {
        var widget: OpaquePointer?
        try check(gp_camera_get_single_config(camera, name, &widget, context))
        guard let widget else { throw GPhotoError(code: GP_ERROR) }
        defer { gp_widget_free(widget) }
        return try body(widget)
    }

    func set(_ name: String, _ value: String) throws {
        try withWidget(name) { widget in
            var type = GP_WIDGET_TEXT
            try check(gp_widget_get_type(widget, &type))
            if type == GP_WIDGET_TOGGLE {
                var number = Int32(value) ?? 0
                try check(gp_widget_set_value(widget, &number))
            } else {
                try value.withCString { _ = try check(gp_widget_set_value(widget, $0)) }
            }
            try check(gp_camera_set_single_config(camera, name, widget, context))
        }
    }

    /// Current value and allowed choices of a drop-down style setting.
    func choices(_ name: String) throws -> (value: String, choices: [String]) {
        try withWidget(name) { widget in
            var current: UnsafePointer<CChar>?
            try check(gp_widget_get_value(widget, &current))
            let value = current.map { String(cString: $0) } ?? ""
            var list: [String] = []
            for i in 0..<max(gp_widget_count_choices(widget), 0) {
                var choice: UnsafePointer<CChar>?
                if gp_widget_get_choice(widget, i, &choice) >= 0, let choice {
                    list.append(String(cString: choice))
                }
            }
            return (value, list)
        }
    }

    func previewJPEG() throws -> Data {
        var file: OpaquePointer?
        try check(gp_file_new(&file))
        defer { gp_file_unref(file) }
        try check(gp_camera_capture_preview(camera, file, context))
        var bytes: UnsafePointer<CChar>?
        var size: UInt = 0
        try check(gp_file_get_data_and_size(file, &bytes, &size))
        guard let bytes, size > 0 else { return Data() }
        return Data(bytes: bytes, count: Int(size))
    }

    func capture() throws -> FilePath {
        var path = CameraFilePath()
        try check(gp_camera_capture(camera, GP_CAPTURE_IMAGE, &path, context))
        return Self.convert(path)
    }

    /// Waits for a camera event; returns the file if one was added.
    func waitForFile(milliseconds: Int32) throws -> FilePath? {
        var type = GP_EVENT_UNKNOWN
        var data: UnsafeMutableRawPointer?
        try check(gp_camera_wait_for_event(camera, milliseconds, &type, &data, context))
        defer { free(data) }
        guard type == GP_EVENT_FILE_ADDED, let data else { return nil }
        return Self.convert(data.assumingMemoryBound(to: CameraFilePath.self).pointee)
    }

    func download(_ path: FilePath, to destination: String) throws {
        var file: OpaquePointer?
        try check(gp_file_new(&file))
        defer { gp_file_unref(file) }
        try check(gp_camera_file_get(camera, path.folder, path.name, GP_FILE_TYPE_NORMAL, file, context))
        try check(gp_file_save(file, destination))
    }

    private static func convert(_ path: CameraFilePath) -> FilePath {
        func text<T>(_ tuple: T) -> String {
            withUnsafeBytes(of: tuple) { String(decoding: $0.prefix { $0 != 0 }, as: UTF8.self) }
        }
        return FilePath(folder: text(path.folder), name: text(path.name))
    }
}

public enum CameraLibrary {
    /// Points libgphoto2 at the drivers inside the app bundle. Call once, before connecting.
    public static func useBundledDrivers() {
        guard let frameworks = Bundle.main.privateFrameworksPath else { return }
        for (variable, folder) in [("CAMLIBS", "camlibs"), ("IOLIBS", "iolibs")] {
            let path = "\(frameworks)/\(folder)"
            if FileManager.default.fileExists(atPath: path) { setenv(variable, path, 1) }
        }
    }
}
