import Foundation

/// Stops a server's redirect from carrying a secret to another host.
///
/// URLSession copies custom headers such as `vcc-api-key` onto the request it builds for a
/// redirect, and a 307 or 308 repeats the body as well. None of the services this app signs in to
/// needs that, so such a redirect is refused and the caller sees the 3xx answer as a failure.
final class CredentialRedirectGuard: NSObject, URLSessionTaskDelegate, Sendable {
    /// A WebSocket sends its token after the handshake, where no header shows it. Every change of
    /// host is refused there.
    private let refusesEveryHostChange: Bool

    init(refusesEveryHostChange: Bool = false) {
        self.refusesEveryHostChange = refusesEveryHostChange
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        let allowed = Self.allows(request, redirectedFrom: task.originalRequest,
                                  refusesEveryHostChange: refusesEveryHostChange)
        completionHandler(allowed ? request : nil)
    }

    static let credentialHeaders = [
        "Authorization", "X-Authorization", "X-PolestarId-Authorization", "vcc-api-key", "auth-token", "x-api-key"
    ]

    static func allows(_ request: URLRequest, redirectedFrom original: URLRequest?,
                       refusesEveryHostChange: Bool = false) -> Bool {
        guard let from = original?.url, let to = request.url else { return false }
        if staysOnOrigin(from: from, to: to) { return true }
        if refusesEveryHostChange { return false }
        let resendsBody = !["GET", "HEAD"].contains(request.httpMethod?.uppercased() ?? "GET")
        let carriesCredential = credentialHeaders.contains {
            original?.value(forHTTPHeaderField: $0) != nil || request.value(forHTTPHeaderField: $0) != nil
        }
        return !resendsBody && !carriesCredential
    }

    /// The same host and port, or the same host moving up from plain HTTP to TLS.
    private static func staysOnOrigin(from: URL, to: URL) -> Bool {
        guard let host = from.host?.lowercased(), host == to.host?.lowercased(),
              let source = from.scheme?.lowercased(), let target = to.scheme?.lowercased() else { return false }
        let upgrades = (source == "http" && target == "https") || (source == "ws" && target == "wss")
        return upgrades || (source == target && from.port == to.port)
    }
}
