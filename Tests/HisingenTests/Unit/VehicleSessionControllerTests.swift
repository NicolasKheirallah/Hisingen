import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.timeLimit(.minutes(1)))
@MainActor
struct VehicleSessionControllerTests {
    @Test(arguments: [VehicleBrand.polestar, .volvo])
    func aReturningAccountKeepsSignInHiddenWhileRestoring(brand: VehicleBrand) async throws {
        let scoped = ScopedPreferences(label: "returning-account")
        let preferences = scoped.store
        preferences.activeBrand = brand
        preferences.vin = "RETURNING"
        let store = VehicleStateStore(defaults: scoped.defaults, database: .inMemory(), preferences: preferences)
        let context = SessionTestContext()
        let configuring = TestEvent<Void>()
        let continueRestore = TestEvent<Void>()
        let manager = SessionManager(readPassword: { nil }, configure: { _, _ in
            configuring.yield(())
            try await continueRestore.next()
        })
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: manager,
            providers: ProviderRegistry(polestar: SessionTestProvider(brand: .polestar),
                                        volvo: SessionTestProvider(brand: .volvo)),
            fleetStore: FleetStore(stateStore: store, preferences: preferences), observesEnvironment: false)
        defer { controller.stop() }

        controller.primeDisplayState()
        #expect(!controller.signInRequired)
        controller.resume()

        _ = try await configuring.next()
        #expect(!controller.signInRequired)
        #expect(!controller.sessionValid)

