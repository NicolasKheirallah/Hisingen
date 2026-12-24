import Foundation
import HisingenIntents
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The awaited dispatch seam: URL routes, Shortcuts intents, and the Controls tab must all
/// get the same answer for the same Remote Command – the brand policy lives in
/// `CapabilityGate` + `ProviderCommandCatalog`, never in an entry point. Serialized: the
/// dispatch hub holds process-wide state.
@Suite("Remote command dispatch", .serialized)
struct RemoteCommandDispatchTests {
    private let vin = "YSMDISPATCH01"

    // MARK: - URL router

    /// Regression: the router used to refuse every Polestar write with a
    /// "paired mobile devices" notice while the Controls tab dispatched the same command
    /// happily. Deep links now share the one gate-backed policy.
    @Test
    @MainActor
    func deepLinkLockRoutesOnBothBrands() {
        for brand in [VehicleBrand.polestar, .volvo] {
            let context = RouterContextMock(activeBrand: brand)
            let router = URLCommandRouter(context: context)
            router.route(URL(string: "hisingen://lock")!)
            #expect(context.commands == [.lock])
            #expect(context.notices.isEmpty)
        }
    }

    @Test
    @MainActor
    func deepLinkChargeTargetStaysPolestarOnly() {
        let polestar = RouterContextMock(activeBrand: .polestar)
        URLCommandRouter(context: polestar).route(URL(string: "hisingen://charge-target?percent=70")!)
        #expect(polestar.commands == [.setChargeTarget(70)])

        // Volvo's official API exposes no charging writes – a capability fact, not policy.
        let volvo = RouterContextMock(activeBrand: .volvo)
        URLCommandRouter(context: volvo).route(URL(string: "hisingen://charge-target?percent=70")!)
        #expect(volvo.commands.isEmpty)
        #expect(volvo.notices.count == 1)
    }

    @Test
    @MainActor
    func deepLinkVINQueryDispatchesOneAtomicTargetedCommand() {
        let context = RouterContextMock(activeBrand: .volvo)
        let router = URLCommandRouter(context: context)
        router.route(URL(string: "hisingen://lock?vin=YSMZTEST01")!)
        #expect(context.selectedVINs.isEmpty)
        #expect(context.commandTargets == ["YSMZTEST01"])
        #expect(context.commands == [.lock])
    }

    @Test func calendarConsumesOnlySentOrTerminalOutcomes() {
        #expect(CalendarPreconditioningDispatchDecision.consumesOccurrence(.sent(.accepted)))
        #expect(CalendarPreconditioningDispatchDecision.consumesOccurrence(.refused(reason: "disabled")))
        #expect(!CalendarPreconditioningDispatchDecision.consumesOccurrence(.deferred(reason: "busy")))
    }

    // MARK: - Dispatch hub

    /// Install-before-wait: a context already installed resolves immediately.
    @Test
    @MainActor
    func installedContextResolvesWaitersImmediately() async {
        AutomationHandoff.resetForTesting()
        let context = DispatchMock(enabledFeatures: [.remoteLocks], vin: vin)
        AutomationHandoff.install(context)
        let awaited = await AutomationHandoff.waitForContext()
        #expect(awaited === context)
    }

    /// Wait-before-install: a shortcut that fires while the app is still launching waits
    /// for the shell to finish composition instead of round-tripping through a URL open.
    @Test
    @MainActor
    func waitersResumeWhenTheShellInstallsLater() async {
        AutomationHandoff.resetForTesting()
        async let awaited: (any RemoteCommandDispatching)? = AutomationHandoff.waitForContext()
        try? await Task.sleep(for: .milliseconds(10))
        let late = DispatchMock(enabledFeatures: [.remoteLocks], vin: vin)
        AutomationHandoff.install(late)
        let resolved = await awaited
        #expect(resolved === late)
    }

