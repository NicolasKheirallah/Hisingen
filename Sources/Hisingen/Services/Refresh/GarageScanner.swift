import AppKit
import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// What the garage scanner needs from the app shell. The scanner owns loop timing,
/// re-entrancy, and every "is it safe to run right now" interlock; the shell only reports
/// whether the interactive paths are busy and absorbs the snapshots a scan produces.
@MainActor
protocol GarageScanContext: AnyObject {
    /// True while the remote-command pipeline holds the active provider.
    var commandPipelineIsBusy: Bool { get }
    /// True while an interactive refresh or vehicle switch owns provider selection.
    var refreshPipelineIsBusy: Bool { get }
    /// True inside a provider rate-limit pause.
    var refreshPipelineIsRateLimited: Bool { get }
    /// A sibling- or dormant-account vehicle snapshot the scan just fetched: persist it,
    /// cache it, and run notification rules against it.
    func garageScanDidCaptureState(_ state: VehicleState)
    /// Fired once after a full scan pass, only while the active brand is unchanged.
    func garageScanDidCompletePass()
}

/// Keeps the *unselected* vehicles fresh. The foreground `RefreshCoordinator` only ever polls
/// the one selected car; this walks every brand with a resumable session – siblings on the
/// active account and every vehicle on the dormant account – so the fleet list and the
/// warning badge stay current without the user switching to each car.
///
/// Runs a first pass ~45 s after launch and every 5 min after that, plus a one-shot pass ~8 s
/// after each session is established. Extracted from `AppDelegate`; the interlocks that stop a
/// scan from doubling per-account request volume into a provider rate limit all live here now.
///
/// A pass also stands down while the Mac sleeps or has no network path, and a car whose last
/// reading was old (it reports itself asleep) is asked about at most every `asleepInterval`:
/// waking a parked car's telemetry link every five minutes costs requests and gains nothing.
@MainActor
final class GarageScanner {
    private let logger = AppLog.logger("garage-scan")
    private let preferences: PreferencesStore
    private let provider: (VehicleBrand) -> any VehicleProviding
    /// Whether `brand` has credentials the scan can restore a session from. Injected (rather
    /// than read straight off `preferences`) so a test can drive the brand set without the
    /// system Keychain.
    private let hasResumableSession: (VehicleBrand) -> Bool
    /// Vehicles the reader signed out of a connected account are not refreshed, do not enter
    /// the fleet, and must not raise notifications. The account keeps its session, so discovery
    /// still returns them; this is where they stop.
    private let isVehicleDetached: (String) -> Bool
    /// Re-establishes a dormant brand's session before its vehicles are scanned (its provider
    /// is not kept warm). Only invoked for a brand other than the currently active one.
    private let restoreDormantSession: (VehicleBrand) async throws -> Void
    private let diagnosticsStore: GarageScanDiagnosticsStore
    private weak var context: (any GarageScanContext)?
    /// Whether the network is usable. Injected so a test does not depend on the host's link.
    private let isNetworkReachable: () -> Bool
    private let now: () -> Date
    /// The shortest gap between background fetches of a car whose last reading was old.
    private let asleepInterval: TimeInterval
    private let observesSystemSleep: Bool
    private var isSystemSleeping = false
    private var sleepObservers: [any NSObjectProtocol] = []

    /// When each car was last fetched, and whether it looked asleep then.
    private struct FetchRecord {
        var at: Date
        var asleep: Bool
    }
    private var lastFetch: [String: FetchRecord] = [:]
    /// Per-brand rate-limit backoff so a dormant brand that returns 429 is not retried every
    /// 5 minutes while the active brand's coordinator knows nothing about it.
    private var brandRateLimitedUntil: [VehicleBrand: Date] = [:]
    /// Currently running sibling fetch, cancelled immediately by `interruptActiveScan()`.
    private var activeFetchTask: Task<VehicleState, Error>?
    private var interruptedByInteractiveWork = false

    /// Cadence knobs, injectable so tests do not wait real minutes.
    private let initialDelay: TimeInterval
    private let loopInterval: TimeInterval
    /// How often a fetch in flight is checked for an interactive operation that started under it.
    private let interruptionCheckInterval: TimeInterval

    private var loopTask: Task<Void, Never>?
    /// Pending one-shot passes, keyed so each can drop its own handle on completion. Cancelled
    /// wholesale by `stop()`.
    private var scheduledPasses: [UUID: Task<Void, Never>] = [:]
    private var scanInProgress = false

