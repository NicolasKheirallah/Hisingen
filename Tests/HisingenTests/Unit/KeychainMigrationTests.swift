import Foundation
import Security
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private final class RecordingKeychainSecurity: KeychainSecurity, @unchecked Sendable {
    var dpReadStatus: OSStatus = errSecItemNotFound
    var legacyReadStatus: OSStatus = errSecSuccess
    var dpWriteStatus: OSStatus = errSecMissingEntitlement
    var legacyValue: Data? = Data("saved-token".utf8)
    var reads = 0
    var legacyReads = 0
    var legacyDeletes = 0
    var writes = 0
    var deniedDeletion: String?
    var deletionAttempts: Set<String> = []

    func copy(_ query: [String: Any]) -> (OSStatus, Data?) {
        reads += 1
        if query[kSecUseDataProtectionKeychain as String] as? Bool == true {
            return (dpReadStatus, dpReadStatus == errSecSuccess ? legacyValue : nil)
        }
        legacyReads += 1
        return (legacyReadStatus, legacyValue)
    }
    func update(_ query: [String: Any], attributes: [String: Any]) -> OSStatus {
        writes += 1
        return query[kSecUseDataProtectionKeychain as String] as? Bool == true
            ? dpWriteStatus : errSecSuccess
    }
    func add(_ attributes: [String: Any]) -> OSStatus { errSecSuccess }
    func delete(_ query: [String: Any]) -> OSStatus {
        if let account = query[kSecAttrAccount as String] as? String {
            deletionAttempts.insert(account)
            if account == deniedDeletion { return errSecInteractionRequired }
        }
        if query[kSecUseDataProtectionKeychain as String] as? Bool != true {
            legacyDeletes += 1
            legacyValue = nil
        }
        return errSecSuccess
    }
}

struct KeychainMigrationTests {
    private func store(_ security: RecordingKeychainSecurity) -> KeychainStore {
        // This service deliberately exercises the injected Security boundary.
        KeychainStore(service: "migration-regression.\(UUID())", security: security)
    }

    @MainActor
    @Test(arguments: ["bundle", "polestar-password", "volvo-refresh-token",
                      "polestar-oauth-session", "home-assistant-long-lived-token"])
    func failedFleetEraseCanRetryAfterRelaunch(denied: String) async throws {
        let scoped = ScopedPreferences(label: "erase-retry")
        let security = RecordingKeychainSecurity()
        let keychain = store(security)
        let preferences = PreferencesStore(defaults: scoped.defaults, keychain: keychain)
        preferences.vin = "YSMERASE00000001"
        scoped.defaults.set("legacy", forKey: "polestar_password")
        let account = try #require(preferences.accountStore.activeAccount(for: .polestar))
        let bundle = "account-credentials-\(account.id)"
        let item = denied == "bundle" ? bundle : denied
        security.deniedDeletion = item
        let database = VehicleDatabase.inMemory()
        let eraser = LocalDataEraser(database: database, preferences: preferences,
                                    imageCache: CarImageCache(), clearWidgetSnapshot: {})
        do {
            try await eraser.performInBackground(.everything(.all))
            Issue.record("A denied credential deletion must fail the erase")
        } catch is CredentialEraseError {}
        #expect(security.deletionAttempts.contains(item))
        #expect(security.deletionAttempts.contains("entsoe-transparency-token"))
        #expect(preferences.accountStore.accounts.isEmpty)
        #expect(scoped.defaults.string(forKey: "polestar_password") == nil)

        security.deniedDeletion = nil
        security.deletionAttempts.removeAll()
        let reopened = PreferencesStore(defaults: scoped.defaults, keychain: keychain)
        let retry = LocalDataEraser(database: database, preferences: reopened,
                                  imageCache: CarImageCache(), clearWidgetSnapshot: {})
        try retry.perform(.everything(.all))
        #expect(security.deletionAttempts.contains(item))
        security.deletionAttempts.removeAll()
        try retry.perform(.everything(.all))
        #expect(!security.deletionAttempts.contains(bundle))
    }

    @Test func unavailableDestinationPreservesLegacyCredential() throws {
        let security = RecordingKeychainSecurity()
        let keychain = store(security)
        #expect(try keychain.readSessionToken() == "saved-token")
        #expect(security.legacyDeletes == 0)
        #expect(security.legacyValue != nil)
        #expect(try keychain.readSessionToken() == "saved-token")
        #expect(security.legacyReads == 1)
    }

    @Test func successfulMigrationDeletesLegacyOnlyAfterDestinationWrite() throws {
        let security = RecordingKeychainSecurity()
        security.dpWriteStatus = errSecSuccess
        #expect(try store(security).readSessionToken() == "saved-token")
        #expect(security.writes == 1)
        #expect(security.legacyDeletes == 1)
    }

