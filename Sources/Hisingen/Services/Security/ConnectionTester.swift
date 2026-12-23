import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Why a connectivity check failed, classified so the sign-in UI can offer the right
/// recovery instead of pattern-matching localized error text.
enum SignInFailureKind: Equatable, Sendable {
    /// Polestar/Polestar ID rejected the credentials themselves.
    case invalidCredentials
    /// An interactive challenge (2FA, CAPTCHA, Terms) or a callback mismatch – the
    /// in-app interactive sign-in window handles both.
    case interactiveChallenge
    /// The stored session material was rejected; signing in again is the way back.
    case sessionExpired
    /// The sign-in page or its response format changed. Interactive sign-in may still
    /// work; otherwise an app update is needed.
    case signingFlowChanged
    /// Offline, server trouble, or rate limiting – retrying later is the fix.
    case transient
    case unspecified

    /// Whether the interactive sign-in window is a plausible recovery for this kind.
    var interactiveSignInHelps: Bool {
        switch self {
        case .interactiveChallenge, .sessionExpired, .signingFlowChanged: return true
        case .invalidCredentials, .transient, .unspecified: return false
        }
    }

    /// Pure so tests can pin the mapping from each error family to a kind.
    static func classify(_ error: Error, provider: VehicleBrand) -> SignInFailureKind {
        switch VehicleServiceError.map(error, provider: provider) {
        case .authenticationRequired(_, .invalidCredentials):
            return .invalidCredentials
        case .authenticationRequired(_, .callbackRejected),
             .authenticationRequired(_, .additionalStepRequired):
            return .interactiveChallenge
        case .authenticationRequired:
            return .sessionExpired
        case .incompatibleAPI, .decoding, .invalidResponse, .upstreamError:
            return .signingFlowChanged
        case .network, .rateLimited, .server, .temporarilyUnavailable:
            return .transient
        case .notConfigured:
            return .sessionExpired
        // Nothing the owner typed is wrong and no stored password is at fault: the provider
        // retired the application's own credentials. Signing in again is still the way back,
        // which is what `.sessionExpired` offers.
        case .appCredentialsRejected:
            return .sessionExpired
        case .permissionDenied where provider == .polestar:
            return .interactiveChallenge
        case .client, .permissionDenied, .responseTooLarge, .unsupported, .marketNotSupported, .vehicleNotServed, .secureStorage,
             .localDataErasure, .keychainConsentRequired, .commandOutcomeUnknown:
            return .unspecified
        }
    }
}

/// Runs a real, cheap, read-only connectivity check for a brand by re-executing the same
/// session-restore path used at launch and by the background garage scan – never a fabricated
/// result. Reports the round-trip time on success, or a human-readable failure reason plus a
/// typed `failureKind`, including "no stored session" (returned without any network call).
///
/// Extracted from `AppDelegate.testConnection`; surfaced in Settings as "Test Connection".
@MainActor
final class ConnectionTester {
    private let logger = AppLog.logger("connection-test")
    private let sessionManager: SessionManager
    private let providers: ProviderRegistry
    private let preferences: PreferencesStore

    init(sessionManager: SessionManager,
         providers: ProviderRegistry,
         preferences: PreferencesStore) {
        self.sessionManager = sessionManager
        self.providers = providers
        self.preferences = preferences
    }

    private func verifyTelemetry(provider: any VehicleProviding, brand: VehicleBrand) async throws {
        guard let vin = await provider.resolvedVIN(preferred: preferences.vin(for: brand)) else { return }
        _ = try await provider.fetchVehicleState(vin: vin, features: preferences.features)
    }

    func test(brand: VehicleBrand) async -> ConnectionCheck {
        guard preferences.hasResumableSession(for: brand) else {
            return ConnectionCheck(success: false, message: L10n.text("No active session found. Please sign in."), failureKind: nil)
        }
        let start = Date()
        do {
            let provider = providers.provider(for: brand)
            let providerCars = try await sessionManager.restore(api: provider, preferences: preferences)
            guard !providerCars.isEmpty else {
                if brand == .polestar, (preferences.polestarConnectionMode == .dataPortal || preferences.polestarConnectionMode == .augmented) {
                    return ConnectionCheck(success: true, message: L10n.text("Developer Portal verified (0 vehicles linked). Link your VIN in the portal."), failureKind: nil)
                }
                return ConnectionCheck(success: false, message: L10n.text("Signed in, but no vehicles were returned."), failureKind: .unspecified)
            }
            try await verifyTelemetry(provider: provider, brand: brand)
            let elapsedMs = Int((Date().timeIntervalSince(start) * 1000).rounded())
            return ConnectionCheck(success: true, message: L10n.format("Connection active & verified (%d ms)", elapsedMs), failureKind: nil)
        } catch {
            logger.error("Connection test for \(brand.rawValue, privacy: .public) failed: \(String(describing: error), privacy: .private)")
            let mapped = VehicleServiceError.map(error, provider: brand)
            return ConnectionCheck(success: false,
                                   message: mapped.errorDescription ?? error.localizedDescription,
                                   failureKind: SignInFailureKind.classify(error, provider: brand))
        }
    }
}
