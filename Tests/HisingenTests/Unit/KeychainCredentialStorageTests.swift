import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport


@MainActor
struct KeychainCredentialStorageTests {

    @Test
    func testEmailMigratesFromUserDefaultsIntoKeychain() throws {
        let service = "io.kheirallah.hisingen.tests.\(UUID().uuidString)"
        let keychain = KeychainStore(service: service)
        let suiteName = TestDefaults.suite("HisingenTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suiteName))
        defer {
            try? keychain.deleteEmail()
            defaults.removePersistentDomain(forName: suiteName)
        }

        defaults.set("driver@example.invalid", forKey: "polestar_email")
        let preferences = PreferencesStore(defaults: defaults, keychain: keychain)

        #expect(preferences.email == "driver@example.invalid")
        #expect(defaults.string(forKey: "polestar_email") == nil)
        try #expect(keychain.readEmail() == "driver@example.invalid")

        preferences.email = "updated@example.invalid"
        try #expect(keychain.readEmail() == "updated@example.invalid")
        #expect(defaults.string(forKey: "polestar_email") == nil)

        preferences.email = ""
        try #expect(keychain.readEmail() == nil)
    }

    @Test
    func testInvalidateMemoryCacheDropsEntriesForAllKeyFamilies() throws {
        let service = "io.kheirallah.hisingen.tests.\(UUID().uuidString)"
        let reader = KeychainStore(service: service)
        let externalWriter = KeychainStore(service: service)
        defer {
            try? externalWriter.deleteSessionToken()
            try? externalWriter.deleteVolvoSessionToken()
            try? externalWriter.deleteHomeAssistantToken()
            try? externalWriter.deleteElectricityMapsKey()
            try? externalWriter.deleteChargerCredentials(vendor: "nexblue")
        }

        // Prime negative cache entries in `reader` across standard and integration key families.
        #expect(try reader.readSessionToken() == nil)
        #expect(try reader.readVolvoSessionToken() == nil)
        #expect(try reader.readHomeAssistantToken() == nil)
        #expect(try reader.readElectricityMapsKey() == nil)
        #expect(try reader.readChargerCredentials(vendor: "nexblue") == nil)

        try externalWriter.saveSessionToken("polestar-r1")
        try externalWriter.saveVolvoSessionToken("volvo-r1")
        try externalWriter.saveHomeAssistantToken("ha-token")
        try externalWriter.saveElectricityMapsKey("emaps-key")
        try externalWriter.saveChargerCredentials("charger-secret", vendor: "nexblue")

        // Dropping cached entries must not leave `.value(nil)` tombstones blocking reads.
        reader.invalidateMemoryCache()

        #expect(try reader.readSessionToken() == "polestar-r1")
        #expect(try reader.readVolvoSessionToken() == "volvo-r1")
        #expect(try reader.readHomeAssistantToken() == "ha-token")
        #expect(try reader.readElectricityMapsKey() == "emaps-key")
        #expect(try reader.readChargerCredentials(vendor: "nexblue") == "charger-secret")
    }

    @Test
    func testReadFreshObservesCrossInstanceTokenRotationWithoutFullInvalidation() throws {
        let service = "io.kheirallah.hisingen.tests.\(UUID().uuidString)"
        let appStore = KeychainStore(service: service)
        let cliStore = KeychainStore(service: service)
        defer {
            try? cliStore.deleteSessionToken()
            try? cliStore.deleteVolvoSessionToken()
        }

        try appStore.saveSessionToken("r1")
        try appStore.saveVolvoSessionToken("vr1")
        #expect(try appStore.readSessionToken() == "r1")
        #expect(try appStore.readVolvoSessionToken() == "vr1")

        try cliStore.saveSessionToken("r2")
        try cliStore.saveVolvoSessionToken("vr2")

        #expect(try appStore.readFreshSessionToken() == "r2")
        #expect(try appStore.readFreshVolvoSessionToken() == "vr2")
    }

    // Characterization for the presence-bit refactor: these pin today's save/read/delete
    // behaviour of the four single-value Polestar accounts, including which ones mirror into
    // the standard defaults domain from a test service. The refactor must not change any of it.
    @Test
    func polestarPresenceBitsFollowSaveReadAndDelete() throws {
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        let standard = UserDefaults.standard
        let bits = ["has_polestar_email", "has_polestar_password", "has_polestar_session"]
        let previous = bits.map { standard.bool(forKey: $0) }
        defer {
            try? keychain.deleteEmail()
            try? keychain.deletePassword()
            try? keychain.deleteSessionToken()
            for (bit, value) in zip(bits, previous) { standard.set(value, forKey: bit) }
        }

        #expect(!keychain.hasStoredPolestarEmail)
        try keychain.saveEmail("driver@example.invalid")
        #expect(keychain.hasStoredPolestarEmail)
        #expect(try keychain.readEmail() == "driver@example.invalid")
        try keychain.deleteEmail()
        #expect(!keychain.hasStoredPolestarEmail)

        try keychain.savePassword("secret")
        #expect(keychain.hasStoredPolestarPassword)
        #expect(try keychain.readPassword() == "secret")
        try keychain.deletePassword()
        #expect(!keychain.hasStoredPolestarPassword)
        try keychain.savePassword("")
        #expect(!keychain.hasStoredPolestarPassword)

        #expect(!keychain.hasStoredPolestarSession)
        try keychain.saveSessionToken("refresh-1")
        #expect(keychain.hasStoredPolestarSession)
        #expect(try keychain.readFreshSessionToken() == "refresh-1")
        try keychain.deleteSessionToken()
        #expect(!keychain.hasStoredPolestarSession)
    }

    @Test
    func commandSessionPresenceSkipsTheDefaultsMirrorForTestServices() throws {
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        let standard = UserDefaults.standard
        let previous = standard.bool(forKey: "has_polestar_cmd_session")
        defer {
            try? keychain.deleteCommandSessionToken()
            standard.set(previous, forKey: "has_polestar_cmd_session")
        }

        standard.set(false, forKey: "has_polestar_cmd_session")
        #expect(!keychain.hasStoredCommandSession)
        try keychain.saveCommandSessionToken("cmd-refresh-1")
        #expect(keychain.hasStoredCommandSession)
        // The one account that must not mirror under a test service: its reader asks the
        // test store, and a mirrored bit would leak one test's grant into another's.
        #expect(!standard.bool(forKey: "has_polestar_cmd_session"))
        #expect(try keychain.readCommandSessionToken() == "cmd-refresh-1")
        #expect(!standard.bool(forKey: "has_polestar_cmd_session"))
        try keychain.deleteCommandSessionToken()
        #expect(!keychain.hasStoredCommandSession)
    }

    @Test
    func unavailableFileLockDoesNotRunRefreshBody() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }

        let coordinator = OAuthRefreshLockCoordinator()
        await #expect(throws: POSIXError.self) {
            try await coordinator.withLock(key: "test", fileLockURL: directory, timeout: 0) {
                Issue.record("The refresh ran without a file lock.")
            }
        }
    }
}