    /// Whether a per-brand scan finished cleanly, or hit a condition that aborts the whole pass
    /// (cancelled, the user switched vehicles, or an interactive operation started). The latter
    /// must not fall through to the next brand or the closing re-render.
    private enum PassOutcome { case completed, abort }

    init(context: any GarageScanContext,
         preferences: PreferencesStore,
         provider: @escaping (VehicleBrand) -> any VehicleProviding,
         hasResumableSession: @escaping (VehicleBrand) -> Bool,
         restoreDormantSession: @escaping (VehicleBrand) async throws -> Void,
         isVehicleDetached: @escaping (String) -> Bool = { _ in false },
         diagnosticsStore: GarageScanDiagnosticsStore = .shared,
         initialDelay: TimeInterval = 45,
         loopInterval: TimeInterval = 5 * 60,
         interruptionCheckInterval: TimeInterval = 0.25,
         asleepInterval: TimeInterval = 30 * 60,
         isNetworkReachable: @escaping () -> Bool = { true },
         observesSystemSleep: Bool = false,
         now: @escaping () -> Date = Date.init) {
        self.context = context
        self.preferences = preferences
        self.provider = provider
        self.hasResumableSession = hasResumableSession
        self.restoreDormantSession = restoreDormantSession
        self.isVehicleDetached = isVehicleDetached
        self.diagnosticsStore = diagnosticsStore
        self.initialDelay = initialDelay
        self.loopInterval = loopInterval
        self.interruptionCheckInterval = interruptionCheckInterval
        self.asleepInterval = asleepInterval
        self.isNetworkReachable = isNetworkReachable
        self.observesSystemSleep = observesSystemSleep
        self.now = now
    }

    /// Starts the periodic loop, cancelling any previous one first.
    func startLoop() {
        installSleepObservers()
        loopTask?.cancel()
        let initialDelay = self.initialDelay
        let loopInterval = self.loopInterval
        loopTask = Task { @MainActor [weak self] in
            // The lead delay applies once, before the loop; sleeping it inside the body
            // re-applied it every pass and made the steady-state cadence
            // initialDelay + loopInterval instead of loopInterval.
            do { try await Task.sleep(for: .seconds(initialDelay)) } catch { return }
            while !Task.isCancelled {
                guard let self else { return }
                await self.scanNow()
                do { try await Task.sleep(for: .seconds(loopInterval)) } catch { return }
            }
        }
    }

    /// Schedules one extra pass `seconds` from now – used right after a session is established,
    /// since the foreground loop only ever refreshes the selected car.
    func schedulePass(after seconds: TimeInterval) {
        let id = UUID()
        scheduledPasses[id] = Task { @MainActor [weak self] in
            defer { self?.scheduledPasses[id] = nil }
            do { try await Task.sleep(for: .seconds(seconds)) } catch { return }
            await self?.scanNow()
        }
    }

    /// Cancels the loop and every pending one-shot pass (termination, sign-out, brand switch).
    func stop() {
        loopTask?.cancel()
        loopTask = nil
        for task in scheduledPasses.values { task.cancel() }
        scheduledPasses.removeAll()
        for observer in sleepObservers { NSWorkspace.shared.notificationCenter.removeObserver(observer) }
        sleepObservers.removeAll()
        isSystemSleeping = false
    }