    /// A shortcut that is cancelled while it waits for launch stops waiting and leaves no
    /// continuation behind.
    @Test
    @MainActor
    func cancellingAWaitingShortcutReleasesItsWaiter() async {
        AutomationHandoff.resetForTesting()
        let waiting = Task { @MainActor in await AutomationHandoff.waitForContext() }
        await eventually { AutomationHandoff.pendingContextWaiterCount == 1 }
        waiting.cancel()
        let result = await waiting.value
        await eventually { AutomationHandoff.pendingContextWaiterCount == 0 }
        #expect(result == nil)
        #expect(AutomationHandoff.pendingContextWaiterCount == 0)

        let alreadyCancelled = Task { @MainActor in
            await Task.yield()
            return await AutomationHandoff.waitForContext()
        }
        alreadyCancelled.cancel()
        #expect(await alreadyCancelled.value == nil)
    }

    /// The intents' full path: resolve → select → dispatch → dialog copy.
    @Test
    @MainActor
    func sendSelectsTheVehicleAndDescribesTheOutcome() async {
        AutomationHandoff.resetForTesting()
        let scoped = ScopedPreferences(label: "remote-command-dispatch-send")
        let preferences = scoped.store
        preferences.vin = vin
        preferences.setVin(vin, for: .volvo)
        preferences.setVehicleNickname("My Volvo", for: vin)

        let context = DispatchMock(enabledFeatures: [.remoteLocks], vin: vin)
        AutomationHandoff.install(context)
        let dialog = await AutomationHandoff.send(.lock, vehicle: "My Volvo", preferences: preferences)
        #expect(context.selectedVINs == [vin])
        #expect(context.provider.executedCommands == [.lock])
        #expect(dialog == L10n.text("Command accepted; waiting for the vehicle to report the result."))
    }

    /// Gate refusals surface as dialog text without a provider round-trip.
    @Test
    @MainActor
    func sendSurfacesGateRefusalReasons() async {
        AutomationHandoff.resetForTesting()
        let scoped = ScopedPreferences(label: "remote-command-dispatch-refusal")
        let preferences = scoped.store

        let context = DispatchMock(enabledFeatures: [], vin: vin)
        AutomationHandoff.install(context)
        let dialog = await AutomationHandoff.send(.honkAndFlash, vehicle: nil, preferences: preferences)
        #expect(!(dialog.isEmpty))
        #expect(context.provider.executedCommands == [])
    }

    /// Volvo lock without the Approved scope tier is refused by the shared gate – the same
    /// answer the Controls tab now gives (both read the same precondition).
    @Test
    @MainActor
    func volvoLockWithoutApprovedScopesIsRefused() async {
        AutomationHandoff.resetForTesting()
        let scoped = ScopedPreferences(label: "remote-command-dispatch-scopes")
        let preferences = scoped.store

        let context = DispatchMock(
            enabledFeatures: [.remoteLocks], vin: vin, brand: .volvo,
            restrictedScopesEnabled: false)
        AutomationHandoff.install(context)
        let dialog = await AutomationHandoff.send(.lock, vehicle: nil, preferences: preferences)
        #expect(context.provider.executedCommands == [])
        #expect(dialog == CommandAvailability.requiresAccountApproval.shortReason)
    }

    // MARK: - Widget intents

    /// The widget buttons use the same adapter the app registers at launch, so a lock from the
    /// widget resolves the vehicle, runs the shared gate and reaches the provider exactly as a
    /// Controls-tab lock does.
    @Test
    @MainActor
    func widgetIntentHandlerRoutesLockThroughTheSharedGate() async throws {
        AutomationHandoff.resetForTesting()
        defer { AutomationHandoff.resetForTesting() }
        let scoped = ScopedPreferences(label: "widget-intent-lock")
        let preferences = scoped.store
        preferences.vin = vin
        preferences.setVin(vin, for: .volvo)

        let context = DispatchMock(enabledFeatures: [.remoteLocks], vin: vin)
        AutomationHandoff.install(context)

        let message = try await WidgetIntentCommandHandler(preferences: preferences)
            .perform(.lock, vin: nil)

        #expect(context.provider.executedCommands == [.lock])
        #expect(message == L10n.text("Command accepted; waiting for the vehicle to report the result."))
    }

