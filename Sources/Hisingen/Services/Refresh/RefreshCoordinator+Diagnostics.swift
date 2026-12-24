import Foundation
@testable import HisingenDomain

extension RefreshCoordinator {
    func publishDiagnostics() {
        let diagnosticRecord = confirmations.diagnosticRecord
        let snapshot = DiagnosticsSnapshot(
            lastSuccess: lastFullRefreshAt,
            lastError: lastError?.localizedDescription,
            latency: lastLatency,
            nextRefresh: nextRefresh,
            sessionValid: sessionReady,
            networkAvailable: networkAvailable,
            refreshInProgress: task != nil,
            rateLimitedUntil: rateLimitedUntil,
            unavailableFeatures: latest?.freshness.unavailableFeatures ?? [],
            servingCachedSnapshot: latest?.freshness.isCached ?? false,
            liveStreamConnected: streamEngine?.isConnected ?? false,
            liveConnection: latest.map(liveConnectionStatus),
            liveStreamRetryAt: streamEngine?.retryAt,
            liveStreamNeedsAuthorization: streamNeedsAuthorization,
            lastLiveFrameAt: streamEngine?.metrics.lastFrameAt,
            liveStreamMetrics: streamEngine?.metrics ?? LiveStreamMetrics(),
            refreshAttempts: refreshAttempts,
            refreshSuccesses: refreshSuccesses,
            refreshFailures: refreshFailures,
            commandConfirmationIdentifier: diagnosticRecord?.receipt.commandIdentifier,
            commandConfirmationStatus: diagnosticRecord?.receipt.status,
            commandConfirmationDeadline: diagnosticRecord?.confirmationDeadline,
            commandConfirmationFeatures: diagnosticRecord?.receipt.confirmationFeatures?.enabled
                .sorted { $0.rawValue < $1.rawValue } ?? [],
            commandConfirmationSuspended: confirmations.isSuspended,
            commandReceiptVisible: !confirmations.visibleReceipts.isEmpty,
            commandReceiptCount: confirmations.visibleReceipts.count,
            awaitingCommandReceiptCount: confirmations.awaitingCount,
            vehicleSwitchPending: requestedSelectionVIN != nil
        )
        // The diagnostics log exporter is fed here, where the snapshot is built, rather than
        // by every event handler, so the store can never drift from what was published.
        diagnosticsSequence &+= 1
        let sequence = diagnosticsSequence
        Task { await LatestDiagnosticsStore.shared.update(snapshot, sequence: sequence) }
        onEvent?(.diagnostics(snapshot))
    }

    private func liveConnectionStatus(for state: VehicleState) -> LiveConnectionStatus {
        var isCarAsleep = false
        if case .unavailable = state.identity.availability { isCarAsleep = true }
        return LiveConnectionStatus(.init(
            isEnabled: preferences.features.contains(.realTimeUpdates),
            isOffered: streaming != nil,
            isConnected: streamEngine?.isConnected ?? false,
            networkAvailable: networkAvailable,
            isMacAsleep: sleeping,
            needsAuthorization: streamNeedsAuthorization,
            isCarAsleep: isCarAsleep,
            isWanted: desiredLiveStreamPurpose(for: state) != nil,
            drop: streamEngine?.metrics.drop,
            retryAt: streamEngine?.retryAt))
    }
}
