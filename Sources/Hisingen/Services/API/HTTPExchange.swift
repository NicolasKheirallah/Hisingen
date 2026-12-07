import Foundation
@testable import HisingenDomain

enum HTTPExchange {
    /// Performs one bounded HTTP exchange and records its redacted diagnostic outcome. The
    /// request is never replayed, which keeps this safe for Remote Command POSTs.
    ///
    /// `scope` is required: every exchange has to say which vehicle's log it belongs to, and
    /// account-level traffic has to say `.account` out loud rather than inherit it by omission.
    static func data(
        for request: URLRequest,
        using session: URLSession,
        limit: Int,
        operation: String,
        provider: VehicleBrand,
        scope: VehicleLogScope,
        diagnosticLog: APIDiagnosticLogStore = .shared,
        logicalOperationID: UUID? = nil,
        attempt: Int? = nil,
        // Classifies the response even when the store must not retain its body: an OAuth
        // `error` code, or an expected version-negotiation rejection such as a 406. Returns a
        // short, credential-free label, or nil when there is nothing to classify.
        semanticError: (@Sendable (Data, Int) -> String?)? = nil
    ) async throws -> (Data, HTTPURLResponse) {
        let startedAt = Date()
        let diagnosticProvider: APILogProvider = provider == .polestar ? .polestar : .volvo
        let collector = BoundedResponseCollector(
            limit: limit,
            makeInvalidResponse: { Self.invalidResponse(operation: operation, provider: provider) },
            makeResponseTooLarge: { Self.responseTooLarge(operation: operation, provider: provider) }
        )
        do {
            try Task.checkCancellation()
            let (data, http) = try await collector.run(request: request, using: session)
            await diagnosticLog.record(
                provider: diagnosticProvider, request: request, operation: operation,
                scope: scope, statusCode: http.statusCode, responseBytes: data.count,
                responseData: data, startedAt: startedAt,
                semanticErrorType: semanticError?(data, http.statusCode),
                logicalOperationID: logicalOperationID?.uuidString, attempt: attempt)
            return (data, http)
        } catch {
            let mapped = (error as? URLError).map { Self.network($0, provider: provider) } ?? error
            await diagnosticLog.record(
                provider: diagnosticProvider, request: request, operation: operation,
                scope: scope, statusCode: collector.receivedStatus, startedAt: startedAt, error: mapped,
                logicalOperationID: logicalOperationID?.uuidString, attempt: attempt)
            throw mapped
        }
    }

    /// Accumulates OS-sized `Data` chunks directly from a `URLSessionDataTask` delegate,
    /// cancelling the transfer as soon as `expectedContentLength` or the received byte count
    /// exceeds `limit`. Avoids the per-byte async iterator overhead of `URLSession.AsyncBytes`
    /// (millions of suspensions for multi-megabyte vehicle render images).
    private final class BoundedResponseCollector: NSObject, URLSessionDataDelegate, @unchecked Sendable {
        private let limit: Int
        private let makeInvalidResponse: @Sendable () -> Error
        private let makeResponseTooLarge: @Sendable () -> Error

        private let lock = NSLock()
        private var httpResponse: HTTPURLResponse?
        private var buffer = Data()
        private var overrideError: Error?
        private var continuation: CheckedContinuation<(Data, HTTPURLResponse), Error>?
        private var finished = false

        var receivedStatus: Int? {
            lock.withLock { httpResponse?.statusCode }
        }

        init(
            limit: Int,
            makeInvalidResponse: @escaping @Sendable () -> Error,
            makeResponseTooLarge: @escaping @Sendable () -> Error
        ) {
            self.limit = limit
            self.makeInvalidResponse = makeInvalidResponse
            self.makeResponseTooLarge = makeResponseTooLarge
        }

        func run(request: URLRequest, using session: URLSession) async throws -> (Data, HTTPURLResponse) {
            let task = session.dataTask(with: request)
            task.delegate = self
            return try await withTaskCancellationHandler {
                try await withCheckedThrowingContinuation { continuation in
                    let alreadyCancelled = lock.withLock { () -> Bool in
                        self.continuation = continuation
                        return Task.isCancelled
                    }
                    if alreadyCancelled {
                        task.cancel()
                    } else {
                        task.resume()
                    }
                }
            } onCancel: {
                // Before registration, the operation observes cancellation under this same lock.
                if lock.withLock({ continuation != nil }) {
                    task.cancel()
                }
            }
        }

        func urlSession(
            _ session: URLSession,
            dataTask: URLSessionDataTask,
            didReceive response: URLResponse,
            completionHandler: @escaping @Sendable (URLSession.ResponseDisposition) -> Void
        ) {
            guard let http = response as? HTTPURLResponse else {
                lock.withLock { overrideError = makeInvalidResponse() }
                completionHandler(.cancel)
                return
            }
            let tooLarge = lock.withLock { () -> Bool in
                httpResponse = http
                if http.expectedContentLength > Int64(limit) {
                    overrideError = makeResponseTooLarge()
                    return true
                }
                if http.expectedContentLength > 0 {
                    buffer.reserveCapacity(min(Int(http.expectedContentLength), limit))
                }
                return false
            }
            completionHandler(tooLarge ? .cancel : .allow)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            let exceeded = lock.withLock { () -> Bool in
                guard overrideError == nil else { return true }
                if buffer.count + data.count > limit {
                    overrideError = makeResponseTooLarge()
                    buffer.removeAll(keepingCapacity: false)
                    return true
                }
                buffer.append(data)
                return false
            }
            if exceeded {
                dataTask.cancel()
            }
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            let outcome: (CheckedContinuation<(Data, HTTPURLResponse), Error>?, Result<(Data, HTTPURLResponse), Error>) = lock.withLock {
                guard !finished else { return (nil, .failure(CancellationError())) }
                finished = true
                let cont = continuation
                continuation = nil
                if let overrideError {
                    return (cont, .failure(overrideError))
                }
                if let error {
                    return (cont, .failure(error))
                }
                guard let httpResponse else {
                    return (cont, .failure(makeInvalidResponse()))
                }
                return (cont, .success((buffer, httpResponse)))
            }
            outcome.0?.resume(with: outcome.1)
        }
    }

    private static func invalidResponse(operation: String, provider: VehicleBrand) -> Error {
        switch provider {
        case .polestar: return PolestarError.invalidResponse(operation: operation)
        case .volvo: return VolvoError.invalidResponse(operation: operation)
        }
    }

    private static func responseTooLarge(operation: String, provider: VehicleBrand) -> Error {
        switch provider {
        case .polestar: return PolestarError.responseTooLarge(operation: operation)
        case .volvo: return VolvoError.responseTooLarge(operation: operation)
        }
    }

    private static func network(_ error: URLError, provider: VehicleBrand) -> Error {
        switch provider {
        case .polestar: return PolestarError.network(error)
        case .volvo: return VolvoError.network(error)
        }
    }
}
