import Foundation
import Security

public enum UploadDestination: String, CaseIterable, Identifiable, Sendable {
    case s3, gcs, ftp
    public var id: String { rawValue }
    public var label: String {
        switch self {
        case .s3: "Amazon S3"
        case .gcs: "Google Cloud Storage"
        case .ftp: "FTP"
        }
    }
    /// Keychain account holding this destination's secret.
    var secretAccount: String? {
        switch self {
        case .s3: "s3_secret_access_key"
        case .gcs: nil
        case .ftp: "ftp_password"
        }
    }
}

/// Saved as JSON, in the same file and format as the Python version of the app.
public struct UploadSettings: Codable, Equatable, Sendable {
    public struct S3: Codable, Equatable, Sendable {
        public var enabled = false, bucket = "", prefix = "", region = "", accessKeyID = "", endpointURL = ""
        enum CodingKeys: String, CodingKey {
            case enabled, bucket, prefix, region, accessKeyID = "access_key_id", endpointURL = "endpoint_url"
        }
    }
    public struct GCS: Codable, Equatable, Sendable {
        public var enabled = false, bucket = "", prefix = "", credentialsFile = ""
        enum CodingKeys: String, CodingKey { case enabled, bucket, prefix, credentialsFile = "credentials_file" }
    }
    public struct FTP: Codable, Equatable, Sendable {
        public var enabled = false, host = "", port = 21, username = "", remoteDir = "", tls = true
        enum CodingKeys: String, CodingKey { case enabled, host, port, username, remoteDir = "remote_dir", tls }
    }

    public var s3 = S3(), gcs = GCS(), ftp = FTP()
    public init() {}

    public static let folder = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Library/Application Support/5D III Remote", isDirectory: true)
    static let file = folder.appendingPathComponent("uploads.json")

    public static func load() -> UploadSettings {
        guard let data = try? Data(contentsOf: file),
              let settings = try? JSONDecoder().decode(UploadSettings.self, from: data) else { return .init() }
        return settings
    }

    public func save() throws {
        try FileManager.default.createDirectory(at: Self.folder, withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(self).write(to: Self.file, options: .atomic)
    }

    public var enabled: [UploadDestination] {
        UploadDestination.allCases.filter {
            switch $0 {
            case .s3: s3.enabled
            case .gcs: gcs.enabled
            case .ftp: ftp.enabled
            }
        }
    }

    /// What is still missing for this destination, if anything.
    func problem(_ destination: UploadDestination) -> String? {
        switch destination {
        case .s3: s3.bucket.isEmpty ? "enter a bucket name" : nil
        case .gcs: gcs.bucket.isEmpty ? "enter a bucket name" : nil
        case .ftp: ftp.host.isEmpty ? "enter the server address" : nil
        }
    }
}

/// Passwords and secret keys live in the macOS Keychain, never in the settings file.
public enum Secrets {
    private static let service = "5D III Remote"

    private static func query(_ account: String) -> [CFString: Any] {
        [kSecClass: kSecClassGenericPassword, kSecAttrService: service, kSecAttrAccount: account]
    }

    public static func get(_ destination: UploadDestination) -> String {
        guard let account = destination.secretAccount else { return "" }
        var q = query(account)
        q[kSecReturnData] = true
        var result: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &result) == errSecSuccess, let data = result as? Data else { return "" }
        return String(decoding: data, as: UTF8.self)
    }

    public static func set(_ destination: UploadDestination, _ value: String) throws {
        guard let account = destination.secretAccount else { return }
        let q = query(account)
        var status: OSStatus
        if value.isEmpty {
            status = SecItemDelete(q as CFDictionary)
            if status == errSecItemNotFound { status = errSecSuccess }
        } else {
            let data = [kSecValueData: Data(value.utf8)] as CFDictionary
            status = SecItemUpdate(q as CFDictionary, data)
            if status == errSecItemNotFound {
                status = SecItemAdd(q.merging([kSecValueData: Data(value.utf8)]) { $1 } as CFDictionary, nil)
            }
        }
        if status != errSecSuccess {
            throw CameraError("Keychain: \(SecCopyErrorMessageString(status, nil) as String? ?? "error \(status)")")
        }
    }
}
