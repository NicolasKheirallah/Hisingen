import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

enum PolestarDataPortalError: Error, LocalizedError, Sendable {
    case appNotConfigured
    /// The client is set but the account ID the portal expects in `x-client-id` is not.
    case accountIDMissing
    /// A freshly issued token was refused on a read: the client has expired or been revoked.
    case clientRefused
    case authenticationRequired(AuthFailureReason)
    case network(URLError)
    case rateLimited(retryAfter: TimeInterval?)
    case server(statusCode: Int)
    case client(statusCode: Int, message: String? = nil)
    case permissionDenied(operation: String)
    case decoding(operation: String)
    case incompatibleAPI(operation: String)
    case invalidResponse(operation: String)
    case responseTooLarge(operation: String)
    case unsupported(service: String)
    case temporarilyUnavailable(service: String)
    case secureStorage
    case notConfigured
    /// HTTP 404 with the body code `DATA_NOT_AVAILABLE`: the endpoint answered truthfully
    /// that this vehicle reports no such data. Not an outage, so it serves an empty
    /// reading instead of marking features unavailable.
    case dataNotAvailable(operation: String)

    var errorDescription: String? {
        switch self {
        case .appNotConfigured:
            return L10n.text("Add your Polestar Developer Portal Client ID and Client Secret in Settings first.")
        case .accountIDMissing:
            return L10n.text("Add your Polestar Developer Portal Account ID in Settings first.")
        case .clientRefused:
            return L10n.text("Polestar no longer accepts this Developer Portal client. It may have expired. Create a new one in the portal, then enter its Client ID and Client Secret in Settings.")
        case .authenticationRequired(.invalidCredentials):
            return L10n.text("Sign in failed. Check your Polestar Developer Portal Client ID and Secret.")
        case .authenticationRequired(.callbackRejected):
            return L10n.text("Polestar rejected the authorization request. Open Settings and check your credentials.")
        case .authenticationRequired:
            return L10n.text("Polestar Developer Portal authorization is required.")
        case .network(let error):
            switch error.code {
            case .notConnectedToInternet, .networkConnectionLost:
                return L10n.text("Offline: showing the last available vehicle data.")
            case .timedOut:
                return L10n.text("Polestar Developer Portal took too long to respond. Retrying automatically.")
            default:
                return L10n.text("Polestar Developer Portal is temporarily unreachable. Retrying automatically.")
            }
        case .rateLimited:
            return L10n.text("Polestar rate limit reached (10,000 calls/day max). Retrying later.")
        case .server:
            return L10n.text("Polestar Developer Portal is temporarily unavailable. Retrying automatically.")
        case .client(_, let message):
            if let message, !message.isEmpty {
                return L10n.format("Polestar rejected the request: %@", message)
            }
            return L10n.text("Polestar Developer Portal rejected the request. Open Settings if this continues.")
        case .permissionDenied:
            return L10n.text("Polestar reports the owner has not granted this app access to the vehicle. Re-enable data sharing for Hisingen in the Polestar app, then refresh.")
        case .unsupported(let service):
            return L10n.format("The %@ service is not supported by Polestar Developer Portal.", service)
        case .temporarilyUnavailable:
            return L10n.text("A Polestar vehicle service is temporarily unavailable. Retrying automatically.")
        case .decoding, .incompatibleAPI, .invalidResponse, .responseTooLarge:
            return L10n.text("Polestar Developer Portal returned an unexpected response.")
        case .secureStorage:
            return L10n.text("Hisingen couldn't update its protected Keychain session.")
        case .notConfigured:
            return L10n.text("Open Settings to configure Polestar Developer Portal.")
        case .dataNotAvailable:
            return L10n.text("This vehicle does not report this data to Polestar Developer Portal.")
        }
    }

    var requiresAuthentication: Bool {
        switch self {
        case .authenticationRequired, .appNotConfigured, .accountIDMissing, .clientRefused: return true
        default: return false
        }
    }

    var isRejectedCredential: Bool {
        if case .authenticationRequired(.invalidCredentials) = self { return true }
        return false
    }

    var asVehicleServiceError: VehicleServiceError {
        switch self {
        case .appNotConfigured, .accountIDMissing, .notConfigured:
            return .notConfigured
        case .clientRefused:
            return .authenticationRequired(provider: .polestar, reason: .expiredSession)
        case .authenticationRequired(let reason):
            return .authenticationRequired(provider: .polestar, reason: reason)
        case .network(let error):
            return .network(error)
        case .rateLimited(let retryAfter):
            return .rateLimited(retryAfter: retryAfter)
        case .server(let code):
            return .server(statusCode: code)
        case .client(let code, _):
            return .client(statusCode: code)
        case .permissionDenied(let op):
            return .permissionDenied(provider: .polestar, operation: op)
        case .decoding(let op):
            return .decoding(provider: .polestar, operation: op)
        case .incompatibleAPI(let op):
            return .incompatibleAPI(provider: .polestar, operation: op)
        case .invalidResponse(let op):
            return .invalidResponse(operation: op)
        case .responseTooLarge(let op):
            return .responseTooLarge(operation: op)
        case .unsupported(let s):
            return .unsupported(provider: .polestar, service: s)
        case .temporarilyUnavailable(let s):
            return .temporarilyUnavailable(provider: .polestar, service: s)
        case .secureStorage:
            return .secureStorage
        case .dataNotAvailable(let op):
            return .unsupported(provider: .polestar, service: op)
        }
    }
}

extension PolestarDataPortalError {
    /// True for failures that invalidate the whole refresh rather than one endpoint: a
    /// resource-rejected token, a rate limit, a server outage, or VIN-level authorization.
    /// Per-endpoint misses degrade to a failed reading instead.
    var isRefreshFatal: Bool {
        switch self {
        case .authenticationRequired, .clientRefused, .rateLimited, .server, .permissionDenied, .network, .responseTooLarge, .invalidResponse:
            return true
        default:
            return false
        }
    }

    var isDataNotAvailable: Bool {
        if case .dataNotAvailable = self { return true }
        return false
    }
}
