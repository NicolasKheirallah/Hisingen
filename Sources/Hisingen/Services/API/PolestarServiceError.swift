import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

struct GraphQLServiceError: Codable, Equatable, Sendable {
    let message: String
    let path: [String]
    let code: String?

    init(message: String, path: [String], code: String? = nil) {
        self.message = message
        self.path = path
        self.code = code
    }
}

enum AuthFailureReason: String, Codable, Sendable {
    case noStoredSession
    case invalidCredentials
    case additionalStepRequired
    case expiredSession
    case callbackRejected
    /// The stored session came from a sign-in system the configured client no longer uses (Volvo
    /// moved developer applications to a new server), so it cannot be resumed.
    case signInSystemChanged
}

enum PolestarError: Error, LocalizedError {
    case authenticationRequired(AuthFailureReason)
    case network(URLError)
    case rateLimited(retryAfter: TimeInterval?)
    case server(statusCode: Int)
    case client(statusCode: Int)
    case permissionDenied(operation: String)
    case graphQL([GraphQLServiceError], hasPartialData: Bool)
    case decoding(operation: String)
    case incompatibleAPI(operation: String)
    case invalidResponse(operation: String)
    case responseTooLarge(operation: String)
    case grpcUnimplemented(service: String)
    case grpcUnavailable(service: String)
    case commandOutcomeUnknown(operation: String)
    case secureStorage
    case notConfigured

    var errorDescription: String? {
        switch self {
        case .authenticationRequired(.invalidCredentials):
            return L10n.text("Sign in failed. Check your Polestar ID and password.")
        case .authenticationRequired(.callbackRejected):
            return L10n.text("Polestar requested an additional or changed sign-in step. Open Settings and try again.")
        case .authenticationRequired(.additionalStepRequired):
            return L10n.text("Polestar requested an additional or changed sign-in step. Open Settings and try again.")
        case .authenticationRequired(.signInSystemChanged):
            return L10n.text("Sign in is required.")
        case .authenticationRequired:
            return L10n.text("Sign in is required.")
        case .network(let error):
            switch error.code {
            case .notConnectedToInternet, .networkConnectionLost:
                return L10n.text("Offline: showing the last available vehicle data.")
            case .timedOut:
                return L10n.text("Polestar took too long to respond. Retrying automatically.")
            default:
                return L10n.text("Polestar is temporarily unreachable. Retrying automatically.")
            }
        case .rateLimited:
            return L10n.text("Polestar asked Hisingen to refresh less often. Retrying later.")
        case .server:
            return L10n.text("Polestar is temporarily unavailable. Retrying automatically.")
        case .client:
            return L10n.text("Polestar rejected the request. Open Settings if this continues.")
        case .permissionDenied:
            return L10n.text("Polestar reports the owner has not granted this app access to the vehicle. Re-enable data sharing for Hisingen in the Polestar app, then refresh.")
        case .graphQL(_, let partial) where partial:
            return L10n.text("Some vehicle information is temporarily unavailable.")
        case .grpcUnimplemented:
            return L10n.text("This vehicle service is not available for your vehicle.")
        case .grpcUnavailable:
            return L10n.text("A vehicle service is temporarily unavailable. Retrying automatically.")
        case .commandOutcomeUnknown:
            return L10n.text("The command may have reached the vehicle. Check its status before trying again.")
        case .graphQL, .decoding, .incompatibleAPI, .invalidResponse, .responseTooLarge:
            return L10n.text("Polestar's vehicle service returned an unexpected response.")
        case .secureStorage:
            return L10n.text("Hisingen couldn't update its protected Keychain session.")
        case .notConfigured:
            return L10n.text("Open Settings to sign in.")
        }
    }

    var requiresAuthentication: Bool {
        if case .authenticationRequired = self { return true }
        return false
    }

    static func httpFailure(statusCode: Int, retryAfter: TimeInterval? = nil,
                            authenticationReason: AuthFailureReason = .expiredSession,
                            forbiddenIsAuthentication: Bool = false,
                            operation: String = "request") -> PolestarError? {
        // The status ladder is shared; only this vocabulary mapping is Polestar's own.
        switch ServiceResponseClassifier.failure(
            status: statusCode,
            retryAfter: retryAfter,
            forbiddenIsAuthentication: forbiddenIsAuthentication,
            operation: operation
        ) {
        case nil: return nil
        case .authenticationRequired: return .authenticationRequired(authenticationReason)
        case .permissionDenied(let operation): return .permissionDenied(operation: operation)
        case .rateLimited(let retryAfter): return .rateLimited(retryAfter: retryAfter)
        case .server(let statusCode): return .server(statusCode: statusCode)
        case .client(let statusCode, _, _): return .client(statusCode: statusCode)
        }
    }


    var asVehicleServiceError: VehicleServiceError {
        switch self {
        case .authenticationRequired(let reason): return .authenticationRequired(provider: .polestar, reason: reason)
        case .network(let error): return .network(error)
        case .rateLimited(let retryAfter): return .rateLimited(retryAfter: retryAfter)
        case .server(let statusCode): return .server(statusCode: statusCode)
        case .client(let statusCode): return .client(statusCode: statusCode)
        case .permissionDenied(let operation): return .permissionDenied(provider: .polestar, operation: operation)
        case .graphQL(_, let hasPartialData): return .upstreamError(provider: .polestar, hasPartialData: hasPartialData)
        case .decoding(let operation): return .decoding(provider: .polestar, operation: operation)
        case .incompatibleAPI(let operation): return .incompatibleAPI(provider: .polestar, operation: operation)
        case .invalidResponse(let operation): return .invalidResponse(operation: operation)
        case .responseTooLarge(let operation): return .responseTooLarge(operation: operation)
        case .grpcUnimplemented(let service): return .unsupported(provider: .polestar, service: service)
        case .grpcUnavailable(let service): return .temporarilyUnavailable(provider: .polestar, service: service)
        case .commandOutcomeUnknown(let operation): return .commandOutcomeUnknown(operation: operation)
        case .secureStorage: return .secureStorage
        case .notConfigured: return .notConfigured
        }
    }
}
