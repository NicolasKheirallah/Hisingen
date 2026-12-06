import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// An augmented provider combining the Polestar Developer Portal (EU Data Act M2M)
/// for robust, non-expiring background telemetry with the Polestar ID consumer adapter
/// for interactive remote controls and live gRPC streaming.
actor PolestarAugmentedProvider: VehicleProviding, VehicleLiveStreaming {
    nonisolated let brand: VehicleBrand = .polestar

    private let telemetryProvider: any VehicleProviding
    private let commandProvider: any VehicleProviding
    private let logger = AppLog.logger("polestar-augmented")
    /// An unconfigured Developer Portal is a setup state, not a failure. Logged once, because
    /// every refresh otherwise wrote that warning on every attempt.
    private var notedPortalNotConfigured = false

    init(telemetryProvider: any VehicleProviding, commandProvider: any VehicleProviding) {
        self.telemetryProvider = telemetryProvider
        self.commandProvider = commandProvider
    }

    var cars: [CarSummary] {
        get async {
            let portalCars = await telemetryProvider.cars
            if !portalCars.isEmpty { return portalCars }
            return await commandProvider.cars
        }
    }

    var hasWarmSession: Bool {
        get async {
            if await telemetryProvider.hasWarmSession { return true }
            return await commandProvider.hasWarmSession
        }
    }

    func resolvedVIN(preferred: String?) async -> String? {
        if let vin = await telemetryProvider.resolvedVIN(preferred: preferred) {
            return vin
        }
        return await commandProvider.resolvedVIN(preferred: preferred)
    }

    private func logTelemetryFailure(_ context: String, _ error: Error) {
        if case PolestarDataPortalError.appNotConfigured = error {
            guard !notedPortalNotConfigured else { return }
            notedPortalNotConfigured = true
            logger.notice("Developer Portal app not configured; telemetry is served by Polestar ID")
            return
        }
        logger.warning("\(context, privacy: .public): \(DiagnosticRedaction.redact(String(describing: error)), privacy: .public)")
    }

    func prepareSession() async throws {
        async let telemetryResult: Error? = {
            do { try await telemetryProvider.prepareSession(); return nil }
            catch { return error }
        }()
        async let commandResult: Error? = {
            do { try await commandProvider.prepareSession(); return nil }
            catch { return error }
        }()
        let (telemetryError, commandError) = await (telemetryResult, commandResult)
        if let telemetryError {
            try rethrowIfCancelled(telemetryError)
            logTelemetryFailure("Telemetry provider prepareSession non-fatal", telemetryError)
        }
        if let commandError {
            try rethrowIfCancelled(commandError)
            logger.warning("Command provider prepareSession non-fatal: \(DiagnosticRedaction.redact(String(describing: commandError)), privacy: .public)")
            if telemetryError != nil { throw commandError }
        }
    }

    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws {
        var commandAuthError: Error?
        do {
            try await commandProvider.authenticate(email: email, password: password, preferredVIN: preferredVIN, features: features)
        } catch {
            try rethrowIfCancelled(error)
            commandAuthError = error
            logger.warning("Command provider authenticate non-fatal: \(DiagnosticRedaction.redact(String(describing: error)), privacy: .public)")
        }
        do {
            try await telemetryProvider.prepareSession()
        } catch {
            try rethrowIfCancelled(error)
            logTelemetryFailure("Telemetry provider prepareSession non-fatal", error)
        }
        guard await hasWarmSession else {
            if let commandAuthError { throw commandAuthError }
            throw VehicleServiceError.authenticationRequired(provider: .polestar, reason: .expiredSession)
        }
    }

    /// Each half resolves its own stored credential, so a missing consumer token no longer
    /// means feeding the portal secret to the consumer API: the halves fail independently
    /// and `hasWarmSession` decides whether enough of the session survived.
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws {
        async let commandResult: Error? = {
            do { try await commandProvider.restoreSession(preferredVIN: preferredVIN, features: features); return nil }
            catch { return error }
        }()
        async let telemetryResult: Error? = {
            do { try await telemetryProvider.restoreSession(preferredVIN: preferredVIN, features: features); return nil }
            catch { return error }
        }()
        let (commandError, telemetryError) = await (commandResult, telemetryResult)
        if let commandError {
            try rethrowIfCancelled(commandError)
            logger.warning("Command provider restoreSession non-fatal: \(DiagnosticRedaction.redact(String(describing: commandError)), privacy: .public)")
        }
        if let telemetryError {
            try rethrowIfCancelled(telemetryError)
            logTelemetryFailure("Telemetry provider restoreSession non-fatal", telemetryError)
        }
        guard await hasWarmSession else {
            if let commandError { throw commandError }
            if let telemetryError { throw telemetryError }
            throw VehicleServiceError.authenticationRequired(provider: .polestar, reason: .expiredSession)
        }
    }

    func resetSession() async {
        async let telemetryReset: Void = telemetryProvider.resetSession()
        async let commandReset: Void = commandProvider.resetSession()
        _ = await (telemetryReset, commandReset)
    }

    func signOut() async throws {
        async let telemetryResult: Error? = {
            do { try await telemetryProvider.signOut(); return nil }
            catch { return error }
        }()
        async let commandResult: Error? = {
            do { try await commandProvider.signOut(); return nil }
            catch { return error }
        }()
        let (telemetryError, commandError) = await (telemetryResult, commandResult)
        if let telemetryError { try rethrowIfCancelled(telemetryError) }
        if let commandError { try rethrowIfCancelled(commandError) }
        if let firstError = telemetryError ?? commandError { throw firstError }
    }

    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws {
        async let telemetryResult: Error? = {
            do { try await telemetryProvider.reloadVehicleMetadata(vin: vin, features: features); return nil }
            catch { return error }
        }()
        async let commandResult: Error? = {
            do { try await commandProvider.reloadVehicleMetadata(vin: vin, features: features); return nil }
            catch { return error }
        }()
        let (telemetryError, commandError) = await (telemetryResult, commandResult)
        if let telemetryError {
            try rethrowIfCancelled(telemetryError)
            logTelemetryFailure("Telemetry reloadVehicleMetadata non-fatal", telemetryError)
        }
        if let commandError {
            try rethrowIfCancelled(commandError)
            logger.warning("Command reloadVehicleMetadata non-fatal: \(DiagnosticRedaction.redact(String(describing: commandError)), privacy: .public)")
            if telemetryError != nil { throw commandError }
        }
    }

    /// The Developer Portal is the primary telemetry source; the consumer API serves a
    /// refresh when the portal fails or returns empty telemetry and the user has a warm
    /// Polestar ID session. The primary error is re-thrown when the fallback also fails.
    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState {
        try await fetchVehicleState(vin: vin, features: features, cachePolicy: .respectTTL)
    }

    func fetchVehicleState(
        vin: String,
        features: FeatureSelection,
        cachePolicy: VehicleFetchCachePolicy
    ) async throws -> VehicleState {
        let commandWarm = await commandProvider.hasWarmSession
        // Overlap consumer-only domain overlay (software & connectivity) with the primary portal
        // fetch instead of waiting for the portal sweep to finish first.
        async let overlayTask: ConsumerTelemetryOverlay? = commandWarm
            ? await commandProvider.consumerTelemetryOverlay(for: vin, features: features)
            : nil
        do {
            var state = try await telemetryProvider.fetchVehicleState(
                vin: vin, features: features, cachePolicy: cachePolicy
            )
            state.freshness.unavailableFeatures.removeAll { AppFeature.remoteFeatures.contains($0) }
            // The M2M surface carries no vehicle identity metadata. Fill those gaps from the
            // consumer adapter's prepared identity (no network call) so model name, plate,
            // and owner greeting survive portal-served refreshes.
            if let consumerIdentity = await commandProvider.identitySnapshot(for: vin, features: features) {
                state.identity = state.identity.overlayingGaps(from: consumerIdentity)
            }
            // Software status and connectivity diagnostics are consumer-API-only domains:
            // without this overlay a portal-served refresh reports them missing every time,
            // which pinned the "Showing last-known values" banner permanently.
            if let overlay = await overlayTask {
                state.softwareInfo = state.softwareInfo ?? overlay.softwareInfo
                state.connectivity = state.connectivity ?? overlay.connectivity
            }
            try Task.checkCancellation()
            if (features.contains(.chargingDetails) || features.contains(.batteryDiagnostics)),
               state.energy.batteryPercentage == nil, await commandProvider.hasWarmSession {
                do {
                    // Narrow the fallback fetch to the battery/charging features actually missing
                    // instead of re-fetching every enabled domain over the consumer API.
                    let batteryFeatures = FeatureSelection(
                        enabled: features.enabled.intersection([.chargingDetails, .batteryDiagnostics])
                    )
                    let fallback = try await commandProvider.fetchVehicleState(
                        vin: vin, features: batteryFeatures, cachePolicy: cachePolicy
                    )
                    let portalFreshness = state.freshness
                    let fallbackBattery = fallback.energy.batteryPercentage
                    state = state.mergingLastKnown(from: fallback, features: features)
                    if state.energy.batteryPercentage == nil { state.energy.batteryPercentage = fallbackBattery }
                    state.freshness = portalFreshness
                    if fallbackBattery != nil {
                        state.freshness.readingDates[.battery] = fallback.freshness.readingDates[.battery]
                        state.freshness.readingObservations?[.battery] = fallback.freshness.readingObservations?[.battery]
                        state.freshness.servedByFallback = true
                    }
                } catch {
                    try rethrowIfCancelled(error)
                }
            }
            try Task.checkCancellation()
            if state.softwareInfo != nil {
                state.freshness.unavailableFeatures.removeAll { $0 == .softwareUpdates }
            }
            return state
        } catch let primaryError {
            _ = await overlayTask
            try rethrowIfCancelled(primaryError)
            logTelemetryFailure("Primary Data Portal telemetry failed, trying Polestar ID fallback", primaryError)
            guard await commandProvider.hasWarmSession else { throw primaryError }
            do {
                var fallbackState = try await commandProvider.fetchVehicleState(
                    vin: vin, features: features, cachePolicy: cachePolicy
                )
                fallbackState.freshness.servedByFallback = true
                return fallbackState
            } catch {
                try rethrowIfCancelled(error)
                logger.error("Fallback Polestar ID telemetry also failed: \(DiagnosticRedaction.redact(String(describing: error)), privacy: .public)")
                throw primaryError
            }
        }
    }

    /// In Augmented mode, Developer Portal M2M handles read telemetry exclusively, while all
    /// remote vehicle controls (climate, pre-cleaning, locks, horn/flash, charging timers)
    /// route directly to Polestar C3 Cloud (gRPC Invocation) via the command provider.
    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        guard await commandProvider.hasWarmSession else {
            throw RemoteCommandError.rejected(
                L10n.text("Polestar ID session is required for remote vehicle controls.")
            )
        }
        return try await commandProvider.executeRemoteCommand(command, vin: vin)
    }

    // MARK: - VehicleLiveStreaming

    func liveVehicleUpdates(
        vin: String, purpose: VehicleLiveStreamPurpose
    ) async throws -> AsyncThrowingStream<VehicleLiveUpdate, Error> {
        if let streamer = commandProvider as? any VehicleLiveStreaming {
            return try await streamer.liveVehicleUpdates(vin: vin, purpose: purpose)
        }
        throw VehicleServiceError.unsupported(provider: .polestar, service: "live streaming")
    }

    func refreshLiveStreamAuthorization() async throws {
        if let streamer = commandProvider as? any VehicleLiveStreaming {
            try await streamer.refreshLiveStreamAuthorization()
        }
    }
}
