import Foundation
import LocalAuthentication
import Security
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private final class ManualClock: @unchecked Sendable {
    private let lock = NSLock()
    private var instant = ContinuousClock.now
    var now: ContinuousClock.Instant { lock.withLock { instant } }
    func advance(by duration: Duration) { lock.withLock { instant = instant.advanced(by: duration) } }
}

@Suite("Keychain store hardening")
struct KeychainStoreHardeningTests {
    private func store(_ security: TwoKeychainSecurity,
                       now: @escaping @Sendable () -> ContinuousClock.Instant = { .now }) -> KeychainStore {
        KeychainStore(service: "keychain-hardening.\(UUID())", security: security, now: now)
    }

    @Test func aSaveBeforeAnyReadLeavesNoOldCopyInTheLoginKeychain() throws {
        let security = TwoKeychainSecurity()
        security.seedLogin("old", account: "polestar-password")
        try store(security).savePassword("new")
        #expect(security.dataProtectionValue("polestar-password") == "new")
        #expect(security.loginValue("polestar-password") == nil)
    }

    @Test func aSaveWithoutTheEntitlementUsesTheLoginKeychainAndIsReported() throws {
        let security = TwoKeychainSecurity(hasDataProtection: false)
        try store(security).savePassword("secret")
        #expect(security.loginValue("polestar-password") == "secret")
        #expect(KeychainStore.usedLoginKeychainFallback)
    }

    @Test func aSaveMatchingAStaleCacheIsStillWritten() throws {
        let security = TwoKeychainSecurity()
        let service = "keychain-hardening.\(UUID())"
        let app = KeychainStore(service: service, security: security)
        let cli = KeychainStore(service: service, security: security)
        try app.savePassword("first")
        try cli.savePassword("second")
        try app.savePassword("first")
        #expect(security.dataProtectionValue("polestar-password") == "first")
    }

    @Test func aCachedSecretExpires() throws {
        let security = TwoKeychainSecurity()
        let clock = ManualClock()
        let service = "keychain-hardening.\(UUID())"
        let app = KeychainStore(service: service, security: security, now: { clock.now })
        try app.savePassword("first")
        try KeychainStore(service: service, security: security).savePassword("second")
        #expect(try app.readPassword() == "first")
        clock.advance(by: KeychainStore.cacheLifetime + .seconds(1))
        #expect(try app.readPassword() == "second")
    }

    @Test func aCorruptPortalItemCanBeReplacedAndCleared() throws {
        let security = TwoKeychainSecurity()
        let keychain = store(security)
        try keychain.savePolestarDataPortalCredentials(accountID: "a", clientID: "c", clientSecret: "s")
        let account = try #require(security.portalAccount)
        security.seedDataProtection("not json", account: account)
        keychain.invalidateMemoryCache()
        #expect(throws: (any Error).self) { try keychain.readPolestarDataPortalClientID() }

        try keychain.savePolestarDataPortalCredentials(accountID: "a", clientID: "c2", clientSecret: "s2")
        #expect(try keychain.readPolestarDataPortalClientID() == "c2")

        security.seedDataProtection("not json", account: account)
        keychain.invalidateMemoryCache()
        try keychain.deletePolestarDataPortalCredentials()
        #expect(try keychain.readPolestarDataPortalClientID() == nil)
    }

    @Test func aLockHeldElsewhereTimesOutAndIsFreeAfterRelease() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID()).lock")
        defer { try? FileManager.default.removeItem(at: url) }
        let held = try CredentialFileLock(url: url, timeout: 0.1)
        #expect(throws: POSIXError.self) { _ = try CredentialFileLock(url: url, timeout: 0.05) }
        held.release()
        let next = try CredentialFileLock(url: url, timeout: 0.1)
        next.release()
    }
}

