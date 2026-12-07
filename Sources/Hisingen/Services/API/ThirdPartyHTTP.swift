import Foundation

/// A small first-party JSON fetch for the optional energy and weather feeds. Unlike `HTTPExchange`,
/// it logs under the `hisingen` provider instead of borrowing a vehicle brand, and it returns nil
/// for every failure so a missing answer can never become a guessed line.
///
/// The body is read as it arrives and the request is dropped the moment it passes `limit`, so a
/// misbehaving host cannot make the app buffer an unbounded answer before the size check. The
/// request timeout only bounds idle gaps, so `deadline` bounds the whole exchange as well.
struct ThirdPartyHTTP: Sendable {
    let session: URLSession
    let diagnosticLog: APIDiagnosticLogStore
    /// The longest the whole exchange may take, however slowly the host trickles its answer.
    var deadline: TimeInterval = 15

    func json(
        _ url: URL,
        headers: [String: String] = [:],
        operation: String,
        limit: Int = 256_000
    ) async -> [String: Any]? {
        var request = URLRequest(url: url)
        request.timeoutInterval = 8
        for (name, value) in headers {
            request.setValue(value, forHTTPHeaderField: name)
        }
        let work = Task { await self.fetch(request, operation: operation, limit: limit) }
        let watchdog = Task {
            try? await Task.sleep(for: .seconds(deadline))
            work.cancel()
        }
        defer { watchdog.cancel() }
        let data = await withTaskCancellationHandler {
            await work.value
        } onCancel: {
            work.cancel()
        }
        guard let data else { return nil }
        return try? JSONSerialization.jsonObject(with: data) as? [String: Any]
    }

    private func fetch(_ request: URLRequest, operation: String, limit: Int) async -> Data? {
        let startedAt = Date()
        do {
            let (bytes, response) = try await session.bytes(for: request)
            guard let http = response as? HTTPURLResponse else { return nil }
            let declared = http.expectedContentLength
            guard http.statusCode == 200, declared <= Int64(limit) else {
                await diagnosticLog.record(
                    provider: .hisingen, request: request, operation: operation, scope: .account,
                    statusCode: http.statusCode, responseBytes: max(0, Int(clamping: declared)), startedAt: startedAt
                )
                return nil
            }
            var data = Data()
            data.reserveCapacity(declared > 0 ? Int(declared) : 16_384)
            for try await byte in bytes {
                data.append(byte)
                if data.count > limit {
                    await diagnosticLog.record(
                        provider: .hisingen, request: request, operation: operation, scope: .account,
                        statusCode: http.statusCode, responseBytes: data.count, startedAt: startedAt
                    )
                    return nil
                }
            }
            await diagnosticLog.record(
                provider: .hisingen, request: request, operation: operation, scope: .account,
                statusCode: http.statusCode, responseBytes: data.count,
                responseData: data, startedAt: startedAt
            )
            return data
        } catch {
            await diagnosticLog.record(
                provider: .hisingen, request: request, operation: operation, scope: .account,
                startedAt: startedAt, error: error
            )
            return nil
        }
    }
}