    /// A refused widget command returns the gate's own sentence; the shared intent wraps that
    /// in its dialog, so the reader sees why the tap did nothing.
    @Test
    @MainActor
    func widgetIntentHandlerReturnsTheGateRefusalReason() async throws {
        AutomationHandoff.resetForTesting()
        defer { AutomationHandoff.resetForTesting() }
        let scoped = ScopedPreferences(label: "widget-intent-refusal")
        let preferences = scoped.store
        preferences.vin = vin
        preferences.setVin(vin, for: .volvo)

        let context = DispatchMock(
            enabledFeatures: [.remoteLocks], vin: vin, brand: .volvo,
            restrictedScopesEnabled: false)
        AutomationHandoff.install(context)

        let message = try await WidgetIntentCommandHandler(preferences: preferences)
            .perform(.lock, vin: nil)

        #expect(context.provider.executedCommands.isEmpty)
        #expect(message == CommandAvailability.requiresAccountApproval.shortReason)
    }

    /// The four real Control Center actions map to the Remote Command each control names, and
    /// each one reaches the provider through the same gate as its Controls-tab counterpart.
    @Test
    @MainActor
    func widgetIntentHandlerMapsTheControlCenterActions() async throws {
        AutomationHandoff.resetForTesting()
        defer { AutomationHandoff.resetForTesting() }
        let cases: [(VehicleWidgetCommand, Set<AppFeature>, RemoteCommand)] = [
            (.unlock, [.remoteLocks], .unlock),
            (.honkAndFlash, [.remoteHonkFlash], .honkAndFlash),
            (.startChargingOverride, [.remoteCharging], .startChargingOverride),
            (.startPreCleaning, [.remotePreCleaning], .startPreCleaning),
        ]
        for (command, features, expected) in cases {
            AutomationHandoff.resetForTesting()
            let scoped = ScopedPreferences(label: "widget-control-\(command.rawValue)")
            let preferences = scoped.store
            preferences.vin = vin
            preferences.setVin(vin, for: .polestar)
            let context = DispatchMock(enabledFeatures: features, vin: vin)
            AutomationHandoff.install(context)

            _ = try await WidgetIntentCommandHandler(preferences: preferences)
                .perform(command, vin: nil)

            #expect(context.provider.executedCommands == [expected],
                    "\(command.rawValue) should dispatch \(expected.identifier)")
        }
    }

    /// Refresh is not a remote command: the widget uses the same launch-installed refresh action
    /// as the panel and the Shortcuts intent.
    @Test
    @MainActor
    func widgetIntentHandlerUsesTheInstalledRefreshAction() async throws {
        AutomationHandoff.resetForTesting()
        defer { AutomationHandoff.resetForTesting() }
        var refreshes = 0
        AutomationHandoff.installRefreshAction { refreshes += 1 }

        let message = try await WidgetIntentCommandHandler(preferences: ScopedPreferences(label: "widget-intent-refresh").store)
            .perform(.refresh, vin: nil)

        #expect(refreshes == 1)
        #expect(message == L10n.text("Refresh requested – Hisingen is fetching the latest vehicle data."))
    }

    @Test
    @MainActor
    func widgetIntentHandlerReportsTheLaunchWindowForRefresh() async throws {
        AutomationHandoff.resetForTesting()
        defer { AutomationHandoff.resetForTesting() }

        let message = try await WidgetIntentCommandHandler(preferences: ScopedPreferences(label: "widget-intent-refresh-missing").store)
            .perform(.refresh, vin: nil)

        #expect(message == L10n.text("Hisingen is still launching. Try again in a moment."))
    }

    // MARK: - Optimistic state patch

    @MainActor
    private func makeContext(
        features: Set<AppFeature>,
        brand: VehicleBrand = .polestar,
        now: @escaping () -> Date = Date.init
    ) -> DispatchMock {
        AutomationHandoff.resetForTesting()
        let context = DispatchMock(enabledFeatures: features, vin: vin, brand: brand, now: now)
        AutomationHandoff.install(context)
        return context
    }

    @Test
    @MainActor
    func successfulStartClimateFlipsOptimisticStateImmediately() async {
        let context = makeContext(features: [.remoteClimate])
        context.vehicleState?.climateStatus = VehicleClimateStatus(
            activity: .idle, timeRemainingMinutes: nil, timerTriggered: false)

        let outcome = await context.perform(
            .startClimate(temperatureCelsius: 21, frontLeftSeat: .off, frontRightSeat: .off,
                          rearLeftSeat: .off, rearRightSeat: .off, steeringWheel: .off),
            origin: .userInitiated)

        guard case .sent = outcome else { Issue.record("Expected the command to be sent"); return }
        // The patched temperature matches what was executed; cars without selectable
        // temperature fall back to 22 °C.
        guard case .startClimate(let executedTemperature, _, _, _, _, _) =
                context.provider.executedCommands.first else {
            Issue.record("Expected a start-climate execution")
            return
        }
        #expect(context.vehicleState?.climateStatus?.activity == .heating)
        #expect(context.vehicleState?.climateStatus?.requestedTemperatureCelsius == Double(executedTemperature > 0 ? executedTemperature : 22))
        #expect(context.vehicleState?.commandState.optimisticLockUntil != nil)
        #expect(context.vehicleState?.commandState.receipt?.commandIdentifier == "start-climate")
    }

    @Test
    @MainActor
    func successfulStopClimateOptimisticallyIdles() async {
        let context = makeContext(features: [.remoteClimate])
        context.vehicleState?.climateStatus = VehicleClimateStatus(
            activity: .heating, timeRemainingMinutes: 20, timerTriggered: false)

        _ = await context.perform(.stopClimate, origin: .userInitiated)

        #expect(context.vehicleState?.climateStatus?.activity == .idle)
        #expect(context.vehicleState?.climateStatus?.timeRemainingMinutes == nil)
        #expect(context.vehicleState?.commandState.optimisticLockUntil != nil)
    }

    @Test
    @MainActor
    func volvoClimateAcknowledgementDoesNotCreateOptimisticWaitingState() async {
        let context = makeContext(features: [.remoteClimate], brand: .volvo)
        let command = RemoteCommand.startClimate(
            temperatureCelsius: 22,
            frontLeftSeat: .off,
            frontRightSeat: .off,
            rearLeftSeat: .off,
            rearRightSeat: .off,
            steeringWheel: .off
        )

        guard case .sent = await context.perform(command, origin: .userInitiated) else {
            Issue.record("Expected provider acknowledgement")
            return
        }
        #expect(context.vehicleState?.climateStatus == nil)
        guard case .acknowledged = context.vehicleState?.commandState.receipt?.status else {
            Issue.record("Expected an acknowledged terminal receipt")
            return
        }
    }

    @Test
    @MainActor
    func successfulLockUnlockFlipOptimisticExterior() async {
        let context = makeContext(features: [.remoteLocks])
        context.vehicleState?.exteriorStatus = ExteriorSnapshot(
            openings: [OpeningReading(opening: .tailgate, state: .closed)],
            isLocked: false, alarmTriggered: false)

        _ = await context.perform(.lock, origin: .userInitiated)
        #expect(context.vehicleState?.exteriorStatus?.isLocked == true)

        _ = await context.perform(.unlock, origin: .userInitiated)
        #expect(context.vehicleState?.exteriorStatus?.isLocked == false)
    }

    @Test
    @MainActor
    func completedCommandDoesNotMutateVehicleSelectedDuringProviderExecution() async {
        let context = makeContext(features: [.remoteLocks])
        context.vehicleState?.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: false, alarmTriggered: false)
        context.provider.suspendNextExecution()

        let task = Task { await context.perform(.lock, origin: .userInitiated) }
        await context.provider.waitForExecutionStart()

        var secondVehicle = context.vehicleState!
        secondVehicle.identity.vin = "YSMSECOND02"
        secondVehicle.identity.modelName = "Polestar 3"
        secondVehicle.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: false, alarmTriggered: false)
        context.preferences.vin = secondVehicle.identity.vin
        context.vehicleState = secondVehicle

        context.provider.resumeExecution()
        let outcome = await task.value

        guard case .sent(.completed) = outcome else {
            Issue.record("Expected the original command to complete")
            return
        }
        #expect(context.vehicleState?.identity.vin == "YSMSECOND02")
        #expect(context.vehicleState?.exteriorStatus?.isLocked == false)
        #expect(context.vehicleState?.commandState.receipt == nil)
        #expect(context.confirmationCount == 1)
        #expect(context.presentations.last?.target?.vin == vin)
        #expect(context.presentations.last?.message.contains("Polestar 2") == true)
    }

    @Test
    @MainActor
    func injectedTimeSourceDefinesReceiptAndOptimisticTimestamps() async throws {
        let fixedNow = Date(timeIntervalSince1970: 1_750_000_000)
        let context = makeContext(features: [.remoteLocks], now: { fixedNow })
        context.vehicleState?.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: false, alarmTriggered: false)

        _ = await context.perform(.lock, origin: .userInitiated)

        let issuedAt = try #require(context.vehicleState?.commandState.receipt?.issuedAt)
        #expect(issuedAt == fixedNow)
        #expect(context.vehicleState?.freshness.fetchedAt == fixedNow)
        #expect(context.vehicleState?.commandState.optimisticLockUntil == fixedNow.addingTimeInterval(90))
    }

    @Test
    @MainActor
    func volvoUnlockDoesNotFlipOptimisticExterior() async {
        let context = makeContext(features: [.remoteLocks], brand: .volvo)
        context.vehicleState?.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: true, alarmTriggered: false)

        _ = await context.perform(.unlock, origin: .userInitiated)

        #expect(context.vehicleState?.exteriorStatus?.isLocked == true)
    }

    @Test
    @MainActor
    func trunkUnlockDoesNotFlipCentralLock() async {
        let context = makeContext(features: [.remoteLocks])
        context.vehicleState?.exteriorStatus = ExteriorSnapshot(
            openings: [OpeningReading(opening: .tailgate, state: .closed)],
            isLocked: true, alarmTriggered: false)

        _ = await context.perform(.unlockTrunk, origin: .userInitiated)

        #expect(context.vehicleState?.exteriorStatus?.isLocked == true)
    }

    @Test
    @MainActor
    func preCleaningPatchesAirQualityNotClimate() async {
        let context = makeContext(features: [.remotePreCleaning])
        context.vehicleState?.airQuality = VehicleAirQuality(cleaningState: .off)

        _ = await context.perform(.startPreCleaning, origin: .userInitiated)

        #expect(context.vehicleState?.airQuality?.cleaningState == .on)
        #expect(context.vehicleState?.climateStatus == nil)
        #expect(context.vehicleState?.commandState.optimisticLockUntil != nil)

        _ = await context.perform(.stopPreCleaning, origin: .userInitiated)
        #expect(context.vehicleState?.airQuality?.cleaningState == .off)
    }

    @Test
    @MainActor
    func successfulChargeTargetPatchOptimistically() async {
        let context = makeContext(features: [.remoteCharging])
        context.vehicleState?.energy.targetPercentage = 70

        _ = await context.perform(.setChargeTarget(80), origin: .userInitiated)

        #expect(context.vehicleState?.energy.targetPercentage == 80)
        #expect(context.vehicleState?.commandState.optimisticLockUntil != nil)
    }

    /// A command blocked on missing authorization must offer that step where the refusal is read.
    /// Printing directions to a control on another screen is what made the block look dead.
    @Test
    @MainActor
    func unauthorizedCommandOffersTheAuthorizationRemedy() async {
        let context = makeContext(features: [.remoteLocks])
        context.provider.failure = RemoteCommandError.authorizationRequired

        let outcome = await context.perform(.lock, origin: .userInitiated)

        guard case .refused = outcome else { Issue.record("Expected refusal"); return }
        #expect(context.presentations.last?.remedy == .authorizeRemoteCommands)
        #expect(context.presentations.last?.success == false)
    }

    @Test
    @MainActor
    func anOrdinaryFailureOffersNoRemedy() async {
        let context = makeContext(features: [.remoteLocks])
        context.provider.failure = RemoteCommandError.rejected(nil)

        _ = await context.perform(.lock, origin: .userInitiated)

        #expect(context.presentations.last?.remedy == nil)
    }

    @Test
    @MainActor
    func failedCommandDoesNotPatchState() async {
        let context = makeContext(features: [.remoteCharging])
        context.vehicleState?.energy.targetPercentage = 70
        context.provider.failure = RemoteCommandError.rejected(nil)

        let outcome = await context.perform(.setChargeTarget(80), origin: .userInitiated)

        guard case .refused = outcome else { Issue.record("Expected refusal"); return }
        #expect(context.vehicleState?.energy.targetPercentage == 70)
        #expect(context.vehicleState?.commandState.optimisticLockUntil == nil)
        #expect(context.vehicleState?.commandState.receipt == nil)
    }
}

