import Foundation

/// Small blocking HTTP client for the upload thread. Redirects are not followed,
/// because a signed request is only valid for the address it was signed for.
final class HTTPClient: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    static let shared = HTTPClient()
    private lazy var session: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 60
        return URLSession(configuration: config, delegate: self, delegateQueue: nil)
    }()

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }

    private final class Box: @unchecked Sendable { var result: Result<(Data, HTTPURLResponse), Error>? }

    func send(_ request: URLRequest, file: URL? = nil) throws -> (Data, HTTPURLResponse) {
        let box = Box(), done = DispatchSemaphore(value: 0)
        let handler: @Sendable (Data?, URLResponse?, Error?) -> Void = { data, response, error in
            if let response = response as? HTTPURLResponse {
                box.result = .success((data ?? Data(), response))
            } else {
                box.result = .failure(error ?? CameraError("no response"))
            }
            done.signal()
        }
        let task = file.map { session.uploadTask(with: request, fromFile: $0, completionHandler: handler) }
            ?? session.dataTask(with: request, completionHandler: handler)
        task.resume()
        done.wait()
        return try box.result!.get()
    }
}

extension String {
    /// RFC 3986 percent-encoding, as AWS signatures require. Keeps "/" when asked to.
    func percentEncoded(keepSlash: Bool) -> String {
        utf8.map { byte in
            switch byte {
            case UInt8(ascii: "A")...UInt8(ascii: "Z"), UInt8(ascii: "a")...UInt8(ascii: "z"),
                 UInt8(ascii: "0")...UInt8(ascii: "9"), UInt8(ascii: "-"), UInt8(ascii: "."),
                 UInt8(ascii: "_"), UInt8(ascii: "~"): String(UnicodeScalar(byte))
            case UInt8(ascii: "/") where keepSlash: "/"
            default: String(format: "%%%02X", byte)
            }
        }.joined()
    }

    /// Text of the first <tag>…</tag> in a small XML reply.
    func xmlText(_ tag: String) -> String? {
        guard let open = range(of: "<\(tag)>"), let close = range(of: "</\(tag)>", range: open.upperBound..<endIndex)
        else { return nil }
        return String(self[open.upperBound..<close.lowerBound])
    }
}

func remoteName(prefix: String, file: URL) -> String {
    let folder = prefix.trimmingCharacters(in: CharacterSet(charactersIn: "/ "))
    return folder.isEmpty ? file.lastPathComponent : "\(folder)/\(file.lastPathComponent)"
}
