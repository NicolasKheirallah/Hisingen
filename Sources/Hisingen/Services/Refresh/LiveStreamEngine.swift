import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Owns the live-stream connection lifecycle: the connection task, the reconnect loop with
/// the backoff policy's retry/circuit/authorization-recovery decisions, and stream metrics.
/// Its whole interface is `setPurpose` plus the events it emits, so callers never juggle
/// bare stream fields or hand-maintained reset lists.
@MainActor
final class LiveStreamEngine {
    /// What the app does with stream transitions. Frame handling and poll cadence stay with
    /// the refresh coordinator; the engine only needs yes/no answers to keep going. The
    /// closures bind to one engine run – a restart builds fresh ones against the new
    /// generation, which is what makes stale frames stop the old task.
    struct Context {
        /// Loop guard per attempt: is this purpose + VIN still what the app wants to stream?
        let isDesired: @MainActor (VehicleLiveStreamPurpose, String) -> Bool
        /// Connected transition – the coordinator re-times its polls around an open stream.
        let onConnected: @MainActor () -> Void
        /// One telemetry frame. Returns false when the stream must stop (stale vehicle or
        /// generation). `.connected` frames never reach here.
        let onFrame: @MainActor (VehicleLiveUpdate) async -> Bool
        /// Disconnected transition – the coordinator schedules its fallback poll.
        let onDisconnected: @MainActor () -> Void
        /// The stream cannot be re-authorized without the user. The engine has already stopped
        /// its loop; the coordinator surfaces a sign-in request and keeps the stream parked.
        let onReauthorizationRequired: @MainActor (VehicleServiceError) -> Void
        /// The stream received a 429 rate-limit response; share the backoff deadline so the
        /// fallback polling loop does not collide with the same provider window.
        let onRateLimited: (@MainActor (Date) -> Void)?
        /// The task ended and the engine reset itself; the coordinator may restart it.
        let onIdle: @MainActor () -> Void

        init(
            isDesired: @escaping @MainActor (VehicleLiveStreamPurpose, String) -> Bool,
            onConnected: @escaping @MainActor () -> Void,
            onFrame: @escaping @MainActor (VehicleLiveUpdate) async -> Bool,
            onDisconnected: @escaping @MainActor () -> Void,
            onReauthorizationRequired: @escaping @MainActor (VehicleServiceError) -> Void,
            onRateLimited: (@MainActor (Date) -> Void)? = nil,
            onIdle: @escaping @MainActor () -> Void
        ) {
            self.isDesired = isDesired
            self.onConnected = onConnected
            self.onFrame = onFrame
            self.onDisconnected = onDisconnected
            self.onReauthorizationRequired = onReauthorizationRequired
            self.onRateLimited = onRateLimited
            self.onIdle = onIdle
        }
    }

    private let streaming: any VehicleLiveStreaming
    private let providerBrand: VehicleBrand
    private let policy: LiveStreamPolicy
    private let jitter: () -> Double
    private let now: () -> Date
    private let context: Context
    private let logger = AppLog.logger("live-stream")

    private var task: Task<Void, Never>?
    private var taskID: UUID?
    /// The run `stop()` cancelled. Cancelling only asks the run to end: its stream closes when the
    /// task next gets to run, so a replacement engine waits on this before opening its own.
    private var retiredTask: Task<Void, Never>?
    /// The retired run of the engine this one replaces, awaited once before the first connect.
    private var predecessorShutdown: Task<Void, Never>?
    private(set) var purpose: VehicleLiveStreamPurpose?
    private(set) var isConnected = false
    private(set) var retryAt: Date?
    private(set) var metrics = LiveStreamMetrics()
    private var lastAppliedFrame: VehicleLiveUpdate?

