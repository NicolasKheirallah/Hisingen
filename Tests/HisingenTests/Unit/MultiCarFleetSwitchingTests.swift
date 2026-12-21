import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct MultiCarFleetSwitchingTests {
    private static let polestarVin1 = "YS2E1111111111111"
    private static let polestarVin2 = "YS2E2222222222222"
    private static let volvoVin1 = "YV1A1111111111111"
    private static let volvoVin2 = "YV1A2222222222222"

    private func makeDefaults() throws -> (UserDefaults, String) {
        let suiteName = TestDefaults.suite("HisingenFleetTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suiteName))
        return (defaults, suiteName)
    }

    @Test
    func refreshCoordinatorsConstructPerBrandAndStartIdle() async throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )

        let mockPolestarProvider = MockFleetProvider(brand: .polestar, vins: [Self.polestarVin1])
        let polestarCoordinator = RefreshCoordinator(
            api: mockPolestarProvider,
            stateStore: VehicleStateStore(defaults: defaults, database: .inMemory()),
            observesEnvironment: false,
            preferences: preferences
        )

        let mockVolvoProvider = MockFleetProvider(brand: .volvo, vins: [Self.volvoVin1])
        let volvoCoordinator = RefreshCoordinator(
            api: mockVolvoProvider,
            stateStore: VehicleStateStore(defaults: defaults, database: .inMemory()),
            observesEnvironment: false,
            preferences: preferences
        )

        // Verify coordinators instantiate with brand-appropriate defaults without crashing or crossing tokens.
        #expect(!(polestarCoordinator.isBusy))
        #expect(!(volvoCoordinator.isBusy))
        polestarCoordinator.stop()
        volvoCoordinator.stop()
    }

    @Test
    func volvoRestoreSessionDoesNotWipeKeychainOnAuthFailure() async throws {
        let keyService = "io.kheirallah.hisingen.tests.\(UUID().uuidString)"
        let keychain = KeychainStore(service: keyService)
        defer {
            try? keychain.deleteVolvoSessionToken()
            try? keychain.deleteVolvoClientSecret()
            try? keychain.deleteVolvoApiKey()
        }

        try keychain.saveVolvoSessionToken("valid-volvo-refresh-token")
        try keychain.saveVolvoClientSecret("test-secret")
        try keychain.saveVolvoApiKey("test-key")

        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: keychain)
        let volvoAPI = VolvoAPI(keychain: keychain, preferences: preferences)
        await volvoAPI.configure(clientID: "test-client", clientSecret: "test-secret", vccApiKey: "test-key")

        // restoreSession with an invalid token will fail at network level,
        // but must NOT delete the stored session token from Keychain.
        do {
            try await volvoAPI.restoreSession(preferredVIN: nil, features: .default)
        } catch {
            // Expected failure
        }

        let preservedToken = try keychain.readVolvoSessionToken()
        #expect(preservedToken == "valid-volvo-refresh-token", "Failed restoreSession must not delete stored Volvo token")
    }

    @Test
    func polestarRestoreSessionDeadGrantSurfacesNoStoredSessionAndClearsKeychain() async throws {
        let keyService = "io.kheirallah.hisingen.tests.\(UUID().uuidString)"
        let keychain = KeychainStore(service: keyService)
        defer {
            try? keychain.deleteSessionToken()
        }

        try keychain.saveSessionToken("dead-polestar-refresh-token")
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: keychain)
        let polestarAPI = PolestarAPI(keychain: keychain, preferences: preferences)

        // Stub the IdP: real discovery document, then a 400 invalid_grant for the token
        // exchange, so the dead-grant contract is exercised without the live network.
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [DeadGrantTransport.self]
        await polestarAPI.installRestoreTestSession(URLSession(configuration: configuration))

        do {
            try await polestarAPI.restoreSession(preferredVIN: nil, features: .default)
            Issue.record("A dead refresh grant must not restore a session")
        } catch PolestarError.authenticationRequired(.noStoredSession) {
            // expected: a dead grant surfaces as .noStoredSession (API-07)
        } catch {
            Issue.record("expected .noStoredSession for a dead grant, got \(error)")
        }

        // API-07: the rejected grant is dropped from memory AND storage so nothing can
        // keep replaying a rotated-out token against the IdP.
        #expect(try keychain.readSessionToken() == nil,
                "a dead refresh grant must clear the stored Polestar token")
    }

    @Test
    func transientTokenEndpointFailureKeepsTheStoredRefreshToken() async throws {
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        defer { try? keychain.deleteSessionToken() }
        try keychain.saveSessionToken("valid-polestar-refresh-token")

        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: keychain)
        let polestarAPI = PolestarAPI(keychain: keychain, preferences: preferences)

        // A 5xx is the IdP being unavailable, not the grant being dead. Discarding here would
        // trade a transient outage for a credential prompt the user cannot satisfy offline.
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [ServerErrorTransport.self]
        await polestarAPI.installRestoreTestSession(URLSession(configuration: configuration))

        do {
            try await polestarAPI.restoreSession(preferredVIN: nil, features: .default)
            Issue.record("a 5xx token exchange must not restore a session")
        } catch {
            // expected: the caller sees a transient failure
        }

        #expect(try keychain.readSessionToken() == "valid-polestar-refresh-token",
                "a 5xx token exchange must not discard a grant that may still be valid")
    }

    /// A restore that re-establishes a session this process already holds must reuse the live
    /// access token. Re-proving the grant on every retry rotated the refresh credential with each
    /// refresh cycle and spent a token the next cycle had to replace.
    @Test
    func repeatRestoreOfTheLiveGrantSpendsNoSecondGrant() async throws {
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        defer { try? keychain.deleteSessionToken() }
        try keychain.saveSessionToken("stored-refresh")

        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: keychain)
        let polestarAPI = PolestarAPI(keychain: keychain, preferences: preferences,
                                      diagnosticLog: APIDiagnosticLogStore())

        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [LiveGrantTransport.self]
        let transport = URLSession(configuration: configuration)
        defer { transport.invalidateAndCancel() }
        await polestarAPI.installRestoreTestSession(transport)
        LiveGrantTransport.grants.reset()

        let noFeatures = FeatureSelection(enabled: [])
        // Cold: the stored credential has to be proven before the session can be trusted.
        try await polestarAPI.restoreSession(token: "stored-refresh", preferredVIN: nil, features: noFeatures)
        #expect(LiveGrantTransport.grants.value == 1)

        // The retry path arrives here again, with the rotated credential the first grant just
        // persisted. Keeping the live access token is what makes this second pass free.
        let rotated = try #require(try keychain.readSessionToken())
        try await polestarAPI.restoreSession(token: rotated, preferredVIN: nil, features: noFeatures)
        #expect(LiveGrantTransport.grants.value == 1,
                "a repeat restore of the live grant must reuse the access token")
    }

    @Test
    func statusItemControllerAvailableVehiclesIncludesAllFleetVINs() {
        let cars = [
            CarSummary(vin: Self.polestarVin1, title: "Polestar 1"),
            CarSummary(vin: Self.polestarVin2, title: "Polestar 2")
        ]
        var cachedSnapshots: [String: VehicleState] = [:]
        cachedSnapshots[Self.volvoVin1] = vehicle(vin: Self.volvoVin1, brand: .volvo)
        cachedSnapshots[Self.volvoVin2] = vehicle(vin: Self.volvoVin2, brand: .volvo)

        let available = FleetSnapshot(cars: cars, snapshots: cachedSnapshots).vehicles
        #expect(available.count == 4)
        #expect(available.contains(Self.polestarVin1))
        #expect(available.contains(Self.polestarVin2))
        #expect(available.contains(Self.volvoVin1))
        #expect(available.contains(Self.volvoVin2))
    }

    @Test
    func testAutomationHandoffResolvesByNicknameOrVIN() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.setVin(Self.volvoVin1, for: .volvo)
        preferences.setVehicleNickname("My Swedish Wagon", for: Self.volvoVin1)
        // The whole test reads nicknames and model names through one store, so nothing here
        // touches the developer's real database behind `AutomationHandoff.sharedStateStore`.
        let stateStore = VehicleStateStore(database: .inMemory())

        let resolvedDirect = AutomationHandoff.resolveVIN(from: Self.volvoVin1, preferences: preferences,
                                                          stateStore: stateStore)
        #expect(resolvedDirect == Self.volvoVin1)

        let resolvedNickname = AutomationHandoff.resolveVIN(from: "Swedish Wagon", preferences: preferences,
                                                            stateStore: stateStore)
        #expect(resolvedNickname == Self.volvoVin1)

        preferences.rememberKnownVINs([Self.volvoVin1, Self.volvoVin2], for: .volvo)
        preferences.setVehicleNickname("My Swedish Saloon", for: Self.volvoVin2)
        #expect(AutomationHandoff.resolveVIN(from: Self.volvoVin2, preferences: preferences,
                                             stateStore: stateStore) == Self.volvoVin2)
        #expect(AutomationHandoff.resolveVIN(from: "Saloon", preferences: preferences,
                                             stateStore: stateStore) == Self.volvoVin2)
        #expect(AutomationHandoff.resolveVIN(from: "Swedish", preferences: preferences,
                                             stateStore: stateStore) == nil)
    }

    @Test
    func ambiguousVehicleNameIsRefusedAsAmbiguousNotUnknown() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.setVin(Self.volvoVin1, for: .volvo)
        preferences.rememberKnownVINs([Self.volvoVin1, Self.volvoVin2], for: .volvo)
        preferences.setVehicleNickname("Blue Volvo", for: Self.volvoVin1)
        preferences.setVehicleNickname("Red Volvo", for: Self.volvoVin2)
        let stateStore = VehicleStateStore(database: .inMemory())

        let sharedWord = AutomationHandoff.resolveVehicle(
            from: "Volvo", preferences: preferences, stateStore: stateStore)
        let unknown = AutomationHandoff.resolveVehicle(
            from: "Skoda", preferences: preferences, stateStore: stateStore)

        #expect(sharedWord == Result<String, VehicleLookupFailure>.failure(.ambiguous))
        #expect(unknown == Result<String, VehicleLookupFailure>.failure(.noMatch))
        #expect(VehicleLookupFailure.ambiguous.message != VehicleLookupFailure.noMatch.message)
    }

    @Test
    func detachedStoredVINIsNotTheDefaultVehicle() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        preferences.activeBrand = .volvo
        preferences.setVin(Self.volvoVin1, for: .volvo)
        let stateStore = VehicleStateStore(database: .inMemory())
        #expect(AutomationHandoff.resolveVehicle(from: nil, preferences: preferences,
                                                 stateStore: stateStore)
            == Result<String, VehicleLookupFailure>.success(Self.volvoVin1))

        preferences.detachVehicle(vin: Self.volvoVin1, brand: .volvo, title: "Sold")
        #expect(AutomationHandoff.resolveVehicle(from: nil, preferences: preferences,
                                                 stateStore: stateStore)
            == Result<String, VehicleLookupFailure>.failure(.noMatch))
    }

    @Test
    func testPerVehicleThemeAssignment() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )

        preferences.setTheme(.charcoalGold, for: Self.polestarVin1, brand: .polestar)
        preferences.setTheme(.volvo, for: Self.volvoVin1, brand: .volvo)

        #expect(preferences.theme(for: Self.polestarVin1) == .charcoalGold)
        #expect(preferences.theme(for: Self.volvoVin1) == .volvo)
    }
}