// MARK: - Mocks

@MainActor
private final class RouterContextMock: URLCommandRouterContext {
    let activeBrand: VehicleBrand
    var defaultRemoteClimateTemperatureCelsius: Double { 21 }
    private(set) var selectedVINs: [String] = []
    private(set) var commands: [RemoteCommand] = []
    private(set) var commandTargets: [String?] = []
    private(set) var notices: [(String, String)] = []

    init(activeBrand: VehicleBrand) { self.activeBrand = activeBrand }

    func handleOAuthCallback(_ url: URL) {}
    func selectVehicle(vin: String) { selectedVINs.append(vin) }
    func selectVehicleByIndex(_ index: Int) {}
    func showSettings(destination: SettingsDestination?) {}
    func toggleSettings() {}
    func togglePopover() {}
    func refreshNow() {}
    func performRemoteCommand(_ command: RemoteCommand, targetVIN: String?) {
        commands.append(command)
        commandTargets.append(targetVIN)
    }
    func notifyCommandNotice(title: String, body: String) { notices.append((title, body)) }
}

/// Records what actually reached the provider – the real signal behind "was it sent".
@MainActor
private final class RecordingProvider: RemoteCommandExecuting {
    nonisolated let brand: VehicleBrand
    private(set) var executedCommands: [RemoteCommand] = []
    private(set) var executionStartedAt: Date?
    var failure: (any Error)?
    private var shouldSuspendExecution = false
    private var executionContinuation: CheckedContinuation<Void, Never>?
    private var startWaiters: [CheckedContinuation<Void, Never>] = []