    init(streaming: any VehicleLiveStreaming,
         providerBrand: VehicleBrand,
         policy: LiveStreamPolicy,
         jitter: @escaping () -> Double = { Double.random(in: 0...1) },
         now: @escaping () -> Date = Date.init,
         replacing predecessor: LiveStreamEngine? = nil,
         context: Context) {
        self.predecessorShutdown = predecessor?.retiredTask
        self.streaming = streaming
        self.providerBrand = providerBrand
        self.policy = policy
        self.jitter = jitter
        self.now = now
        self.context = context
    }

    var isRunning: Bool { task != nil }

    /// Starts streaming for the purpose, or stops when the purpose is `nil`. A running
    /// engine is left alone – callers stop it first if they want a different run.
    func setPurpose(_ newPurpose: VehicleLiveStreamPurpose?, vin: String) {
        guard let newPurpose else {
            stop()
            return
        }
        guard task == nil else { return }
        purpose = newPurpose
        let runningTaskID = UUID()
        taskID = runningTaskID
        let predecessorShutdown = predecessorShutdown
        self.predecessorShutdown = nil
        task = Task { [weak self] in
            // The engine this one replaces was stopped, not finished: its transport stream is still
            // open until its task unwinds. Opening the new stream first would hold two at once.
            await predecessorShutdown?.value
            defer {
                if let self, self.taskID == runningTaskID {
                    self.resetAfterTaskEnd()
                    self.context.onIdle()
                }
            }
            var failure = 0
            var authorizationRecoveryUsed = false
            var authorizationCircuits = 0
            while !Task.isCancelled {
                guard let self, self.context.isDesired(newPurpose, vin) else { return }
                let streamStartedAt = now()
                var connectedAt: Date?
                do {
                    metrics.connectionAttempts += 1
                    let stream = try await streaming.liveVehicleUpdates(vin: vin, purpose: newPurpose)
                    lastAppliedFrame = nil
                    for try await update in stream {
                        try Task.checkCancellation()
                        guard taskID == runningTaskID else { return }
                        if case .connected(let activeTransportStreams) = update {
                            connectedAt = now()
                            isConnected = true
                            retryAt = nil
                            metrics.successfulConnections += 1
                            metrics.activeTransportStreams = activeTransportStreams
                            metrics.connectedAt = connectedAt
                            metrics.circuitOpenUntil = nil
                            metrics.drop = nil
                            context.onConnected()
                            continue
                        }
                        metrics.messagesReceived += 1
                        metrics.lastFrameAt = now()
                        metrics.lastDisconnectedAt = nil
                        guard update != lastAppliedFrame else { continue }
                        lastAppliedFrame = update
                        guard await context.onFrame(update) else { return }
                    }
                    throw VehicleServiceError.temporarilyUnavailable(
                        provider: providerBrand, service: "live vehicle stream"
                    )
                } catch is CancellationError {
                    return
                } catch {
                    // A stopped run ends its stream, and a stream that ends reads as a failure.
                    // The engine has already reset and may belong to a new run by now, so a retired
                    // run reports nothing: no disconnect, no metrics, no reconnect decision.
                    guard !Task.isCancelled, taskID == runningTaskID else { return }
                    let failedAt = now()
                    isConnected = false
                    metrics.activeTransportStreams = 0
                    metrics.connectedAt = nil
                    metrics.disconnects += 1
                    metrics.lastDisconnectedAt = failedAt
                    let duration = failedAt.timeIntervalSince(connectedAt ?? streamStartedAt)
                    metrics.lastConnectionDuration = max(0, duration)
                    let mapped = VehicleServiceError.map(error, provider: providerBrand)
                    metrics.lastDisconnectReason = DiagnosticRedaction.redact(String(describing: mapped))
                    if duration >= policy.stabilityInterval {
                        // Only a stream that stayed up proves the authorization works again.
                        failure = 0
                        authorizationRecoveryUsed = false
                        authorizationCircuits = 0
                    }
                    failure += 1
                    let action = policy.action(
                        for: mapped, consecutiveFailures: failure,
                        authorizationRecoveryUsed: authorizationRecoveryUsed,
                        authorizationCircuits: authorizationCircuits,
                        now: failedAt, jitterUnit: jitter()
                    )
                    metrics.drop = Self.drop(for: mapped, action: action)
                    let delay: TimeInterval
                    switch action {
                    case .retry(let retryDelay):
                        delay = retryDelay
                    case .refreshAuthorization(let retryDelay):
                        authorizationRecoveryUsed = true
                        do {
                            try await streaming.refreshLiveStreamAuthorization()
                            guard taskID == runningTaskID else { return }
                            metrics.authorizationRefreshes += 1
                        } catch {
                            guard !Task.isCancelled, taskID == runningTaskID else { return }
                            let refreshError = VehicleServiceError.map(error, provider: providerBrand)
                            logger.warning("Live stream token recovery failed: \(String(describing: refreshError), privacy: .public)")
                            // The exchange itself was refused. Retrying reconnects with the same
                            // dead session, which is the loop this park exists to end.
                            if refreshError.requiresAuthentication {
                                parkForReauthorization(refreshError)
                                return
                            }
                        }
                        delay = retryDelay
                    case .openCircuit(let until):
                        if mapped.requiresAuthentication { authorizationCircuits += 1 }
                        metrics.circuitOpenUntil = until
                        delay = max(0, until.timeIntervalSince(failedAt))
                    case .requireReauthentication:
                        parkForReauthorization(mapped)
                        return
                    }
                    let retryDeadline = failedAt.addingTimeInterval(delay)
                    retryAt = retryDeadline
                    if case .rateLimited = mapped {
                        context.onRateLimited?(retryDeadline)
                    }
                    context.onDisconnected()
                    logger.warning("Live stream dropped; retrying in \(Int(delay), privacy: .public)s: \(String(describing: mapped), privacy: .public)")
                    do { try await Task.sleep(for: .seconds(delay)) }
                    catch { return }
                    if case .openCircuit = action {
                        failure = 0
                        metrics.circuitOpenUntil = nil
                    }
                }
            }
        }
    }