@Suite("Account changes", .serialized)
@MainActor
struct AccountChangeTests {
    private func twoAccounts(_ label: String, security: TwoKeychainSecurity? = nil) throws
    -> (scoped: ScopedPreferences, preferences: PreferencesStore, keychain: KeychainStore, first: StoredAccount, second: StoredAccount) {
        let scoped = ScopedPreferences(label: label)
        let keychain = security.map { KeychainStore(service: "account-changes.\(UUID())", security: $0) } ?? scoped.keychain
        let preferences = PreferencesStore(defaults: scoped.defaults, keychain: keychain)
        preferences.email = "first@example.invalid"
        try keychain.saveSessionToken("token-first")
        let store = preferences.accountStore
        let first = try #require(store.activeAccount(for: .polestar))
        let second = try store.addAccount(brand: .polestar, label: "Second")
        preferences.email = "second@example.invalid"
        try keychain.saveSessionToken("token-second")
        store.commitActiveAccount(for: .polestar)
        return (scoped, preferences, keychain, first, second)
    }

    @Test func removingAnInactiveAccountLeavesTheActiveOneAlone() throws {
        let all = try twoAccounts("remove-inactive")
        let store = all.preferences.accountStore
        #expect(store.exportedGrants(of: all.first.id).map(\.token) == ["token-first"])
        try store.removeAccount(id: all.first.id)
        #expect(store.accounts.map(\.id) == [all.second.id])
        #expect(store.exportedGrants(of: all.first.id).isEmpty)
        #expect(store.activeAccountID(for: .polestar) == all.second.id)
        #expect(all.preferences.email == "second@example.invalid")
        #expect(try all.keychain.readSessionToken() == "token-second")
        #expect(try all.keychain.readAccountCredentialBundle(accountID: all.first.id) == nil)
    }

    @Test func aBundleThatCannotBeDeletedIsRemovedAtTheNextLaunch() throws {
        let security = TwoKeychainSecurity()
        let all = try twoAccounts("remove-denied", security: security)
        let bundle = "account-credentials-\(all.first.id)"
        security.denyDeletion(of: [bundle])
        try all.preferences.accountStore.removeAccount(id: all.first.id)
        #expect(security.dataProtectionValue(bundle) != nil)

        security.denyDeletion(of: [])
        _ = PreferencesStore(defaults: all.scoped.defaults, keychain: all.keychain).accountStore
        #expect(security.dataProtectionValue(bundle) == nil)
    }

    @Test func removingTheOnlyAccountClearsItsSlots() throws {
        let scoped = ScopedPreferences(label: "remove-only")
        scoped.store.email = "only@example.invalid"
        try scoped.keychain.saveSessionToken("token-only")
        let store = scoped.store.accountStore
        let only = try #require(store.activeAccount(for: .polestar))
        try store.removeAccount(id: only.id)
        #expect(store.accounts.isEmpty)
        #expect(scoped.store.email.isEmpty)
        #expect(try scoped.keychain.readSessionToken() == nil)
    }

    @Test func signOutHandsTheSlotsToTheOtherAccountOnlyAfterTheDeletion() throws {
        let all = try twoAccounts("sign-out-order")
        let store = all.preferences.accountStore
        store.beginSignOut()
        #expect(throws: AccountStoreError.signOutInProgress) { try store.switchTo(accountID: all.first.id) }
        #expect(throws: AccountStoreError.signOutInProgress) { try store.addAccount(brand: .polestar, label: "Third") }

        // What the provider does while the store waits.
        all.preferences.setExplicitSignOut(for: .polestar)
        try all.keychain.deleteSessionToken()

        #expect(try store.completeSignOut(removing: all.second.id))
        #expect(try all.keychain.readSessionToken() == "token-first")
        #expect(all.preferences.email == "first@example.invalid")
        #expect(!all.preferences.hasExplicitSignOut(for: .polestar))
        #expect(store.accounts.map(\.id) == [all.first.id])
    }

