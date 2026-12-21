import Foundation
@testable import HisingenDomain

extension RefreshCoordinator {
    func startLiveStreamingIfNeeded(vin: String) {
        guard preferences.features.contains(.realTimeUpdates),
              !streamNeedsAuthorization,
              streamEngine?.isRunning != true,
              let streaming,
              let state = latest,
              let purpose = desiredLiveStreamPurpose(for: state) else { return }
        let requestGeneration = generation
        // Persists at most every 10 s across the frames of this stream run, and pushes widget
        // snapshots at most every 60 s (or when integer SoC changes) so widgets stay fresh
        // during charging instead of waiting for the 30-minute integrity poll.
        var lastPersistAt = Date.distantPast
        var lastWidgetPublishAt = Date.distantPast
        var lastWidgetSoC: Int? = state.energy.batteryPercentage.map { Int($0.rounded()) }
        let engine = LiveStreamEngine(
            streaming: streaming,
            providerBrand: api.brand,
            policy: liveStreamPolicy,
            jitter: liveStreamJitter,
            now: now,
            replacing: streamEngine,
            context: .init(
                isDesired: { [weak self] desiredPurpose, desiredVIN in
                    guard let self, requestGeneration == self.generation,
                          self.latest?.identity.vin == desiredVIN,
                          self.desiredLiveStreamPurpose(for: self.latest) == desiredPurpose else { return false }
                    return true
                },
                onConnected: { [weak self] in
                    guard let self else { return }
                    if confirmations.isConfirmationPending {
                        scheduleCommandConfirmationPoll()
                    } else {
                        schedule(after: connectedStreamInterval(for: latest), retrySession: false)
                    }
                    publishDiagnostics()
                },
                onFrame: { [weak self] update in
                    guard let self, requestGeneration == self.generation,
                          let authoritative = self.latestAuthoritative,
                          authoritative.identity.vin == vin else { return false }
                    // Merged on the main actor with no suspension between reading the baseline and
                    // writing it back. A poll's `apply` can therefore never land in between and
                    // be overwritten by a frame built from the state it just replaced. The merge is
                    // a few field assignments over copy-on-write storage, so there is nothing to
                    // gain from leaving the actor.
                    var current = authoritative
                    current.applyLiveUpdate(update)
                    current.stripPresentationState()
                    latestAuthoritative = current
                    let frameTime = now()
                    if frameTime.timeIntervalSince(lastPersistAt) >= 10 {
                        lastPersistAt = frameTime
                        stateStore.save(current)
                    }
                    let currentSoC = current.energy.batteryPercentage.map { Int($0.rounded()) }
                    if currentSoC != lastWidgetSoC || frameTime.timeIntervalSince(lastWidgetPublishAt) >= 60 {
                        lastWidgetSoC = currentSoC
                        lastWidgetPublishAt = frameTime
                        publishWidgetSnapshot?(current)
                    }
                    let previous = latest
                    let confirmed = confirmations.observe(current, vin: latest?.identity.vin)
                    let displayed = commandPresentation(
                        authoritative: current,
                        previous: previous
                    )
                    latest = displayed
                    if isMeaningfullyDifferentForPresentation(displayed, from: previous) {
                        onEvent?(.state(displayed))
                    }
                    if confirmed {
                        refreshCommandConfirmationInfrastructure(vin: vin)
                    }
                    return true
                },
                onDisconnected: { [weak self] in
                    guard let self else { return }
                    scheduleFallbackPoll(for: latest)
                    publishDiagnostics()
                },
                onReauthorizationRequired: { [weak self] error in
                    guard let self else { return }
                    handleStreamReauthorizationRequired(error)
                },
                onRateLimited: { [weak self] until in
                    guard let self else { return }
                    if let existing = self.rateLimitedUntil {
                        self.rateLimitedUntil = max(existing, until)
                    } else {
                        self.rateLimitedUntil = until
                    }
                },
                onIdle: { [weak self] in
                    guard let self else { return }
                    scheduleFallbackPoll(for: latest)
                    publishDiagnostics()
                    // A parked stream stays parked: restarting it would only repeat the same
                    // refused token exchange until the user signs in.
                    guard !streamNeedsAuthorization else { return }
                    if let vin = latest?.identity.vin {
                        startLiveStreamingIfNeeded(vin: vin)
                    }
                }
            )
        )
        streamEngine = engine
        engine.setPurpose(purpose, vin: vin)
    }

    /// The stream's token exchange was refused, so no reconnect can succeed until the consumer
    /// session is signed in again. Parks the stream for the rest of this coordinator's life,
    /// leaves the scheduled poll in charge of telemetry, and emits the same authentication
    /// failure the polling path emits so the shell asks the user to sign in.
    func handleStreamReauthorizationRequired(_ error: VehicleServiceError) {
        guard !streamNeedsAuthorization else { return }
        streamNeedsAuthorization = true
        logger.error("Live stream parked until sign-in: \(DiagnosticRedaction.describe(error), privacy: .public)")
        onEvent?(.failed(error))
        publishDiagnostics()
    }

    private func isMeaningfullyDifferentForPresentation(
        _ candidate: VehicleState,
        from previous: VehicleState?
    ) -> Bool {
        guard let previous else { return true }
        return VehiclePresentationFingerprint(candidate) != VehiclePresentationFingerprint(previous)
    }

    func desiredLiveStreamPurpose(for state: VehicleState?) -> VehicleLiveStreamPurpose? {
        guard let state else { return nil }
        // The loop owns which purpose could prove an awaiting command; the routine charging
        // stream is this coordinator's own fallback.
        if let commandPurpose = confirmations.confirmationStreamPurpose(
            realTimeEnabled: preferences.features.contains(.realTimeUpdates)
        ) {
            return commandPurpose
        }
        return liveStreamPolicy.shouldStream(state) ? .charging : nil
    }

    func stopLiveStreaming() {
        streamEngine?.stop()
    }
}