    init(brand: VehicleBrand) { self.brand = brand }

    func suspendNextExecution() {
        shouldSuspendExecution = true
    }

    func waitForExecutionStart() async {
        guard executionStartedAt == nil else { return }
        await withCheckedContinuation { startWaiters.append($0) }
    }

    func resumeExecution() {
        executionContinuation?.resume()
        executionContinuation = nil
    }

    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        if let failure { throw failure }
        executionStartedAt = Date()
        executedCommands.append(command)
        startWaiters.forEach { $0.resume() }
        startWaiters.removeAll()
        if shouldSuspendExecution {
            shouldSuspendExecution = false
            await withCheckedContinuation { executionContinuation = $0 }
        }
        return RemoteCommandResult(outcome: .completed, message: nil)
    }
}

@MainActor
private final class DispatchMock: RemoteCommandDispatching, CommandExecutionContext {
    let provider: RecordingProvider
    let preferences: PreferencesStore
    var vehicleState: VehicleState?
    var sessionIsValid = true
    private(set) var selectedVINs: [String] = []
    private(set) var confirmationCount = 0
    private(set) var presentations: [(
        title: String, message: String, success: Bool, target: RemoteCommandTarget?,
        command: RemoteCommand, remedy: RemoteCommandRemedy?
    )] = []
    private let now: () -> Date
    /// The production receipt ledger, so filing (including the Remote Command target
    /// comparison) is the real rule rather than a hand-copied branch in this mock.
    private let receipts: CommandReceiptLedger
    // `removePersistentDomain` is thread-safe; nonisolated(unsafe) exists only so `deinit`
    // can perform the guaranteed cleanup.
    private let scopedSuite: String
    nonisolated(unsafe) private let scopedDefaults: UserDefaults

