import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SessionManagerTests {
    @Test
    func routineResumeRestoresTwiceWithoutReachingForThePassword() async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        let provider = SessionTestProvider(brand: .polestar)
        var passwordCleared = false
        let manager = SessionManager(readPassword: { Issue.record("A routine resume must not read the password"); return "password" },
                                     clearPassword: { passwordCleared = true })
        try await manager.restore(api: provider, preferences: preferences)
        try await manager.restore(api: provider, preferences: preferences)
        #expect(await provider.calls == ["restore", "restore"])
        #expect(!passwordCleared)
    }

    @Test
    func nonAuthenticationFailuresDoNotTriggerPasswordFallback() async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        let provider = SessionTestProvider(brand: .polestar)
        await provider.failRestore(with: KeychainError.status(-128))
        let manager = SessionManager(readPassword: { Issue.record("Denied keychain access must not trigger a password prompt"); return nil })
        do {
            try await manager.restore(api: provider, preferences: preferences)
            Issue.record("Expected keychain access failure")
        } catch {
            #expect(error is KeychainError)
        }
        #expect(await provider.calls == ["restore"])
    }

    @Test
    func changedCredentialsUsePasswordBeforeAStoredSession() async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.email = "new@example.invalid"
        let provider = SessionTestProvider(brand: .polestar)
        var cleared = false
        let manager = SessionManager(readPassword: { "new-password" },
                                     clearPassword: { cleared = true })
        try await manager.restore(api: provider, preferences: preferences, intent: .credentialsChanged)
        #expect(await provider.calls == ["authenticate:new@example.invalid:new-password"])
        #expect(cleared)
    }

    @Test(arguments: [true, false])
    func onlyAuthenticationFailuresAllowPasswordFallback(authenticationFailure: Bool) async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.email = "person@example.invalid"
        let provider = SessionTestProvider(brand: .polestar)
        await provider.failRestore(with: authenticationFailure
            ? VehicleServiceError.authenticationRequired(provider: .polestar, reason: .expiredSession)
            : VehicleServiceError.rateLimited(retryAfter: 30))
        var cleared = false
        let manager = SessionManager(readPassword: {
                                         #expect(authenticationFailure)
                                         return "password"
                                     },
                                     clearPassword: { cleared = true })
        do {
            try await manager.restore(api: provider, preferences: preferences)
            #expect(authenticationFailure)
        } catch {
            #expect(!authenticationFailure)
            guard case .rateLimited(let retryAfter) = error as? VehicleServiceError else {
                Issue.record("Expected the original rate-limit failure")
                return
            }
            #expect(retryAfter == 30)
        }
        #expect(await provider.calls.count == (authenticationFailure ? 2 : 1))
        #expect(cleared == authenticationFailure)
    }

    @Test
    func failedNewCredentialsAreRetainedAndDoNotFallBackToRestore() async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.email = "person@example.invalid"
        let provider = SessionTestProvider(brand: .polestar)
        await provider.failAuthentication()
        var cleared = false
        let manager = SessionManager(readPassword: { "wrong" },
                                     clearPassword: { cleared = true })
        do {
            try await manager.restore(api: provider, preferences: preferences, intent: .credentialsChanged)
            Issue.record("Invalid new credentials must fail")
        } catch {
            #expect(VehicleServiceError.map(error, provider: .polestar).requiresAuthentication)
        }
        #expect(await provider.calls == ["authenticate:person@example.invalid:wrong"])
        #expect(!cleared)
    }

    @Test
    func rejectedStoredPasswordIsClearedInsteadOfReplayedEveryLaunch() async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.email = "person@example.invalid"
        let provider = SessionTestProvider(brand: .polestar)
        await provider.failAuthentication(reason: .invalidCredentials)
        await provider.failRestore(with: VehicleServiceError.authenticationRequired(provider: .polestar, reason: .expiredSession))
        var cleared = false
        let manager = SessionManager(readPassword: { "wrong-password" },
                                     clearPassword: { cleared = true })
        do {
            try await manager.restore(api: provider, preferences: preferences)
            Issue.record("A rejected stored password must fail the restore")
        } catch {
            #expect(VehicleServiceError.map(error, provider: .polestar).isRejectedCredential)
        }
        // Without this the presence bit keeps reporting the account as resumable, so every
        // launch replays the same rejected login against the IdP's per-client attempt budget.
        #expect(cleared, "a credential the IdP rejected must not stay stored")
    }

    @Test
    func volvoRestoresItsOwnSessionWithoutReadingPolestarPassword() async throws {
        let suite = TestDefaults.suite("SessionManagerTests.\(UUID())")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.activeBrand = .polestar
        preferences.setVin("VOLVO", for: .volvo)
        let provider = SessionTestProvider(brand: .volvo)
        let manager = SessionManager(readPassword: { Issue.record("Volvo must not read a Polestar password"); return nil },
                                     clearPassword: { Issue.record("Volvo must not delete a Polestar password") },
                                     configure: { api, _ in
                                         #expect(api.brand == .volvo)
                                         await provider.recordConfiguration()
                                     })
        try await manager.restore(api: provider, preferences: preferences)
        #expect(await provider.calls == ["configure", "restore"])
        #expect(await provider.lastVIN == "VOLVO")
    }
}

actor SessionTestProvider: VehicleProviding {
    nonisolated let brand: VehicleBrand
    var cars: [CarSummary] { [CarSummary(vin: lastVIN ?? "P1", title: "Test vehicle")] }
    var hasWarmSession: Bool { true }
    /// Mirrors PolestarAPI in a consumer-API mode: the stored password is a valid fallback.
    var acceptsStoredPasswordSignIn: Bool { brand == .polestar }
    private(set) var calls: [String] = []
    private(set) var lastVIN: String?
    private var restoreError: (any Error)?
    private var authenticationFailureReason: AuthFailureReason?

    init(brand: VehicleBrand) { self.brand = brand }
    func recordConfiguration() { calls.append("configure") }
    func failRestore(with error: any Error) { restoreError = error }
    func failAuthentication(reason: AuthFailureReason = .expiredSession) {
        authenticationFailureReason = reason
    }
    func authenticate(email: String, password: String, preferredVIN: String?, features: FeatureSelection) async throws {
        calls.append("authenticate:\(email):\(password)")
        if let reason = authenticationFailureReason {
            throw VehicleServiceError.authenticationRequired(provider: brand, reason: reason)
        }
        lastVIN = preferredVIN
    }
    func restoreSession(preferredVIN: String?, features: FeatureSelection) async throws {
        calls.append("restore")
        if let restoreError { throw restoreError }
        lastVIN = preferredVIN
    }
    func resetSession() async { calls.append("reset") }
    func signOut() async throws {}
    func resolvedVIN(preferred: String?) async -> String? { preferred ?? lastVIN ?? "P1" }
    func reloadVehicleMetadata(vin: String, features: FeatureSelection) async throws {}
    func fetchVehicleState(vin: String, features: FeatureSelection) async throws -> VehicleState {
        vehicle(vin: vin, brand: brand)
    }
    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult {
        .init(outcome: .completed, message: nil)
    }
}