private actor MockFleetProvider: VehicleProviding {
    let brand: VehicleBrand
    let vins: [String]
    init(brand: VehicleBrand, vins: [String]) {
        self.brand = brand
        self.vins = vins
    }

    var cars: [CarSummary] { vins.map { CarSummary(vin: $0, title: $0) } }
    var hasWarmSession: Bool { !vins.isEmpty }
    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws {}
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws {}
    func resetSession() async {}
    func signOut() async throws {}
    func resolvedVIN(preferred: String?) -> String? { vins.first }
    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws {}
    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState { vehicle(vin: vin, brand: brand) }
    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        RemoteCommandResult(outcome: .completed, message: nil)
    }
}

/// Serves a valid Polestar discovery document and answers the token exchange with a response
/// supplied by the subclass. Separate subclasses rather than one configurable static: test
/// suites run in parallel and a mutable static would race.
private class TokenEndpointTransport: URLProtocol {
    class var tokenStatus: Int { 400 }
    class var tokenBody: Data { Data(#"{"error":"invalid_grant"}"#.utf8) }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}

    override func startLoading() {
        let url = request.url ?? URL(string: "https://polestarid.eu.polestar.com")!
        let body: Data
        let status: Int
        if url.path.hasSuffix(".well-known/openid-configuration") {
            status = 200
            body = Data(#"""
            {"issuer":"https://polestarid.eu.polestar.com",
             "token_endpoint":"https://polestarid.eu.polestar.com/token",
             "authorization_endpoint":"https://polestarid.eu.polestar.com/authorize",
             "userinfo_endpoint":"https://polestarid.eu.polestar.com/userinfo"}
            """#.utf8)
        } else {
            status = Self.tokenStatus
            body = Self.tokenBody
        }
        let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: body)
        client?.urlProtocolDidFinishLoading(self)
    }
}

/// The OAuth marker of a permanently dead grant (invalid_grant), deterministically.
private final class DeadGrantTransport: TokenEndpointTransport {
    override class var tokenStatus: Int { 400 }
    override class var tokenBody: Data {
        Data(#"{"error":"invalid_grant","error_description":"Token has been revoked"}"#.utf8)
    }
}

/// The IdP answering 5xx, which says nothing about whether the grant is still valid.
private final class ServerErrorTransport: TokenEndpointTransport {
    override class var tokenStatus: Int { 500 }
    override class var tokenBody: Data { Data(#"{"error":"server_error"}"#.utf8) }
}

private final class GrantCounter: @unchecked Sendable {
    private let lock = NSLock()
    private var count = 0
    var value: Int { lock.lock(); defer { lock.unlock() }; return count }
    func reset() { lock.lock(); defer { lock.unlock() }; count = 0 }
    func increment() { lock.lock(); defer { lock.unlock() }; count += 1 }
}

/// Serves the IdP discovery document, counts token grants, and answers vehicle discovery, so a
/// restore can run to completion without the live network.
private final class LiveGrantTransport: URLProtocol {
    static let grants = GrantCounter()

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}

    override func startLoading() {
        let url = request.url ?? URL(string: "https://polestarid.eu.polestar.com")!
        let body: Data
        if url.path.hasSuffix(".well-known/openid-configuration") {
            body = Data(#"""
            {"issuer":"https://polestarid.eu.polestar.com",
             "token_endpoint":"https://polestarid.eu.polestar.com/token",
             "authorization_endpoint":"https://polestarid.eu.polestar.com/authorize",
             "userinfo_endpoint":"https://polestarid.eu.polestar.com/userinfo"}
            """#.utf8)
        } else if url.path == "/token" {
            Self.grants.increment()
            body = Data(#"{"access_token":"granted-access","refresh_token":"rotated-refresh","expires_in":3600}"#.utf8)
        } else {
            body = Data(#"{"data":{"getConsumerCarsV2":[{"vin":"YS2E1111111111111","modelName":"Polestar 2"}]}}"#.utf8)
        }
        let response = HTTPURLResponse(url: url, statusCode: 200, httpVersion: nil, headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: body)
        client?.urlProtocolDidFinishLoading(self)
    }
}

private extension PolestarAPI {
    func installRestoreTestSession(_ transport: URLSession) {
        session.invalidateAndCancel()
        session = transport
    }
}
