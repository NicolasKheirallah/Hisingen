import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Regression coverage for same-account, same-brand multi-vehicle selection.
///
/// The original failure: with two cars on one brand's account the switcher locked up after
/// a single use. `statusController.activeVin` was only ever synced from `onCars` (fired by
/// session establishment, never by a switch), so the UI-level `vin != activeVin` guard kept
/// vetoing switches BACK to the launch vehicle while `RefreshCoordinator`'s own
/// `vin != preferences.vin` guard vetoed repeating the forward switch – and every path
/// (chips, switcher menu, ⌃⌥[ / ⌃⌥] cycling, context menu) funnels through those guards.
@MainActor
struct MultiVehicleSelectionTests {
    private static let vinA = "YV1AAAA1111111111"
    private static let vinB = "YV2BBBB2222222222"

    private func makeDefaults() throws -> (UserDefaults, String) {
        let suiteName = TestDefaults.suite("HisingenTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suiteName))
        return (defaults, suiteName)
    }

    @discardableResult
    private func makeCoordinator(
        provider: TwoCarProvider,
        defaults: UserDefaults,
        preferences: PreferencesStore,
        selectionRetryDelay: TimeInterval = 0.05
    ) -> RefreshCoordinator {
        let coordinator = RefreshCoordinator(
            api: provider,
            stateStore: VehicleStateStore(defaults: defaults, database: .inMemory()),
            observesEnvironment: false,
            imageCache: CarImageCache(),
            preferences: preferences,
            sessionManager: SessionManager(readPassword: { nil }, clearPassword: {}),
            retryDelay: { _, _, _ in 0.01 },
            selectionRetryDelay: selectionRetryDelay
        )
        return coordinator
    }

    /// One-shot continuation helper: resumes exactly once, on the first matching event.
    private final class OnceBox<T: Sendable>: @unchecked Sendable {
        private let lock = NSLock()
        private var continuation: CheckedContinuation<T, Never>?
        init(_ continuation: CheckedContinuation<T, Never>) { self.continuation = continuation }
        func resume(_ value: T) {
            lock.lock(); defer { lock.unlock() }
            guard let pending = continuation else { return }
            continuation = nil
            pending.resume(returning: value)
        }
    }

    private func awaitState(
        _ coordinator: RefreshCoordinator, vin: String? = nil
    ) async -> VehicleState {
        await withCheckedContinuation { (continuation: CheckedContinuation<VehicleState, Never>) in
            let box = OnceBox(continuation)
            let existing = coordinator.onEvent
            coordinator.onEvent = { event in
                existing?(event)
                guard case .state(let state) = event else { return }
                if let vin, state.identity.vin != vin { return }
                box.resume(state)
            }
        }
    }

    private func awaitError(_ coordinator: RefreshCoordinator) async -> VehicleServiceError {
        await withCheckedContinuation { (continuation: CheckedContinuation<VehicleServiceError, Never>) in
            let box = OnceBox(continuation)
            let existing = coordinator.onEvent
            coordinator.onEvent = { event in
                existing?(event)
                switch event {
                case .failed(let error), .switchPaused(let error): box.resume(error)
                default: break
                }
            }
        }
    }

    @Test
    func switchingBetweenTwoSameAccountCarsWorksRoundTrip() async throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.vin = Self.vinA
        let provider = TwoCarProvider(vins: [Self.vinA, Self.vinB])
        let coordinator = makeCoordinator(provider: provider, defaults: defaults, preferences: preferences)

        var selections: [String] = []
        var switchPendingFlags: [Bool] = []
        coordinator.onEvent = { event in
            switch event {
            case .selectionChanged(let vin): selections.append(vin)
            case .sessionEstablished(_, let vin): selections.append(vin)
            case .diagnostics(let snapshot):
                switchPendingFlags.append(snapshot.vehicleSwitchPending)
            default: break
            }
        }

        coordinator.start(preferredVIN: Self.vinA)
        _ = await awaitState(coordinator, vin: Self.vinA)
        #expect(preferences.vin == Self.vinA)

        // Forward switch.
        coordinator.selectCar(vin: Self.vinB)
        let stateB = await awaitState(coordinator, vin: Self.vinB)
        #expect(stateB.identity.vin == Self.vinB)
        #expect(preferences.vin == Self.vinB)

        // Switch back – this was the direction permanently blocked before the fix.
        coordinator.selectCar(vin: Self.vinA)
        let stateA = await awaitState(coordinator, vin: Self.vinA)
        #expect(stateA.identity.vin == Self.vinA)
        #expect(preferences.vin == Self.vinA)

        let orderRoundTrip = await provider.selectionOrder
        #expect(orderRoundTrip == [Self.vinB, Self.vinA])
        #expect(selections.contains(Self.vinB))
        #expect(selections.contains(Self.vinA))

        // Diagnostics must expose an unresolved switch (support-bundle visibility for
        // exactly the state where the original lockup lived) and settle to false once
        // the last selection resolves.
        #expect(switchPendingFlags.contains(true), "Switch-in-progress must be visible in diagnostics")
        if let lastFlag = switchPendingFlags.last {
            #expect(!(lastFlag), "Diagnostics must report the switch as resolved afterwards")
        }
        coordinator.stop()
    }

    @Test
    func retryingAFailedSwitchIsAllowed() async throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.vin = Self.vinA
        let provider = TwoCarProvider(vins: [Self.vinA, Self.vinB])
        // First attempt to select B fails terminally; the optimistic preferences write has
        // already happened at that point, so the old `vin != preferences.vin` guard made a
        // manual retry a silent no-op and the user could never reach car B again.
        await provider.setFailingVIN(Self.vinB)
        let coordinator = makeCoordinator(provider: provider, defaults: defaults, preferences: preferences)

