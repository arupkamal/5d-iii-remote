import Foundation
import Security

/// Google Cloud Storage, signed in with a service account key file or the
/// credentials saved by `gcloud auth application-default login`.
struct GCSClient {
    private struct Key: Decodable {
        var type: String?
        var client_email: String?, private_key: String?, token_uri: String?
        var client_id: String?, client_secret: String?, refresh_token: String?
    }
    private struct Token: Decodable { var access_token: String }

    let settings: UploadSettings.GCS
    /// Replaceable so tests can use a local server.
    static let server = ProcessInfo.processInfo.environment["STORAGE_TEST_SERVER"] ?? "https://storage.googleapis.com"

    func test() throws {
        try send("GET", "/storage/v1/b/\(bucket)/o?maxResults=1", file: nil)
    }

    func upload(_ file: URL, name: String) throws {
        try send("POST", "/upload/storage/v1/b/\(bucket)/o?uploadType=media&name=\(name.percentEncoded(keepSlash: false))", file: file)
    }

    private var bucket: String { settings.bucket.percentEncoded(keepSlash: false) }

    private func send(_ method: String, _ path: String, file: URL?) throws {
        guard let url = URL(string: Self.server + path) else { throw CameraError("the bucket name is not valid") }
        var request = URLRequest(url: url)
        request.httpMethod = method
        request.setValue("Bearer \(try accessToken())", forHTTPHeaderField: "Authorization")
        if file != nil { request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type") }
        let (body, response) = try HTTPClient.shared.send(request, file: file)
        guard (200..<300).contains(response.statusCode) else { throw CameraError(Self.message(body, response)) }
    }

    private static func message(_ body: Data, _ response: HTTPURLResponse) -> String {
        let json = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any]
        return (json?["error"] as? [String: Any])?["message"] as? String
            ?? json?["error_description"] as? String ?? json?["error"] as? String
            ?? "Google answered HTTP \(response.statusCode)"
    }

    private func accessToken() throws -> String {
        let path = settings.credentialsFile.isEmpty ? "~/.config/gcloud/application_default_credentials.json"
            : settings.credentialsFile
        guard let data = FileManager.default.contents(atPath: (path as NSString).expandingTildeInPath) else {
            throw CameraError(settings.credentialsFile.isEmpty
                ? "choose a service account key file, or run: gcloud auth application-default login"
                : "cannot read the key file")
        }
        guard let key = try? JSONDecoder().decode(Key.self, from: data) else { throw CameraError("the key file is not a Google JSON key") }
        let tokenURI = key.token_uri ?? "https://oauth2.googleapis.com/token"
        let form: [(String, String)]
        if let email = key.client_email, let pem = key.private_key {
            form = [("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
                    ("assertion", try Self.assertion(email: email, pem: pem, audience: tokenURI))]
        } else if let id = key.client_id, let secret = key.client_secret, let refresh = key.refresh_token {
            form = [("grant_type", "refresh_token"), ("client_id", id), ("client_secret", secret), ("refresh_token", refresh)]
        } else {
            throw CameraError("this kind of Google credential file is not supported; use a service account key")
        }
        guard let url = URL(string: tokenURI) else { throw CameraError("the key file has a bad token address") }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data(form.map { "\($0)=\($1.percentEncoded(keepSlash: false))" }.joined(separator: "&").utf8)
        let (body, response) = try HTTPClient.shared.send(request)
        guard response.statusCode == 200, let token = try? JSONDecoder().decode(Token.self, from: body) else {
            throw CameraError("Google sign-in failed: \(Self.message(body, response))")
        }
        return token.access_token
    }

    /// The signed note (JWT) that a service account trades for an access token.
    private static func assertion(email: String, pem: String, audience: String) throws -> String {
        let now = Int(Date().timeIntervalSince1970)
        let claims: [String: Any] = ["iss": email, "aud": audience, "iat": now, "exp": now + 3600,
                                     "scope": "https://www.googleapis.com/auth/devstorage.read_write"]
        func base64URL(_ data: Data) -> String {
            data.base64EncodedString().replacingOccurrences(of: "+", with: "-")
                .replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
        }
        let head = base64URL(Data(#"{"alg":"RS256","typ":"JWT"}"#.utf8))
        let body = base64URL(try JSONSerialization.data(withJSONObject: claims))
        let base64 = pem.split(whereSeparator: \.isNewline).filter { !$0.hasPrefix("-----") }.joined()
        guard let der = Data(base64Encoded: base64), let pkcs1 = innerKey(der),
              let key = SecKeyCreateWithData(pkcs1 as CFData, [kSecAttrKeyType: kSecAttrKeyTypeRSA,
                                                               kSecAttrKeyClass: kSecAttrKeyClassPrivate] as CFDictionary, nil),
              let signature = SecKeyCreateSignature(key, .rsaSignatureMessagePKCS1v15SHA256,
                                                    Data("\(head).\(body)".utf8) as CFData, nil) as Data? else {
            throw CameraError("the private key in the key file is not valid")
        }
        return "\(head).\(body).\(base64URL(signature))"
    }

    /// Google's keys are PKCS#8: SEQUENCE { version, algorithm, OCTET STRING { RSA key } }.
    /// The Security framework wants just the RSA key inside.
    private static func innerKey(_ der: Data) -> Data? {
        let bytes = [UInt8](der)
        func element(_ at: Int) -> (tag: UInt8, body: Range<Int>)? {
            guard at + 1 < bytes.count else { return nil }
            var length = Int(bytes[at + 1]), start = at + 2
            if length >= 0x80 {
                let count = length & 0x7F
                guard count <= 4, start + count <= bytes.count else { return nil }
                length = bytes[start..<(start + count)].reduce(0) { $0 << 8 | Int($1) }
                start += count
            }
            guard start + length <= bytes.count else { return nil }
            return (bytes[at], start..<(start + length))
        }
        guard let outer = element(0), outer.tag == 0x30, let version = element(outer.body.lowerBound),
              let second = element(version.body.upperBound) else { return nil }
        if second.tag == 0x02 { return der }  // already a bare RSA key
        guard let inner = element(second.body.upperBound), inner.tag == 0x04 else { return nil }
        return Data(bytes[inner.body])
    }
}