    @Test func deniedReadDoesNotTryAnotherKeychain() {
        let security = RecordingKeychainSecurity()
        security.dpReadStatus = errSecUserCanceled
        #expect(throws: (any Error).self) { try store(security).readSessionToken() }
        #expect(security.legacyReads == 0)
        #expect(security.writes == 0)
    }

    @Test func deniedLegacyBundleDoesNotReadOrOverwriteIndividualCredentials() {
        let security = RecordingKeychainSecurity()
        security.legacyReadStatus = errSecAuthFailed
        #expect(throws: (any Error).self) { try store(security).saveVolvoApiKey("replacement") }
        #expect(security.legacyReads == 1)
        #expect(security.writes == 0)
    }

    @Test func missingCredentialIsCachedUntilSaved() throws {
        let security = RecordingKeychainSecurity()
        security.legacyReadStatus = errSecItemNotFound
        let keychain = store(security)
        #expect(try keychain.readSessionToken() == nil)
        #expect(try keychain.readSessionToken() == nil)
        #expect(security.reads == 2)
        try keychain.saveSessionToken("replacement")
        #expect(try keychain.readSessionToken() == "replacement")
    }

    @Test func deniedWriteDoesNotFallBackToLegacy() {
        let security = RecordingKeychainSecurity()
        security.dpWriteStatus = errSecAuthFailed
        #expect(throws: (any Error).self) { try store(security).saveSessionToken("replacement") }
        #expect(security.writes == 1)
    }

    // MARK: - Keychain consent (errSecInteractionRequired)

    @Test func consentPendingReadThrowsInteractionRequiredWithoutLegacyFallback() throws {
        let security = RecordingKeychainSecurity()
        security.dpReadStatus = errSecInteractionRequired
        do {
            _ = try store(security).readSessionToken()
            Issue.record("A pending consent must throw, not return a value")
        } catch let error as KeychainError {
            #expect(error.isInteractionRequired)
        }
        #expect(security.legacyReads == 0)
        #expect(security.writes == 0)
    }

    @Test func consentPendingWriteThrowsInteractionRequiredWithoutLegacyFallback() {
        let security = RecordingKeychainSecurity()
        security.dpWriteStatus = errSecInteractionRequired
        let result = Result { try store(security).saveSessionToken("replacement") }
        guard case .failure(let error) = result else {
            Issue.record("expected the pending-consent write to fail")
            return
        }
        #expect(KeychainError.isInteractionRequired(error))
        #expect(security.writes == 1)
    }

    @Test func consentRequiredMapsToItsOwnParkedServiceError() {
        let mapped = VehicleServiceError.map(KeychainError.interactionRequired, provider: .volvo)
        guard case .keychainConsentRequired = mapped else {
            Issue.record("Expected .keychainConsentRequired, got \(mapped)")
            return
        }
        #expect(!mapped.allowsAutomaticRetry)
        #expect(!mapped.requiresAuthentication)
        if case .secureStorage = VehicleServiceError.map(KeychainError.status(errSecAuthFailed),
                                                         provider: .volvo) {} else {
            Issue.record("A plain KeychainError must keep mapping to .secureStorage")
        }
    }

    @Test func savingAnUnchangedSecretDoesNotRewriteTheItem() throws {
        let security = TwoKeychainSecurity()
        let keychain = KeychainStore(service: "migration-regression.\(UUID())", security: security)
        try keychain.saveSessionToken("token-a")
        try keychain.saveSessionToken("token-a")
        #expect(security.writes == 1)
        try keychain.saveSessionToken("token-b")
        #expect(security.writes == 2)
    }

    @MainActor
    @Test func legacyPasswordMigratesIntoTheInjectedKeychain() throws {
        let scoped = ScopedPreferences(label: "legacy-password")
        scoped.defaults.set("legacy-secret", forKey: "polestar_password")

        scoped.store.migrateLegacyPassword()

        // The migration must land in the store this PreferencesStore was built with, never the
        // static app store: under test the static store is the real login Keychain seam.
        #expect(try scoped.keychain.readPassword() == "legacy-secret")
        #expect(scoped.defaults.string(forKey: "polestar_password") == nil)
    }

    @MainActor
    @Test func legacyPasswordMigrationKeepsAnExistingPassword() throws {
        let scoped = ScopedPreferences(label: "legacy-password-existing")
        try scoped.keychain.savePassword("existing-secret")
        scoped.defaults.set("legacy-secret", forKey: "polestar_password")

        scoped.store.migrateLegacyPassword()

        #expect(try scoped.keychain.readPassword() == "existing-secret")
        #expect(scoped.defaults.string(forKey: "polestar_password") == nil)
    }
}