    @Test func aSwitchThatCannotClearTheSlotsKeepsThePreviousAccount() throws {
        let security = TwoKeychainSecurity()
        let all = try twoAccounts("switch-denied", security: security)
        let store = all.preferences.accountStore
        security.denyDeletion(of: ["polestar-password"])
        try all.keychain.savePassword("second-password")
        #expect(throws: (any Error).self) { try store.switchTo(accountID: all.first.id) }
        #expect(store.activeAccountID(for: .polestar) == all.second.id)
        #expect(all.preferences.email == "second@example.invalid")
        #expect(try all.keychain.readSessionToken() == "token-second")
        #expect(try all.keychain.readPassword() == "second-password")
        #expect(all.scoped.defaults.string(forKey: AccountStore.switchMarkerKey) == nil)

        security.denyDeletion(of: [])
        try store.switchTo(accountID: all.first.id)
        #expect(try all.keychain.readSessionToken() == "token-first")
        #expect(try all.keychain.readPassword() == nil)
    }

    @Test func aSecondBrandCommitsItsOwnAccount() throws {
        let scoped = ScopedPreferences(label: "second-brand")
        let preferences = scoped.store
        preferences.email = "driver@example.invalid"
        try scoped.keychain.saveSessionToken("polestar-token")
        let store = preferences.accountStore
        let polestar = try #require(store.activeAccount(for: .polestar))
        #expect(preferences.activeBrand == .polestar)

        preferences.volvoClientID = "volvo-client"
        try scoped.keychain.saveVolvoSessionToken("volvo-token")
        store.commitActiveAccount(for: .volvo)

        #expect(store.activeAccount(for: .volvo)?.volvoClientID == "volvo-client")
        #expect(store.activeAccount(for: .polestar) == polestar)
    }

    @Test func volvoAccountsSwitchWithTheirOwnSecrets() throws {
        let scoped = ScopedPreferences(label: "volvo-switch")
        let preferences = scoped.store
        preferences.activeBrand = .volvo
        preferences.volvoClientID = "client-1"
        try scoped.keychain.saveVolvoClientSecret("secret-1")
        try scoped.keychain.saveVolvoSessionToken("token-1")
        let store = preferences.accountStore
        let first = try #require(store.activeAccount(for: .volvo))
        _ = try store.addAccount(brand: .volvo, label: "Second")
        preferences.volvoClientID = "client-2"
        try scoped.keychain.saveVolvoClientSecret("secret-2")
        try scoped.keychain.saveVolvoSessionToken("token-2")
        store.commitActiveAccount(for: .volvo)

        try store.switchTo(accountID: first.id)
        #expect(preferences.volvoClientID == "client-1")
        #expect(try scoped.keychain.readVolvoClientSecret() == "secret-1")
        #expect(try scoped.keychain.readVolvoSessionToken() == "token-1")
    }

    @Test func erasingEverythingHandsOverEveryStoredGrantOnce() throws {
        let all = try twoAccounts("stored-grants")
        try all.keychain.saveCommandSessionToken("command-second")
        var revoked: [StoredGrant] = []
        let eraser = LocalDataEraser(database: .inMemory(), preferences: all.preferences, imageCache: CarImageCache(),
                                    clearWidgetSnapshot: {}, revokeGrants: { revoked = $0 })
        try eraser.perform(.everything(.all))
        #expect(Set(revoked.map(\.token)) == ["token-first", "token-second", "command-second"])
        #expect(revoked.count == 3)
        #expect(try all.keychain.readSessionToken() == nil)
    }

    @Test func aHomeChargingSecretThatCannotBeDeletedKeepsTheConnection() throws {
        let security = TwoKeychainSecurity()
        let scoped = ScopedPreferences(label: "home-charging-denied")
        let keychain = KeychainStore(service: "home-charging.\(UUID())", security: security)
        let store = HomeChargingStore(defaults: scoped.defaults, keychain: keychain)
        try store.saveToken("ha-token")
        try store.saveTibberToken("tibber-token")
        security.denyDeletion(of: ["home-assistant-long-lived-token"])
        #expect(!store.deleteAllCredentials())
        #expect(try store.token() == "ha-token")
        #expect(try store.tibberToken() == nil)
    }
}

