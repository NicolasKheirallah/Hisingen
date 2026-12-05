import Foundation
@testable import HisingenDomain

extension PolestarAPI {
    /// `scope` names the partition of the diagnostic log this exchange belongs to. Every caller
    /// declares it: a vehicle request passes its VIN, and an account-level flow (sign-in,
    /// token, discovery) says `.account` rather than inheriting the wrong log by omission.
    func perform(_ request: URLRequest, limit: Int = 2_000_000,
                 operation: String = "HTTP request",
                 scope: VehicleLogScope) async throws -> (Data, HTTPURLResponse) {
        try await HTTPExchange.data(
            for: request, using: session, limit: limit, operation: operation, provider: .polestar,
            scope: scope, diagnosticLog: diagnosticLog
        )
    }

    func validateHTTP(_ response: HTTPURLResponse, operation: String = "request") throws {
        if let failure = PolestarError.httpFailure(
            statusCode: response.statusCode,
            retryAfter: ServiceResponseClassifier.retryAfter(from: response),
            operation: operation
        ) { throw failure }
    }

    func postForm(to url: URL, fields: [String: String],
                  scope: VehicleLogScope) async throws -> (Data, HTTPURLResponse) {
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = Self.formBody(fields)
        return try await perform(request, scope: scope)
    }
}
