import Foundation
@testable import HisingenDomain
@testable import HisingenSupport


enum VehicleServiceError: Error, LocalizedError, Sendable {
    case authenticationRequired(provider: VehicleBrand, reason: AuthFailureReason)
    case network(URLError)
    case rateLimited(retryAfter: TimeInterval?)
    case server(statusCode: Int)
    case client(statusCode: Int)
    case permissionDenied(provider: VehicleBrand, operation: String)
    case upstreamError(provider: VehicleBrand, hasPartialData: Bool)
    case decoding(provider: VehicleBrand, operation: String)
    case incompatibleAPI(provider: VehicleBrand, operation: String)
    case invalidResponse(operation: String)
    case responseTooLarge(operation: String)


    case unsupported(provider: VehicleBrand, service: String)


    /// The provider lists the car but serves nothing for it in the market it is registered in.
    case marketNotSupported(provider: VehicleBrand)
    /// The provider lists the car but returns nothing for it, and gives no reason.
    case vehicleNotServed(provider: VehicleBrand)
    case temporarilyUnavailable(provider: VehicleBrand, service: String)
    case secureStorage
    case commandOutcomeUnknown(operation: String)
    case localDataErasure
    /// macOS is waiting for the owner to approve Keychain access. The stored credential is
    /// probably fine; retrying before the approval cannot succeed.
    case keychainConsentRequired
    case notConfigured
    /// The provider is configured, but its identity service refuses the application's own
    /// credentials. Nothing the owner typed is wrong and no cached password is at fault, so this
    /// must not read as "enter your credentials" – it reads as "these credentials were retired".
    case appCredentialsRejected(provider: VehicleBrand)

    var errorDescription: String? {
        switch self {
        case .authenticationRequired(let provider, .invalidCredentials):
            return L10n.format("Sign in failed. Check your %@ ID and password.", provider.displayName)
        case .authenticationRequired(let provider, .callbackRejected),
             .authenticationRequired(let provider, .additionalStepRequired):
            return L10n.format(
                "%@ requested an additional or changed sign-in step. Open Settings and try again.",
                provider.displayName
            )
        case .authenticationRequired(_, .signInSystemChanged):
            return L10n.text("Volvo moved to a new sign-in system. Sign in again to keep your vehicle data.")
        case .authenticationRequired:
            return L10n.text("Sign in is required.")
        case .network(let error):
            switch error.code {
            case .notConnectedToInternet, .networkConnectionLost:
                return L10n.text("Offline: showing the last available vehicle data.")
            case .timedOut:
                return L10n.text("The vehicle service took too long to respond. Retrying automatically.")
            default:
                return L10n.text("The vehicle service is temporarily unreachable. Retrying automatically.")
            }
        case .rateLimited:
            return L10n.text("The vehicle service asked Hisingen to refresh less often. Retrying later.")
        case .server:
            return L10n.text("The vehicle service is temporarily unavailable. Retrying automatically.")
        case .client:
            return L10n.text("The vehicle service rejected the request. Open Settings if this continues.")
        case .permissionDenied(let provider, _):
            return L10n.format("This %@ account is not permitted to use that vehicle service.", provider.displayName)
        case .upstreamError(_, let partial) where partial:
            return L10n.text("Some vehicle information is temporarily unavailable.")
        case .unsupported:
            return L10n.text("This vehicle service is not available for your vehicle.")
        case .marketNotSupported(let provider):
            return L10n.format(
                "%@ found this car on your account, but its developer service returns no data for it. That service covers cars registered in Europe, the Middle East and Africa only.",
                provider.displayName
            )
        case .vehicleNotServed(let provider):
            return L10n.format(
                "%@ found this car on your account but returns no data for it, and gives no reason. Its service covers Europe, the Middle East and Africa, so a car registered elsewhere is one possible cause.",
                provider.displayName
            )
        case .temporarilyUnavailable:
            return L10n.text("A vehicle service is temporarily unavailable. Retrying automatically.")
        case .upstreamError, .decoding, .incompatibleAPI, .invalidResponse, .responseTooLarge:
            return L10n.text("The vehicle service returned an unexpected response.")
        case .secureStorage:
            return L10n.text("Hisingen couldn't update its protected Keychain session.")
        case .commandOutcomeUnknown:
            return L10n.text("The command may have reached the vehicle. Check its status before trying again.")
        case .localDataErasure:
            return L10n.text("Local vehicle data could not be erased. Try again in Privacy & Data settings.")
        case .keychainConsentRequired:
            return L10n.text("macOS needs your approval to read the saved sign-in. Approve the Keychain prompt, then refresh.")
        case .notConfigured:
            return L10n.text("Open Settings to sign in.")
        case .appCredentialsRejected(let provider):
            return L10n.format(
                "%@ no longer accepts this application's client ID. Sign in again, or enter credentials for its new sign-in system in Settings.",
                provider.displayName
            )
        }
    }

    var requiresAuthentication: Bool {
        if case .authenticationRequired = self { return true }
        if case .appCredentialsRejected = self { return true }
        return false
    }

    /// The IdP actively rejected the credential the owner supplied, as opposed to a grant that
    /// merely expired or an added sign-in step. Only this class of failure should drop a stored
    /// password: keeping a rejected one makes `hasResumableSession` report the account as
    /// resumable forever, replaying a failed login on every launch.
    var isRejectedCredential: Bool {
        if case .authenticationRequired(_, .invalidCredentials) = self { return true }
        return false
    }

    var isTransient: Bool {
        switch self {
        case .network, .rateLimited, .server, .temporarilyUnavailable: return true
        default: return false
        }
    }

    /// Whether the refresh loop should keep retrying on its own.
    ///
    /// Only errors that cannot clear without the owner doing something first – a wrong
    /// password, an added sign-in step, or no configuration at all – stop the loop. Everything
    /// else stays on a backoff schedule, including an expired session: the stored refresh token
    /// can re-establish it unattended, and a single upstream 401 must not leave the app parked
    /// on a stale cache until someone notices and pokes it.
    var allowsAutomaticRetry: Bool {
        switch self {
        case .authenticationRequired(_, .invalidCredentials),
             .authenticationRequired(_, .callbackRejected),
             .authenticationRequired(_, .additionalStepRequired),
             .authenticationRequired(_, .signInSystemChanged),
             .notConfigured,
             .appCredentialsRejected,
             .secureStorage,
             .commandOutcomeUnknown,
             .localDataErasure,
             .keychainConsentRequired:
            return false
        default:
            return true
        }
    }

    /// Recovering from this error means re-establishing the session, not just refetching.
    var requiresNewSession: Bool { requiresAuthentication }


    static func map(_ error: Error, provider: VehicleBrand) -> VehicleServiceError {
        if let already = error as? VehicleServiceError { return already }
        if let polestar = error as? PolestarError { return polestar.asVehicleServiceError }
        if let portal = error as? PolestarDataPortalError { return portal.asVehicleServiceError }
        if let volvo = error as? VolvoError { return volvo.asVehicleServiceError }
        if let urlError = error as? URLError { return .network(urlError) }
        if let keychain = error as? KeychainError {
            return keychain.isInteractionRequired ? .keychainConsentRequired : .secureStorage
        }
        return .invalidResponse(operation: "network request")
    }
}