@Suite("Refused token saves")
struct TokenPersistenceRetryTests {
    private let now = Date(timeIntervalSince1970: 1_780_000_000)

    private func lifecycle(_ keychain: KeychainStore) -> TokenLifecycle {
        TokenLifecycle(policy: .init(renewalMargin: { _ in 60 }), providerName: "retry",
                       persist: { try keychain.saveSessionToken($0) },
                       sharedStore: keychain.sharedOAuthSessionStore(for: .polestarSession),
                       isDeadGrant: { _ in false })
    }

    private func rotateWhileRefusing(_ security: TwoKeychainSecurity) async throws -> (KeychainStore, TokenLifecycle) {
        let keychain = KeychainStore(service: "token-retry.\(UUID())", security: security)
        try keychain.saveSessionToken("r1")
        let lifecycle = lifecycle(keychain)
        lifecycle.refreshToken = "r1"
        security.setRefusesWrites(true)
        _ = try await lifecycle.refresh(.renewalWindow, now: now, epochIsCurrent: { true },
                                        grant: { .init(accessToken: "a2", refreshToken: "r2", expiresIn: 3_600) })
        #expect(lifecycle.refreshToken == "r2")
        security.setRefusesWrites(false)
        #expect(try keychain.readFreshSessionToken() == "r1")
        return (keychain, lifecycle)
    }

    @Test func aRefusedSaveIsRetriedWithoutAnotherGrant() async throws {
        let (keychain, lifecycle) = try await rotateWhileRefusing(TwoKeychainSecurity())
        let later = now.addingTimeInterval(TokenLifecycle.persistenceRetryInterval)
        let outcome = try await lifecycle.refresh(.renewalWindow, now: later, epochIsCurrent: { true }, grant: {
            Issue.record("The access token is still good")
            return .init(accessToken: "a3", refreshToken: "r3", expiresIn: 3_600)
        })
        #expect(outcome == .notNeeded)
        #expect(try keychain.readFreshSessionToken() == "r2")
    }

    @Test func aNewerSignInIsNotOverwrittenByTheRetry() async throws {
        let (keychain, lifecycle) = try await rotateWhileRefusing(TwoKeychainSecurity())
        try keychain.saveSessionToken("another-account")
        _ = try? await lifecycle.refresh(.renewalWindow, now: now.addingTimeInterval(60), epochIsCurrent: { true },
                                         grant: { .init(accessToken: "a3", refreshToken: "r3", expiresIn: 3_600) })
        #expect(try keychain.readFreshSessionToken() == "another-account")
    }

    @Test func aSignOutIsNotUndoneByTheRetry() async throws {
        let (keychain, lifecycle) = try await rotateWhileRefusing(TwoKeychainSecurity())
        lifecycle.reset()
        try keychain.deleteSessionToken()
        _ = try? await lifecycle.refresh(.renewalWindow, now: now.addingTimeInterval(60), epochIsCurrent: { true },
                                         grant: { throw URLError(.notConnectedToInternet) })
        #expect(try keychain.readFreshSessionToken() == nil)
    }
}

@Suite("Credential redirects")
struct CredentialRedirectGuardTests {
    private func request(_ url: String, method: String = "GET", header: String? = nil) -> URLRequest {
        var request = URLRequest(url: URL(string: url)!)
        request.httpMethod = method
        if let header { request.setValue("secret", forHTTPHeaderField: header) }
        return request
    }