    private static func drop(for error: VehicleServiceError, action: LiveStreamFailureAction) -> LiveConnectionDrop {
        if error.requiresAuthentication { return .signIn }
        if case .rateLimited = error { return .rateLimited }
        guard case .openCircuit = action else { return .brief }
        switch error {
        case .unsupported, .permissionDenied, .incompatibleAPI: return .unsupported
        default: return .repeatedFailures
        }
    }

    /// Ends the run for good instead of scheduling another attempt: the token exchange was
    /// refused, so every reconnect would fail the same way until the user signs in. The task
    /// returns, its `defer` publishes `onIdle`, and the coordinator keeps the stream parked.
    private func parkForReauthorization(_ error: VehicleServiceError) {
        metrics.authorizationFailures += 1
        metrics.lastDisconnectReason = DiagnosticRedaction.redact(String(describing: error))
        isConnected = false
        retryAt = nil
        logger.error("Live stream needs sign-in; parked: \(DiagnosticRedaction.describe(error), privacy: .public)")
        context.onReauthorizationRequired(error)
    }

    func stop() {
        task?.cancel()
        if let task { retiredTask = task }
        task = nil
        taskID = nil
        purpose = nil
        resetConnectionState()
    }

    /// Counts a timer poll that had to run because the stream had not connected.
    func noteFallbackPoll() {
        if isRunning && !isConnected {
            metrics.fallbackPolls += 1
        }
    }

    private func resetConnectionState() {
        isConnected = false
        retryAt = nil
        metrics.activeTransportStreams = 0
        metrics.connectedAt = nil
    }

    /// The task ended on its own (stream exhausted, guard failed, cancelled); a fresh start
    /// becomes possible and the old run's transitional fields clear.
    private func resetAfterTaskEnd() {
        task = nil
        taskID = nil
        purpose = nil
        lastAppliedFrame = nil
        resetConnectionState()
    }
}
