import Foundation

/// FTP and FTPS through the curl that ships with macOS (the system frameworks
/// cannot upload over encrypted FTP). Everything, the password included, goes to
/// curl over standard input, so it never shows up in the list of running processes.
struct FTPClient {
    let settings: UploadSettings.FTP
    let password: String

    private struct FolderMissing: LocalizedError {
        var errorDescription: String? { "the remote folder does not exist or is not allowed" }
    }

    /// Signs in; returns false if the folder is not there yet (uploading creates it).
    func test() throws -> Bool {
        do { try run(["list-only"], url: folderURL()) } catch is FolderMissing { return false }
        return true
    }

    func upload(_ file: URL) throws {
        try run(["ftp-create-dirs", "upload-file = \(Self.quote(file.path))"],
                url: folderURL() + file.lastPathComponent.percentEncoded(keepSlash: false))
    }

    private func folderURL() -> String {
        let dir = settings.remoteDir
        let parts = dir.split(separator: "/").map { String($0).percentEncoded(keepSlash: false) }
        // "%2F" means "from the server's root" instead of the login folder.
        let root = dir.hasPrefix("/") ? "%2F" : ""
        let path = parts.isEmpty ? (root.isEmpty ? "" : root + "/") : root + parts.joined(separator: "/") + "/"
        return "ftp://\(settings.host):\(settings.port)/\(path)"
    }

    private static func quote(_ text: String) -> String {
        let escaped = text.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
            .replacingOccurrences(of: "\n", with: "\\n").replacingOccurrences(of: "\r", with: "\\r")
        return "\"\(escaped)\""
    }

    private func run(_ options: [String], url: String) throws {
        let name = settings.username.isEmpty ? "anonymous" : settings.username
        var config = ["silent", "show-error", "globoff", "connect-timeout = 30", "speed-limit = 1", "speed-time = 60",
                      "url = \(Self.quote(url))", "user = \(Self.quote("\(name):\(password)"))"] + options
        if settings.tls { config.append("ssl-reqd") }  // encrypt login and files, and verify the server

        let curl = Process(), input = Pipe(), errors = Pipe()
        curl.executableURL = URL(fileURLWithPath: "/usr/bin/curl")
        curl.arguments = ["--disable", "--config", "-"]
        curl.standardInput = input
        curl.standardOutput = FileHandle.nullDevice
        curl.standardError = errors
        try curl.run()
        try input.fileHandleForWriting.write(contentsOf: Data(config.joined(separator: "\n").utf8))
        try input.fileHandleForWriting.close()
        let message = String(decoding: errors.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        curl.waitUntilExit()
        switch curl.terminationStatus {
        case 0: return
        case 6: throw CameraError("server not found")
        case 7, 28: throw CameraError("could not reach the server")
        case 9: throw FolderMissing()
        case 60: throw CameraError("the server's security certificate could not be verified")
        case 64: throw CameraError("the server does not support encrypted FTP (FTPS)")
        case 67: throw CameraError("wrong username or password")
        default:
            let text = message.trimmingCharacters(in: .whitespacesAndNewlines)
            throw CameraError(text.isEmpty ? "curl error \(curl.terminationStatus)" : text)
        }
    }
}
