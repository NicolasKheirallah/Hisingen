import Foundation
@testable import HisingenDomain

extension RefreshCoordinator {
    func retryAfterProviderCancellation() {
        // A provider can supersede a read during sign-in without cancelling our task.
        // Keep polling alive without presenting that session transition as a network error.
        logger.debug("Provider superseded refresh; retrying in five seconds")
        schedule(after: 5, retrySession: !sessionReady, addsJitter: false)
        publishDiagnostics()
        resolveSelectionWaiters()
    }

    func schedule(after interval: TimeInterval, retrySession: Bool, addsJitter: Bool = true) {
        scheduler.cancel()
        guard !sleeping, networkAvailable else { nextRefresh = nil; return }
        let maxJitter = min(15, max(1, interval * 0.1))
        let jitter = addsJitter ? Double.random(in: 0...maxJitter) : 0
        let requestedDeadline = now().addingTimeInterval(interval + jitter)
        let deadline = max(requestedDeadline, rateLimitedUntil ?? .distantPast)
        let delay = max(0, deadline.timeIntervalSince(now()))
        nextRefresh = deadline
        scheduler.scheduleOnce(after: delay) { [weak self] in
            guard let self else { return }
            self.resumeCommandConfirmationIfNeeded()
            if retrySession || !self.sessionReady {
                self.beginSession(preferredVIN: preferences.vin.nilIfEmpty, deferIfBusy: true)
            } else {
                self.streamEngine?.noteFallbackPoll()
                self.refresh(trigger: .timer)
            }
        }
    }

    func scheduleFallbackPoll(for state: VehicleState?) {
        guard let state else { return }
        if confirmations.isConfirmationPending {
            scheduleCommandConfirmationPoll()
            return
        }
        schedule(after: pollingInterval(for: state), retrySession: false)
    }

    func scheduleCommandConfirmationPoll() {
        if scheduler.isArmed, nextRefresh != nil { return }
        schedule(after: confirmations.pollInterval, retrySession: false, addsJitter: false)
    }

    func pollingInterval(for state: VehicleState) -> TimeInterval {
        if confirmations.isConfirmationPending {
            return confirmations.pollInterval
        }
        if streamEngine?.isConnected == true { return connectedStreamInterval(for: state) }
        return portalPacedInterval(RefreshPolicy.interval(
            isCharging: state.isCharging,
            isClimateActive: state.isClimateActive,
            isVehicleAvailable: state.identity.availability.isAvailable,
            availabilityAge: availabilityAge(of: state)
        ))
    }

    /// The refresh cadence while the live stream is open. The stream carries battery and charging
    /// readings only, so the 30-minute integrity poll is enough for those. A car charging while
    /// its climate runs keeps the stream open, and that poll alone left the climate card on its
    /// first "Starting" frame for the rest of the session. A running climate session keeps the
    /// regular climate cadence instead.
    func connectedStreamInterval(for state: VehicleState?) -> TimeInterval {
        let integrity = liveStreamPolicy.integrityPollInterval
        guard state?.isClimateActive == true else { return integrity }
        return min(integrity, portalPacedInterval(RefreshPolicy.regularInterval(isCharging: false, isClimateActive: true)))
    }

    /// How long ago the vehicle last reported its availability. `nil` when the frame carried no
    /// timestamp, which keeps the old behaviour rather than guessing.
    func availabilityAge(of state: VehicleState) -> TimeInterval? {
        guard let reportedAt = state.identity.availabilityReportedAt else { return nil }
        return max(0, now().timeIntervalSince(reportedAt))
    }

    /// Stretches a scheduled cadence so the Data Portal's daily meter lasts until midnight UTC.
    /// Only the portal-backed Polestar modes spend that meter. Manual refreshes skip this path
    /// and still run.
    func portalPacedInterval(_ requested: TimeInterval) -> TimeInterval {
        guard api.brand == .polestar, preferences.polestarConnectionMode != .polestarID else {
            return requested
        }
        let current = now()
        return DataPortalQuotaGovernor.pace(
            requestedInterval: requested,
            used: PolestarDataPortalAPI.dailyCallCount,
            secondsUntilReset: DataPortalQuotaGovernor.secondsUntilReset(now: current),
            now: current
        ).interval
    }
}
