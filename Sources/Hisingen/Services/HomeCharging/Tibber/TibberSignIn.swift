import AppKit
import Foundation
import Network

/// The browser half of the Tibber sign-in: opens the authorize page and waits on this Mac, on the
/// loopback interface only, for Tibber to send the browser back with a code.
@MainActor
final class TibberSignIn {
    private var listener: NWListener?
    private var continuation: CheckedContinuation<String, any Error>?
    private var timeout: Task<Void, Never>?

    func code(clientID: String, state: String, verifier: String) async throws -> String {
        cancel()
        let parameters = NWParameters.tcp
        parameters.requiredInterfaceType = .loopback
        parameters.allowLocalEndpointReuse = true
        let listener = try NWListener(using: parameters, on: 8976)
        self.listener = listener
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                self.continuation = continuation
                listener.newConnectionHandler = { [weak self] connection in
                    connection.start(queue: .main)
                    connection.receive(minimumIncompleteLength: 1, maximumLength: 8_192) { [weak self] data, _, _, _ in
                        let request = data.map { String(decoding: $0, as: UTF8.self) } ?? ""
                        let answer = Self.answer(to: request, state: state)
                        let status = answer == nil ? "404 Not Found" : "200 OK"
                        let body = answer == nil ? "" : "Hisingen: you can close this tab."
                        let reply = "HTTP/1.1 \(status)\r\nContent-Type: text/plain; charset=utf-8\r\n"
                            + "Content-Length: \(body.utf8.count)\r\nConnection: close\r\n\r\n\(body)"
                        connection.send(content: Data(reply.utf8), completion: .contentProcessed { _ in connection.cancel() })
                        guard let answer else { return }
                        Task { @MainActor [weak self] in self?.finish(answer) }
                    }
                }
                listener.stateUpdateHandler = { [weak self] status in
                    guard case .failed = status else { return }
                    Task { @MainActor [weak self] in self?.finish(.failure(TibberDataError.signInRefused)) }
                }
                listener.start(queue: .main)
                timeout = Task { [weak self] in
                    try? await Task.sleep(for: .seconds(300))
                    guard !Task.isCancelled else { return }
                    self?.finish(.failure(TibberDataError.signInRefused))
                }
                NSWorkspace.shared.open(TibberDataClient.authorizeURL(clientID: clientID, state: state, verifier: verifier))
            }
        } onCancel: {
            Task { @MainActor [weak self] in self?.cancel() }
        }
    }

    func cancel() {
        finish(.failure(CancellationError()))
    }

    private func finish(_ result: Result<String, any Error>) {
        timeout?.cancel()
        timeout = nil
        listener?.cancel()
        listener = nil
        continuation?.resume(with: result)
        continuation = nil
    }

    /// The code or refusal in the request line, or `nil` for a request that is not this sign-in.
    nonisolated static func answer(to request: String, state: String) -> Result<String, any Error>? {
        let parts = request.prefix { $0 != "\r" && $0 != "\n" }.split(separator: " ")
        guard parts.count >= 2, parts[0] == "GET",
              let components = URLComponents(string: "http://localhost" + parts[1]),
              components.path == "/tibber/callback",
              components.queryItems?.first(where: { $0.name == "state" })?.value == state else { return nil }
        guard let code = components.queryItems?.first(where: { $0.name == "code" })?.value else {
            return .failure(TibberDataError.signInRefused)
        }
        return .success(code)
    }
}