    /// Each instance gets its own isolated defaults suite (removed on deinit), so parallel
    /// tests never share feature selections or brand state and runs leak no plists.
    init(enabledFeatures: Set<AppFeature>, vin: String,
         brand: VehicleBrand = .polestar, restrictedScopesEnabled: Bool = true,
         now: @escaping () -> Date = Date.init) {
        self.provider = RecordingProvider(brand: brand)
        self.now = now
        scopedSuite = TestDefaults.suite("RemoteCommandDispatchTests.mock.\(UUID().uuidString)")
        scopedDefaults = UserDefaults(suiteName: scopedSuite)!
        self.preferences = PreferencesStore(defaults: scopedDefaults)
        self.receipts = CommandReceiptLedger(
            store: VehicleStateStore(defaults: scopedDefaults, database: .inMemory()), now: now)
        preferences.features = {
            var selection = FeatureSelection.default
            for feature in enabledFeatures { selection.set(feature, enabled: true) }
            return selection
        }()
        preferences.volvoRestrictedScopesEnabled = restrictedScopesEnabled
        vehicleState = VehicleState(
            batteryPercentage: 80, rangeKm: nil, chargingState: .idle,
            estimatedChargingTimeToFullMinutes: nil, chargeTargetPercentage: nil,
            chargingPowerWatts: nil, chargingCurrentAmps: nil, chargingVoltageVolts: nil,
            chargingType: .none, chargerConnection: .disconnected,
            availability: .available, modelName: "Polestar 2", modelYear: "2024",
            registrationNo: nil, vin: vin,
            ownerFirstName: nil, odometerKm: nil, imageData: nil,
            fetchedAt: Date(), vehicleReportedAt: Date(), dataWarnings: [])
    }

