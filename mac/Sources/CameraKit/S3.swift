import CryptoKit
import Foundation

/// Amazon S3 (and compatible services) using AWS Signature Version 4.
struct S3Client {
    struct Credentials {
        var keyID: String, secret: String, token: String?
    }

    let settings: UploadSettings.S3
    let credentials: Credentials
    var region: String

    init(_ settings: UploadSettings.S3, secret: String) throws {
        self.settings = settings
        let profile = AWSProfile()
        if !settings.accessKeyID.isEmpty {
            guard !secret.isEmpty else { throw CameraError("enter the secret access key") }
            credentials = Credentials(keyID: settings.accessKeyID, secret: secret, token: nil)
        } else if let found = profile.credentials {
            credentials = found
        } else {
            throw CameraError("no access key entered, and no keys found in ~/.aws/credentials")
        }
        region = !settings.region.isEmpty ? settings.region : profile.region ?? "us-east-1"
    }

    func test() throws { _ = try perform("HEAD", key: "", file: nil) }
    func upload(_ file: URL, key: String) throws { _ = try perform("PUT", key: key, file: file) }

    private func perform(_ method: String, key: String, file: URL?) throws -> Data {
        var client = self
        for attempt in 0..<2 {
            let hash: String
            if let file {
                hash = Self.hex(SHA256.hash(data: try Data(contentsOf: file, options: .mappedIfSafe)))
            } else {
                hash = Self.hex(SHA256.hash(data: Data()))
            }
            let request = try client.signedRequest(method, key: key, payloadHash: hash, date: Date())
            let (body, response) = try HTTPClient.shared.send(request, file: file)
            if (200..<300).contains(response.statusCode) { return body }
            if attempt == 0, let actual = response.value(forHTTPHeaderField: "x-amz-bucket-region"),
               actual != client.region {
                client.region = actual  // the bucket lives elsewhere: sign again for its region
                continue
            }
            let text = String(decoding: body, as: UTF8.self)
            if let message = text.xmlText("Message") ?? text.xmlText("Code") { throw CameraError(message) }
            switch response.statusCode {
            case 403: throw CameraError("access denied: check the keys and the bucket's permissions")
            case 404: throw CameraError("bucket not found")
            default: throw CameraError("the server answered HTTP \(response.statusCode)")
            }
        }
        throw CameraError("could not find the bucket's region")
    }

    private func url(key: String) throws -> URL {
        let path = key.percentEncoded(keepSlash: true)
        let bucket = settings.bucket
        let text: String
        if !settings.endpointURL.isEmpty {
            var base = settings.endpointURL
            while base.hasSuffix("/") { base.removeLast() }
            text = "\(base)/\(bucket.percentEncoded(keepSlash: false))" + (path.isEmpty ? "" : "/\(path)")
        } else if bucket.contains(".") {
            // Dots in the name break the certificate of the bucket.s3… address.
            text = "https://s3.\(region).amazonaws.com/\(bucket)" + (path.isEmpty ? "" : "/\(path)")
        } else {
            text = "https://\(bucket).s3.\(region).amazonaws.com/\(path)"
        }
        guard let url = URL(string: text), url.host != nil else { throw CameraError("the endpoint URL or bucket name is not valid") }
        return url
    }

    private func signedRequest(_ method: String, key: String, payloadHash: String, date: Date) throws -> URLRequest {
        let url = try url(key: key)
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(identifier: "UTC")
        formatter.dateFormat = "yyyyMMdd'T'HHmmss'Z'"
        let stamp = formatter.string(from: date), day = String(stamp.prefix(8))

        var headers = ["host": url.host! + (url.port.map { ":\($0)" } ?? ""),
                       "x-amz-content-sha256": payloadHash, "x-amz-date": stamp]
        if let token = credentials.token { headers["x-amz-security-token"] = token }
        let names = headers.keys.sorted()
        let signed = names.joined(separator: ";")
        let path = url.path(percentEncoded: true)
        let canonical = [method, path.isEmpty ? "/" : path, "",
                         names.map { "\($0):\(headers[$0]!)\n" }.joined(), signed, payloadHash].joined(separator: "\n")
        let scope = "\(day)/\(region)/s3/aws4_request"
        let toSign = ["AWS4-HMAC-SHA256", stamp, scope, Self.hex(SHA256.hash(data: Data(canonical.utf8)))].joined(separator: "\n")
        var signingKey = SymmetricKey(data: Data("AWS4\(credentials.secret)".utf8))
        for part in [day, region, "s3", "aws4_request"] {
            signingKey = SymmetricKey(data: Data(HMAC<SHA256>.authenticationCode(for: Data(part.utf8), using: signingKey)))
        }
        let signature = Self.hex(HMAC<SHA256>.authenticationCode(for: Data(toSign.utf8), using: signingKey))

        var request = URLRequest(url: url)
        request.httpMethod = method
        for (name, value) in headers where name != "host" { request.setValue(value, forHTTPHeaderField: name) }
        request.setValue("AWS4-HMAC-SHA256 Credential=\(credentials.keyID)/\(scope), SignedHeaders=\(signed), Signature=\(signature)",
                         forHTTPHeaderField: "Authorization")
        return request
    }

    private static func hex<S: Sequence>(_ bytes: S) -> String where S.Element == UInt8 {
        bytes.map { String(format: "%02x", $0) }.joined()
    }
}

/// Keys and region saved by `aws configure`. Single sign-on profiles are not supported.
private struct AWSProfile {
    var credentials: S3Client.Credentials?
    var region: String?

    init() {
        let name = ProcessInfo.processInfo.environment["AWS_PROFILE"] ?? "default"
        let keys = Self.section(name, in: ".aws/credentials")
        let config = Self.section(name == "default" ? name : "profile \(name)", in: ".aws/config")
        if let id = keys["aws_access_key_id"], let secret = keys["aws_secret_access_key"] {
            credentials = .init(keyID: id, secret: secret, token: keys["aws_session_token"])
        }
        region = config["region"] ?? keys["region"]
    }

    private static func section(_ name: String, in file: String) -> [String: String] {
        let url = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(file)
        guard let text = try? String(contentsOf: url, encoding: .utf8) else { return [:] }
        var inside = false, values: [String: String] = [:]
        for line in text.split(whereSeparator: \.isNewline).map({ $0.trimmingCharacters(in: .whitespaces) }) {
            if line.hasPrefix("[") {
                inside = line.trimmingCharacters(in: CharacterSet(charactersIn: "[] ")) == name
            } else if inside, !line.hasPrefix("#"), let equals = line.firstIndex(of: "=") {
                values[line[..<equals].trimmingCharacters(in: .whitespaces).lowercased()] =
                    line[line.index(after: equals)...].trimmingCharacters(in: .whitespaces)
            }
        }
        return values
    }
}
