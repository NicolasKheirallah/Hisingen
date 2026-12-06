import Foundation
@testable import HisingenDomain


/// Controls whether a telemetry fetch may serve short/medium-lived display TTL caches.
/// Manual refreshes bypass display caches so the user always sees live values; scheduled
/// polls and background garage scans respect TTLs to stay light on provider quotas.
enum VehicleFetchCachePolicy: Equatable, Sendable {
    case respectTTL
    case bypassDisplayCaches
}

protocol VehicleProviding: RemoteCommandExecuting {
    var brand: VehicleBrand { get }
    var cars: [CarSummary] { get async }
    /// True when the provider already holds enough state (a refresh token, known vehicles, and
    /// discovery metadata) to serve `fetchVehicleState` without a full `restoreSession` – the
    /// lazy `refreshTokenIfNeeded` inside the fetch path covers an expired access token. The
    /// background garage scan checks this before re-restoring a dormant brand every pass, which
    /// otherwise forced a token grant and a full vehicle re-discovery every five minutes.
    var hasWarmSession: Bool { get async }
    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws
    /// Resumes from stored state after a restart. The adapter resolves which stored
    /// credential resumes it, in its own terms, and throws its own authentication-required
    /// error when none can. Callers never pass a token: which keychain item means "session"
    /// for which connection mode is adapter knowledge, not caller knowledge.
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws
    /// Whether stored email + password sign-in is a valid fallback for this adapter's
    /// current configuration. An M2M-only connection has no password to fall back to.
    var acceptsStoredPasswordSignIn: Bool { get async }
    func resetSession() async
    func signOut() async throws
    func resolvedVIN(preferred: String?) async -> String?
    /// Everything the adapter needs before a session can be restored, in its own terms: Volvo
    /// assembles its client credentials here, and an adapter that needs nothing inherits the
    /// no-op. This is what stops a security module from reaching a concrete adapter to configure
    /// it, and what keeps the credentials where the adapter that uses them lives.
    func prepareSession() async throws
    /// Explicitly reload optional metadata; ordinary fetches prepare their VIN internally.
    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws
    /// Requires a session, but no prior vehicle-selection call.
    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState
    func fetchVehicleState(
        vin: String,
        features: FeatureSelection,
        cachePolicy: VehicleFetchCachePolicy
    ) async throws -> VehicleState
}

protocol VehicleMetadataProviding: Sendable {
    /// Identity the provider already holds for a VIN, without a telemetry fetch. The
    /// augmented provider overlays it onto portal-served state so consumer-only metadata
    /// (model name, plate, owner greeting) survives refreshes that never touch the
    /// consumer API. Nil when the provider holds none.
    func identitySnapshot(for vin: String, features: FeatureSelection) async -> VehicleIdentitySnapshot?
    /// Telemetry only the consumer API serves, for the augmented provider to overlay onto
    /// portal-served state the same way `identitySnapshot` is. Nil when the provider has
    /// nothing to add (including a cold session), so a portal refresh is never poisoned
    /// by the overlay's own transport failures.
    func consumerTelemetryOverlay(for vin: String, features: FeatureSelection) async -> ConsumerTelemetryOverlay?
}

extension PolestarAPI: VehicleMetadataProviding {}

/// The consumer-API domains the M2M surface cannot serve. Carried behind the augmented
/// provider's overlay so only one protocol surface grows if another domain appears.
struct ConsumerTelemetryOverlay: Sendable, Equatable {
    var softwareInfo: VehicleSoftwareInfo?
    var connectivity: VehicleConnectivity?
}

extension VehicleProviding {
    func identitySnapshot(for vin: String, features: FeatureSelection) async -> VehicleIdentitySnapshot? {
        await (self as? any VehicleMetadataProviding)?.identitySnapshot(for: vin, features: features)
    }
    func consumerTelemetryOverlay(for vin: String, features: FeatureSelection) async -> ConsumerTelemetryOverlay? {
        await (self as? any VehicleMetadataProviding)?.consumerTelemetryOverlay(for: vin, features: features)
    }
}

enum VehicleLiveStreamPurpose: Equatable, Sendable {
    case charging
    case exteriorConfirmation
}

protocol VehicleLiveStreaming: Sendable {
    func liveVehicleUpdates(
        vin: String, purpose: VehicleLiveStreamPurpose
    ) async throws -> AsyncThrowingStream<VehicleLiveUpdate, Error>
    func refreshLiveStreamAuthorization() async throws
}

extension VehicleProviding {
    /// The default: an adapter with no configuration of its own.
    func prepareSession() async throws {}
    /// The default: an adapter with no stored-password sign-in path.
    var acceptsStoredPasswordSignIn: Bool { false }
    func fetchVehicleState(
        vin: String,
        features: FeatureSelection,
        cachePolicy: VehicleFetchCachePolicy
    ) async throws -> VehicleState {
        try await fetchVehicleState(vin: vin, features: features)
    }
}

extension PolestarAPI: VehicleProviding {}
extension VolvoAPI: VehicleProviding {}