    @Test(arguments: CredentialRedirectGuard.credentialHeaders)
    func anotherHostNeverReceivesACredential(header: String) {
        let original = request("https://api.example.com/a", header: header)
        #expect(!CredentialRedirectGuard.allows(request("https://evil.example.net/a", header: header), redirectedFrom: original))
        // Foundation may drop the header from the new request; the original still decides.
        #expect(!CredentialRedirectGuard.allows(request("https://evil.example.net/a"), redirectedFrom: original))
        #expect(CredentialRedirectGuard.allows(request("https://api.example.com/b", header: header), redirectedFrom: original))
    }

    @Test func tlsIsNeverDropped() {
        let original = request("https://ha.example.com/api", header: "Authorization")
        #expect(!CredentialRedirectGuard.allows(request("http://ha.example.com/api"), redirectedFrom: original))
        let plain = request("http://ha.example.com:8123/api", header: "Authorization")
        #expect(CredentialRedirectGuard.allows(request("https://ha.example.com/api"), redirectedFrom: plain))
    }

    @Test func aBodyIsNotRepeatedToAnotherHost() {
        let original = request("https://api.example.com/token", method: "POST")
        #expect(!CredentialRedirectGuard.allows(request("https://other.example.com/token", method: "POST"), redirectedFrom: original))
        #expect(CredentialRedirectGuard.allows(request("https://other.example.com/page"), redirectedFrom: original))
        #expect(!CredentialRedirectGuard.allows(request("https://other.example.com/page"), redirectedFrom: original,
                                               refusesEveryHostChange: true))
    }
}

@Suite("Credential handling")
@MainActor
struct CredentialHandlingTests {
    @Test func aBareJWTIsRedacted() {
        // Assembled so that no token-shaped literal sits in the repository.
        let token = ["eyJhbGciOiJub25lIn0", "eyJzdWIiOiJ0ZXN0In0", "c2lnbmF0dXJl"].joined(separator: ".")
        let redacted = DiagnosticRedaction.redact("server said \(token) is stale")
        #expect(redacted == "server said <redacted> is stale")
        #expect(DiagnosticRedaction.redact("batteryPercentage.value.ok") == "batteryPercentage.value.ok")
    }

    @Test func turningOffTheOwnerRequirementNeedsTheOwner() async {
        #expect(await RemoteActionAuthorizer.authorizeRemovingRequirement { _ in .succeeded })
        #expect(await !RemoteActionAuthorizer.authorizeRemovingRequirement { _ in .failed })
        #expect(await !RemoteActionAuthorizer.authorizeRemovingRequirement { _ in .unavailable(nil) })
        let noPassword = NSError(domain: LAError.errorDomain, code: LAError.passcodeNotSet.rawValue)
        #expect(await RemoteActionAuthorizer.authorizeRemovingRequirement { _ in .unavailable(noPassword) })
    }

    @Test func revocationGoesOnlyWhereTheProviderDocumentsIt() throws {
        let volvo = StoredGrant(client: .volvo(clientID: "vid-test", clientSecret: "s"), token: "t")
        let request = try #require(StoredGrantRevoker.request(for: volvo, polestarEndpoint: nil))
        #expect(request.url == VolvoIdentityProvider.volvoID.revocationURL)
        #expect(request.value(forHTTPHeaderField: "Authorization")?.hasPrefix("Basic ") == true)
        let legacy = StoredGrant(client: .volvo(clientID: "dc-test", clientSecret: "s"), token: "t")
        #expect(StoredGrantRevoker.request(for: legacy, polestarEndpoint: nil) == nil)
        let polestar = StoredGrant(client: .polestar(clientID: "c"), token: "t")
        #expect(StoredGrantRevoker.request(for: polestar, polestarEndpoint: nil) == nil)
        #expect("\(polestar)" == "StoredGrant(redacted)")
    }

    @Test func theUnusedPortalTokenIsRemovedOnce() async {
        let scoped = ScopedPreferences(label: "portal-token-cleanup")
        await scoped.store.removeUnusedPortalToken()?.value
        #expect(scoped.store.removeUnusedPortalToken() == nil)
    }
}