        continueRestore.yield(())
        _ = try await context.states.next()
        #expect(!controller.signInRequired)
        #expect(controller.sessionValid)
        #expect(context.authenticationRequiredCount == 0)
    }

    @Test func demoModeServesAPopulatedVehicleWithoutStartingTheProvider() async throws {
        let scoped = ScopedPreferences(label: "demo-mode")
        let preferences = scoped.store
        preferences.isDemoMode = true
        let store = VehicleStateStore(defaults: scoped.defaults, database: .inMemory(), preferences: preferences)
        let context = SessionTestContext()
        let provider = SessionTestProvider(brand: .polestar)
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: SessionManager(readPassword: { nil }, clearPassword: {}),
            providers: ProviderRegistry(polestar: provider, volvo: SessionTestProvider(brand: .volvo)),
            fleetStore: FleetStore(stateStore: store, preferences: preferences), observesEnvironment: false)
        defer { controller.stop() }

        controller.primeDisplayState()
        controller.resume()

        #expect(controller.latest?.identity.vin == DemoMode.vin)
        #expect(controller.latest?.energy.batteryPercentage == 72)
        #expect(!controller.signInRequired)
        #expect(context.receivedStates > 0)
        let providerCalls = await provider.calls
        #expect(providerCalls.isEmpty)
    }

    @Test func aRefreshDoesNotDiscardAnUnconfirmedCommandReceipt() async throws {
        let suite = TestDefaults.suite("VehicleSessionControllerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults,
                                           keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.email = "test@example.invalid"
        preferences.vin = "P1"
        let store = VehicleStateStore(defaults: defaults, database: .inMemory(), preferences: preferences)
        let context = SessionTestContext()
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: SessionManager(readPassword: { "password" }, clearPassword: {}),
            providers: ProviderRegistry(polestar: SessionTestProvider(brand: .polestar),
                                        volvo: SessionTestProvider(brand: .volvo)),
            fleetStore: FleetStore(stateStore: store, preferences: preferences), observesEnvironment: false)
        defer { controller.stop() }
        controller.resume()
        _ = try await context.states.next()
        let current = try #require(controller.latest)
        let receipt = CommandReceipt(commandIdentifier: "honk-horn", issuedAt: Date(), command: .honkHorn)
        controller.beginCommandConfirmation(receipt, optimisticState: current)
        context.states.removePending()
        let previousCount = context.receivedStates
        controller.refreshNow()
        _ = try await context.states.next()
        #expect(context.receivedStates > previousCount)
        #expect(controller.latest?.commandState.receipt == receipt)
        #expect(store.database.snapshots.loadSnapshot(for: "P1")?.commandState.receipt == nil)
    }
    /// The other half of the reported silence: with notifications switched off, an expired
    /// session left the app looking signed in and never asked for a sign-in. A dead session is
    /// a state, not a notification preference.
    @Test
    func anExpiredSessionAsksForSignInEvenWithNotificationsOff() async throws {
        let suite = TestDefaults.suite("VehicleSessionControllerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults,
                                           keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        var features = FeatureSelection.default
        features.set(.notifications, enabled: false)
        preferences.features = features
        preferences.email = "test@example.invalid"
        preferences.vin = "P1"
        let store = VehicleStateStore(defaults: defaults, database: .inMemory(), preferences: preferences)
        let context = SessionTestContext()
        let provider = SessionTestProvider(brand: .polestar)
        let expired = VehicleServiceError.authenticationRequired(provider: .polestar, reason: .expiredSession)
        await provider.failRestore(with: expired)
        await provider.failAuthentication(reason: .expiredSession)
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: SessionManager(readPassword: { "password" }, clearPassword: {}),
            providers: ProviderRegistry(polestar: provider, volvo: SessionTestProvider(brand: .volvo)),
            fleetStore: FleetStore(stateStore: store, preferences: preferences), observesEnvironment: false)
        defer { controller.stop() }

        controller.resume()

        _ = try await context.authentication.next()
        #expect(context.authenticationRequiredCount == 1)
        #expect(!controller.sessionValid)
        #expect(controller.signInRequired)
    }

    @Test(arguments: [VehicleBrand.polestar, .volvo])
    func credentialChangeAdoptsPolestarAndReconcilesBeforeRestoring(from originalBrand: VehicleBrand) async throws {
        let suite = TestDefaults.suite("VehicleSessionControllerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)"))
        preferences.activeBrand = originalBrand
        preferences.email = "new@example.invalid"
        preferences.setVin("P1", for: .polestar)
        preferences.setVin("V1", for: .volvo)
        let store = VehicleStateStore(defaults: defaults, database: .inMemory(), preferences: preferences)
        let fleet = FleetStore(stateStore: store, preferences: preferences)
        let context = SessionTestContext()
        context.onCredentialsChanged = {
            #expect(preferences.activeBrand == .polestar)
        }
        let manager = SessionManager(readPassword: { "new-password" },
                                     clearPassword: {}, configure: { _, _ in
                                         #expect(context.reconciliations == 1)
                                     })
        let polestar = SessionTestProvider(brand: .polestar)
        let volvo = SessionTestProvider(brand: .volvo)
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: manager,
            providers: ProviderRegistry(polestar: polestar, volvo: volvo), fleetStore: fleet,
            observesEnvironment: false)
        defer { controller.stop() }
        controller.credentialsDidChange(for: .polestar)
        _ = try await context.states.next()
        #expect(controller.latest?.identity.vin == "P1")
        #expect(context.reconciliations == 1)
        #expect(await polestar.calls == ["reset", "authenticate:new@example.invalid:new-password"])
        #expect(await volvo.calls.isEmpty)
    }

    @Test
    func changingAccountsBeforeDiscoveryClearsThePreviouslyCachedVIN() throws {
        let scoped = ScopedPreferences(label: "session-rapid-account-switch")
        let preferences = scoped.store
        preferences.email = "old@example.invalid"
        preferences.vin = "P1"
        let database = VehicleDatabase.inMemory()
        let store = VehicleStateStore(defaults: scoped.defaults, database: database, preferences: preferences)
        let fleet = FleetStore(stateStore: store, preferences: preferences)
        store.save(vehicle(vin: "P1"))
        store.save(vehicle(vin: "V1", brand: .volvo))
        fleet.retain(vehicle(vin: "P1"))
        fleet.retain(vehicle(vin: "V1", brand: .volvo))
        let context = SessionTestContext()
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: SessionManager(readPassword: { "password" }, clearPassword: {}),
            providers: ProviderRegistry(polestar: SessionTestProvider(brand: .polestar),
                                        volvo: SessionTestProvider(brand: .volvo)),
            fleetStore: fleet, observesEnvironment: false)
        defer { controller.stop() }

        controller.resume()
        #expect(controller.latest?.identity.vin == "P1")
        preferences.email = "new@example.invalid"
        preferences.vin = "P2"
        controller.credentialsDidChange(for: .polestar)

        #expect(controller.latest == nil)
        #expect(store.snapshot(for: "P1") == nil)
        #expect(fleet.snapshot(for: "P1") == nil)
        #expect(store.snapshot(for: "V1") != nil)
    }

    @Test
    func changingAccountsClearsTheOldFleetBeforePublishingNewTelemetry() async throws {
        let suite = TestDefaults.suite("VehicleSessionControllerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)"))
        preferences.email = "old@example.invalid"
        preferences.vin = "P1"
        #expect(preferences.email == "old@example.invalid")
        let database = VehicleDatabase.inMemory()
        let store = VehicleStateStore(defaults: defaults, database: database, preferences: preferences)
        let fleet = FleetStore(stateStore: store, preferences: preferences)
        let context = SessionTestContext()
        let manager = SessionManager(readPassword: { "new-password" }, clearPassword: {})
        let controller = VehicleSessionController(
            context: context, preferences: preferences, stateStore: store, imageCache: CarImageCache(),
            sessionManager: manager,
            providers: ProviderRegistry(polestar: SessionTestProvider(brand: .polestar),
                                        volvo: SessionTestProvider(brand: .volvo)),
            fleetStore: fleet, observesEnvironment: false)
        defer { controller.stop() }
        controller.resume()
        _ = try await context.states.next()
        #expect(controller.latest?.identity.vin == "P1")
        fleet.retain(vehicle(vin: "P1"))
        fleet.retain(vehicle(vin: "V1", brand: .volvo))
        preferences.email = "new@example.invalid"
        preferences.vin = "P2"
        controller.credentialsDidChange(for: .polestar)
        #expect(controller.latest == nil)
        #expect(fleet.snapshot(for: "P1") == nil)
        #expect(database.snapshots.loadSnapshot(for: "P1") == nil)
        #expect(fleet.snapshot(for: "V1") != nil)
        _ = try await context.states.next()
        #expect(controller.latest?.identity.vin == "P2")
    }
}

@MainActor
private final class SessionTestContext: VehicleSessionControllerContext {
    let states = TestEvent<VehicleState>()
    let authentication = TestEvent<Void>()
    var receivedStates = 0
    var reconciliations = 0
    var authenticationRequiredCount = 0
    var onCredentialsChanged: (() -> Void)?
    func sessionStateDidChange() {}
    func showLoading() {}
    func setActiveVIN(_ vin: String?) {}
    func didReceiveVehicleState(_ state: VehicleState) {
        receivedStates += 1
        states.yield(state)
    }
    func authenticationRequired() {
        authenticationRequiredCount += 1
        authentication.yield(())
    }
    func authenticationSucceeded() {}
    func signOutRevocationFailed(brand: VehicleBrand) {}
    func vehicleSwitchDidPause() {}
    func sessionDidEstablish() {}
    func sessionCredentialsDidChange() {
        reconciliations += 1
        onCredentialsChanged?()
    }
}
