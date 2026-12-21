import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// A refresh token that stays valid at the provider until it is revoked there.
struct StoredGrant: Equatable, Sendable, CustomStringConvertible {
    enum Client: Equatable, Sendable {
        case polestar(clientID: String)
        case volvo(clientID: String, clientSecret: String)
    }

    let client: Client
    let token: String

    var description: String { "StoredGrant(redacted)" }
}

/// Ends the sessions an "erase everything" is about to forget. Best effort and never awaited: the
/// local erase must work without a network, and by then the tokens are gone from this Mac anyway.
enum StoredGrantRevoker {
    static func revoke(_ grants: [StoredGrant]) {
        guard !grants.isEmpty else { return }
        Task.detached(priority: .utility) {
            let configuration = URLSessionConfiguration.ephemeral
            configuration.timeoutIntervalForRequest = 10
            configuration.timeoutIntervalForResource = 30
            let session = URLSession(configuration: configuration, delegate: CredentialRedirectGuard(), delegateQueue: nil)
            defer { session.finishTasksAndInvalidate() }
            await send(grants, using: session)
        }
    }

    static func send(_ grants: [StoredGrant], using session: URLSession,
                     diagnosticLog: APIDiagnosticLogStore = .shared) async {
        var polestarEndpoint: URL?
        if grants.contains(where: { if case .polestar = $0.client { true } else { false } }) {
            let oidc = PolestarOIDCClient(providerURL: PolestarConfig.oidcProviderURL, session: session,
                                          diagnosticLog: diagnosticLog)
            polestarEndpoint = (try? await oidc.discover())?.revocationEndpoint
        }
        for grant in grants {
            guard let request = request(for: grant, polestarEndpoint: polestarEndpoint) else { continue }
            let provider: VehicleBrand = if case .polestar = grant.client { .polestar } else { .volvo }
            _ = try? await HTTPExchange.data(for: request, using: session, limit: 64_000,
                                             operation: "session revocation", provider: provider,
                                             scope: .account, diagnosticLog: diagnosticLog)
        }
    }

    /// Nil when the provider has no revocation endpoint: Volvo's original sign-in system documents none.
    static func request(for grant: StoredGrant, polestarEndpoint: URL?) -> URLRequest? {
        var fields = ["token": grant.token, "token_type_hint": "refresh_token"]
        var request: URLRequest
        switch grant.client {
        case .polestar(let clientID):
            guard let polestarEndpoint else { return nil }
            request = URLRequest(url: polestarEndpoint)
            fields["client_id"] = clientID
        case .volvo(let clientID, let clientSecret):
            guard let url = VolvoIdentityProvider(clientID: clientID).revocationURL else { return nil }
            request = URLRequest(url: url)
            VolvoAPI.applyBasicAuth(&request, clientID: clientID, clientSecret: clientSecret)
        }
        request.httpMethod = "POST"
        request.timeoutInterval = 10
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = FormURLEncoding.body(fields)
        return request
    }
}