        coordinator.start(preferredVIN: Self.vinA)
        _ = await awaitState(coordinator, vin: Self.vinA)

        coordinator.selectCar(vin: Self.vinB)
        let error = await awaitError(coordinator)
        guard case .notConfigured = error else {
            Issue.record("Expected terminal notConfigured error, got \(error)")
            return
        }
        #expect(preferences.vin == Self.vinB, "Selection is recorded optimistically")
        let attemptsBeforeRetry = await provider.selectCount
        #expect(attemptsBeforeRetry > 1, "The coordinator retried the raced selection before surfacing the error")

        // The user clicks the same car again: the retry must run, not be swallowed.
        // (Under the old guard this click was a silent no-op because the optimistic
        // `preferences.vin` write had already recorded car B.)
        await provider.setFailingVIN(nil)
        coordinator.selectCar(vin: Self.vinB)
        _ = await awaitState(coordinator, vin: Self.vinB)
        #expect(preferences.vin == Self.vinB)
        let attemptsAfterRetry = await provider.selectCount
        #expect(attemptsAfterRetry == attemptsBeforeRetry + 1, "Exactly one more provider attempt")
        coordinator.stop()
    }

    @Test
    func racedSelectionAutoRecoversWithoutTerminalError() async throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.vin = Self.vinA
        let provider = TwoCarProvider(vins: [Self.vinA, Self.vinB])
        await provider.setFailingVIN(Self.vinB, onceOnly: true)
        let coordinator = makeCoordinator(provider: provider, defaults: defaults, preferences: preferences,
                                          selectionRetryDelay: 0.02)

        var surfacedErrors: [VehicleServiceError] = []
        coordinator.onEvent = { event in
            guard case .failed(let error) = event else { return }
            surfacedErrors.append(error)
        }

        coordinator.start(preferredVIN: Self.vinA)
        _ = await awaitState(coordinator, vin: Self.vinA)

        // The first selectCar fails with notConfigured (the shape Polestar reports when the
        // background garage scan flips the shared selection mid-discovery). The coordinator
        // must retry on its own instead of dead-ending the refresh loop.
        coordinator.selectCar(vin: Self.vinB)
        let stateB = await awaitState(coordinator, vin: Self.vinB)
        #expect(stateB.identity.vin == Self.vinB)
        #expect(preferences.vin == Self.vinB)
        let attemptsRaced = await provider.selectCount
        #expect(attemptsRaced == 2, "Expected exactly one automatic retry after the raced failure")
        #expect(surfacedErrors.isEmpty, "Transient race must not surface as an error")
        coordinator.stop()
    }

    @Test
    func selectingTheSettledCurrentCarIsANoOp() async throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.vin = Self.vinA
        let provider = TwoCarProvider(vins: [Self.vinA, Self.vinB])
        let coordinator = makeCoordinator(provider: provider, defaults: defaults, preferences: preferences)

        coordinator.start(preferredVIN: Self.vinA)
        _ = await awaitState(coordinator, vin: Self.vinA)
        let selectsBefore = await provider.selectCount
        let fetchesBefore = await provider.fetchCount

        coordinator.selectCar(vin: Self.vinA)
        // TESTS-11: no fixed sleep. Wait until the provider counters have been stable for
        // several consecutive polls so any stray selection/fetch a regression introduces
        // has ample time to land before the negative assertion reads them.
        await awaitStable { (await provider.selectCount) + (await provider.fetchCount) }

        let selectsAfter = await provider.selectCount
        let fetchesAfter = await provider.fetchCount
        #expect(selectsAfter == selectsBefore, "Settled re-selection must not hit the provider")
        #expect(fetchesAfter == fetchesBefore)
        #expect(preferences.vin == Self.vinA)
        coordinator.stop()
    }
}

/// Two-vehicle provider with injectable per-VIN selection failures.
private actor TwoCarProvider: VehicleProviding {
    nonisolated let brand: VehicleBrand = .polestar
    let vins: [String]
    var hasWarmSession: Bool { !vins.isEmpty }
    private(set) var selectionOrder: [String] = []
    private(set) var selectCount = 0
    private(set) var fetchCount = 0
    var failingVIN: String?
    var failOnlyOnce = false

    init(vins: [String]) { self.vins = vins }

    var cars: [CarSummary] { vins.map { CarSummary(vin: $0, title: $0) } }

    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws {}
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws {}
    func resetSession() async {}
    func signOut() async throws {}
    func resolvedVIN(preferred: String?) -> String? {
        if let preferred, vins.contains(preferred) { return preferred }
        return vins.first
    }

    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws {}

    private func prepare(vin: String) throws {
        selectCount += 1
        if vin == failingVIN {
            if failOnlyOnce { failingVIN = nil } else { selectionOrder.append(vin) }
            throw PolestarError.notConfigured
        }
        selectionOrder.append(vin)
    }

    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState {
        if fetchCount > 0 { try prepare(vin: vin) }
        fetchCount += 1
        try await Task.sleep(nanoseconds: 20_000_000)
        return vehicle(vin: vin)
    }

    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        RemoteCommandResult(outcome: .completed, message: nil)
    }

    func setFailingVIN(_ vin: String?, onceOnly: Bool = false) {
        failingVIN = vin
        failOnlyOnce = onceOnly
    }
}
