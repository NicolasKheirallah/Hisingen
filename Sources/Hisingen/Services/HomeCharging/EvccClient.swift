import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Reads one evcc instance over the local network. There is one request, a GET, and no token.
struct EvccClient: Sendable {
    enum Failure: Error, Equatable {
        case address, notLocal, unreachable, signInRequired, unreadable
    }

    var transport: @Sendable (URLRequest) async throws -> (Data, URLResponse) = { request in
        try await URLSession(configuration: .ephemeral).data(for: request, delegate: CredentialRedirectGuard(refusesEveryHostChange: true))
    }

    /// The state endpoint for `address`. Only an address on this Mac's network is accepted.
    static func stateURL(_ address: String) -> Result<URL, Failure> {
        guard case .success(let base) = HomeAssistantAddress.normalise(address), let host = base.host else {
            return .failure(.address)
        }
        guard HostAddress.isLocalHost(host) else { return .failure(.notLocal) }
        guard let url = HomeAssistantAddress.endpoint(base, path: "/api/state")?.url else { return .failure(.address) }
        return .success(url)
    }

    func loadpoint(address: String) async -> Result<EvccLoadpoint, Failure> {
        let url: URL
        switch Self.stateURL(address) {
        case .success(let value): url = value
        case .failure(let failure): return .failure(failure)
        }
        var request = URLRequest(url: url)
        request.timeoutInterval = 10
        guard let (data, response) = try? await transport(request),
              let status = (response as? HTTPURLResponse)?.statusCode else { return .failure(.unreachable) }
        if status == 401 || status == 403 { return .failure(.signInRequired) }
        guard status == 200, let point = EvccLoadpoint.first(in: data) else { return .failure(.unreadable) }
        return .success(point)
    }
}