    /// A pass that starts while the Mac is going to sleep or waking has nothing to talk to, and
    /// its failures would be logged against every car. The observers deliver on the main queue,
    /// which is why they may touch this class's state directly.
    private func installSleepObservers() {
        guard observesSystemSleep, sleepObservers.isEmpty else { return }
        let center = NSWorkspace.shared.notificationCenter
        sleepObservers.append(center.addObserver(
            forName: NSWorkspace.willSleepNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.isSystemSleeping = true
                self.activeFetchTask?.cancel()
                self.activeFetchTask = nil
                for task in self.scheduledPasses.values { task.cancel() }
                self.scheduledPasses.removeAll()
            }
        })
        sleepObservers.append(center.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.isSystemSleeping = false
                // The network takes a moment to come back; the fleet list should not wait five
                // minutes for the next loop tick once it has.
                self.schedulePass(after: 20)
            }
        })
    }

    /// Cancels any sibling fetch currently in flight so interactive refreshes or remote
    /// commands do not wait for the fallback interruption-check timer.
    func interruptActiveScan() {
        guard let activeFetchTask else { return }
        interruptedByInteractiveWork = true
        activeFetchTask.cancel()
    }

    /// Runs one scan pass immediately. Public so the one-shot scheduler and tests can force one.
    func scanNow() async {
        guard let context else { return }
        guard !scanInProgress, !context.commandPipelineIsBusy else { return }
        // Never run inside a coordinator operation or a provider rate-limit pause: a scan
        // roughly doubles per-account request volume, which both extends the 429 backoff
        // window and starves the interactive paths (refresh, vehicle switching).
        guard !context.refreshPipelineIsBusy, !context.refreshPipelineIsRateLimited else { return }
        // Nothing to scan with: skip quietly rather than record a failed pass per brand.
        guard !isSystemSleeping, isNetworkReachable() else { return }
        scanInProgress = true
        defer { scanInProgress = false }

        let startedAt = now()
        vehiclesScannedThisPass = 0
        await diagnosticsStore.recordPassStart()

        let originalBrand = preferences.activeBrand
        var aborted = false
        for brand in VehicleBrand.allCases where hasResumableSession(brand) {
            guard !Task.isCancelled else {
                aborted = true
                break
            }
            if let until = brandRateLimitedUntil[brand], until > now() {
                continue
            }
            if brand == .polestar && preferences.polestarConnectionMode != .polestarID {
                let current = now()
                let pacing = DataPortalQuotaGovernor.pace(
                    requestedInterval: loopInterval,
                    used: PolestarDataPortalAPI.dailyCallCount,
                    secondsUntilReset: DataPortalQuotaGovernor.secondsUntilReset(now: current),
                    now: current
                )
                if pacing.isStretched {
                    logger.debug("Skipping Polestar garage scan to preserve Data Portal daily quota")
                    continue
                }
            }
            do {
                let outcome = try await DataPortalCause.$current.withValue(.garage) {
                    try await scan(brand: brand, originalBrand: originalBrand, context: context)
                }
                if outcome == .abort {
                    aborted = true
                    break
                }
                brandRateLimitedUntil[brand] = nil
                await diagnosticsStore.recordBrandSuccess(brand)
            } catch {
                let mapped = VehicleServiceError.map(error, provider: brand)
                if case .rateLimited(let retryAfter) = mapped {
                    let pause = min(max(retryAfter ?? 60, 60), 3_600)
                    brandRateLimitedUntil[brand] = now().addingTimeInterval(pause)
                }
                await diagnosticsStore.recordBrandFailure(brand, error: error)
                logger.debug("Background garage refresh for \(brand.rawValue, privacy: .public) failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
            }
        }
        if preferences.activeBrand != originalBrand { aborted = true }
        guard !aborted else {
            await diagnosticsStore.recordPassAborted(vehiclesScanned: vehiclesScannedThisPass)
            return
        }
        await diagnosticsStore.recordPassComplete(
            vehiclesScanned: vehiclesScannedThisPass,
            duration: max(0, now().timeIntervalSince(startedAt))
        )
        context.garageScanDidCompletePass()
    }

    /// Vehicles fetched during the pass currently running; folded into the diagnostics tally
    /// when the pass completes.
    private var vehiclesScannedThisPass = 0

    private func scan(brand: VehicleBrand, originalBrand: VehicleBrand,
                      context: any GarageScanContext) async throws -> PassOutcome {
        let provider = self.provider(brand)
        // Re-establish the dormant brand's session only when it has gone cold. It usually
        // hasn't between five-minute passes, and an unconditional restore forced a token grant
        // and a full vehicle re-discovery every pass – `fetchVehicleState` renews an expired
        // access token on its own.
        if brand != originalBrand {
            let warm = await provider.hasWarmSession
            if !warm { try await restoreDormantSession(brand) }
        }

        let selectedVIN = preferences.vin(for: brand)
        let providerCars = await provider.cars
        // Remember every discovered car, including a dormant account's, so a later sign-out can
        // tell a one-car account from one with a sibling even before this scan runs again.
        preferences.rememberKnownVINs(providerCars.map(\.vin), for: brand)
        var firstCarFailure: (any Error)?
        for car in providerCars {
            guard !Task.isCancelled, preferences.activeBrand == originalBrand,
                  !context.commandPipelineIsBusy, !context.refreshPipelineIsBusy else { return .abort }
            // If the user switched vehicles mid-scan, stand down at once: the coordinator
            // owns provider selection from that moment.
            if preferences.vin(for: brand) != selectedVIN { return .abort }
            if isVehicleDetached(car.vin) { continue }
            if brand == originalBrand && car.vin == selectedVIN { continue }
            // A car that looked asleep at the last fetch answers with the same old reading.
            if let record = lastFetch[car.vin], record.asleep,
               now().timeIntervalSince(record.at) < asleepInterval { continue }
            // The checks above run before the request leaves. A command, a refresh or a vehicle
            // switch can start while it is in flight, so the request itself yields to them.
            let fetched: VehicleState?
            do {
                fetched = try await fetchYieldingToInteractiveWork(
                    provider: provider, vin: car.vin, brand: brand, originalBrand: originalBrand,
                    selectedVIN: selectedVIN, context: context
                )
            } catch {
                // A car that fails every time must not keep the cars listed after it from being
                // read. A failure the whole account shares would only repeat for each of them.
                guard !Self.failureAffectsWholeBrand(error, brand: brand) else { throw error }
                logger.debug("Background refresh of one \(brand.rawValue, privacy: .public) car failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
                if firstCarFailure == nil { firstCarFailure = error }
                continue
            }
            guard let state = fetched else { return .abort }
            guard preferences.activeBrand == originalBrand,
                  preferences.vin(for: brand) == selectedVIN,
                  !Task.isCancelled, !context.commandPipelineIsBusy,
                  !context.refreshPipelineIsBusy else { return .abort }
            vehiclesScannedThisPass += 1
            lastFetch[car.vin] = FetchRecord(at: now(), asleep: state.hasOldData(at: now()))
            context.garageScanDidCaptureState(state)
        }
        // The other cars were read, but diagnostics must still show that this brand had a failure.
        if let firstCarFailure { throw firstCarFailure }
        return .completed
    }

    /// Whether a failed fetch says something about the account or the connection rather than the
    /// one car. A timeout counts as the car's own: a single slow vehicle can cause it.
    private static func failureAffectsWholeBrand(_ error: any Error, brand: VehicleBrand) -> Bool {
        let mapped = VehicleServiceError.map(error, provider: brand)
        switch mapped {
        case .rateLimited: return true
        case .network(let urlError): return urlError.code != .timedOut
        default: return mapped.requiresAuthentication || !mapped.allowsAutomaticRetry
        }
    }

    /// Fetches one sibling's state, cancelling the request as soon as interactive work needs the
    /// provider: a remote command, a refresh or vehicle switch, or a change of the active brand or
    /// selection. Returns `nil` when the request was given up for that reason, which ends the pass.
    private func fetchYieldingToInteractiveWork(
        provider: any VehicleProviding, vin: String, brand: VehicleBrand,
        originalBrand: VehicleBrand, selectedVIN: String, context: any GarageScanContext
    ) async throws -> VehicleState? {
        interruptedByInteractiveWork = false
        let fetch = Task { try await provider.fetchVehicleState(vin: vin, features: .garageScan) }
        activeFetchTask = fetch
        defer { activeFetchTask = nil }
        let interval = interruptionCheckInterval
        let watcher = Task { @MainActor [weak self, weak context] () -> Bool in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(interval))
                guard let self, let context, !Task.isCancelled else { return false }
                if context.commandPipelineIsBusy || context.refreshPipelineIsBusy
                    || self.preferences.activeBrand != originalBrand
                    || self.preferences.vin(for: brand) != selectedVIN {
                    self.interruptedByInteractiveWork = true
                    fetch.cancel()
                    return true
                }
            }
            return false
        }
        defer { watcher.cancel() }
        do {
            let state = try await withTaskCancellationHandler {
                try await fetch.value
            } onCancel: {
                fetch.cancel()
            }
            return interruptedByInteractiveWork || Task.isCancelled ? nil : state
        } catch {
            // Only a request cancelled by interactive work or task cancellation is an interruption;
            // any other failure is the provider's own and is reported as before.
            watcher.cancel()
            let watcherInterrupted = await watcher.value
            if interruptedByInteractiveWork || watcherInterrupted || (error is CancellationError && Task.isCancelled) {
                return nil
            }
            throw error
        }
    }
}