    deinit {
        scopedDefaults.removePersistentDomain(forName: scopedSuite)
    }

    func selectVehicle(vin: String) { selectedVINs.append(vin) }

    func perform(_ command: RemoteCommand, origin: RemoteCommandOrigin) async -> RemoteCommandDispatchOutcome {
        // Mirror the production shell: delegate straight into a real coordinator so the
        // gate, authorization, and audit path are exercised.
        let coordinator = CommandCoordinator(
            context: self, preferences: preferences, database: .inMemory(),
            authorizer: AlwaysAllowAuthorizer(), now: now)
        return await coordinator.perform(command, origin: origin)
    }

    func perform(
        _ command: RemoteCommand,
        targetVIN: String?,
        origin: RemoteCommandOrigin
    ) async -> RemoteCommandDispatchOutcome {
        if let targetVIN { selectVehicle(vin: targetVIN) }
        return await perform(command, origin: origin)
    }

    func currentCommandExecutor() -> any RemoteCommandExecuting { provider }
    func commandInProgressDidChange() {}
    func presentResult(
        title: String, message: String, success: Bool, target: RemoteCommandTarget?,
        command: RemoteCommand, remedy: RemoteCommandRemedy?, followUp: RemoteCommandFollowUp?
    ) {
        presentations.append((title, message, success, target, command, remedy))
    }
    func beginCommandConfirmation(
        _ receipt: CommandReceipt,
        optimisticState: VehicleState?
    ) {
        confirmationCount += 1
        // Mirror the production shell: let the ledger file the receipt against the visible VIN
        // instead of re-implementing the target comparison in the test.
        let filing = receipts.begin(receipt, selectedVIN: vehicleState?.identity.vin)
        guard filing.isForSelectedVehicle else { return }
        if let optimisticState { vehicleState = optimisticState }
        vehicleState?.commandState.receipt = receipt
    }
}

@MainActor
private final class AlwaysAllowAuthorizer: RemoteActionAuthorizing {
    func authorize(_ command: RemoteCommand, vehicle: String, origin: RemoteCommandOrigin) async -> Bool { true }
}
