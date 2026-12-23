

import Darwin
import Foundation
import OSLog
import Security
@testable import HisingenSupport

enum KeychainError: Error, LocalizedError {
    case status(OSStatus)
    /// The item exists but macOS is waiting for the owner to approve access (an ACL consent
    /// prompt). The prompt can be unanswerable from the current context, e.g. a background
    /// launch, so callers must not treat this as "credential gone" and must not retry in a
    /// loop: each retry can block its thread on the pending prompt.
    case interactionRequired
    /// A test process tried to write the production Keychain items. Tests must hand the store
    /// an isolated `io.kheirallah.hisingen.tests.` service; a default-constructed one would
    /// overwrite the developer's real sign-in.
    case productionItemsFromTests

    /// macOS reports a pending ACL consent with errSecInteractionRequired.
    var isInteractionRequired: Bool {
        if case .interactionRequired = self { return true }
        return false
    }

    static func isInteractionRequired(_ error: Error) -> Bool {
        (error as? KeychainError)?.isInteractionRequired ?? false
    }

    var errorDescription: String? {
        switch self {
        case .status(let code):
            let msg = SecCopyErrorMessageString(code, nil) as String? ?? "OSStatus \(code)"
            return L10n.format("Keychain error: %@", msg)
        case .interactionRequired:
            return L10n.text("Hisingen is waiting for Keychain access to be approved.")
        case .productionItemsFromTests:
            return "A test tried to modify the production Keychain items."
        }
    }
}

/// Holds secrets this process has read, for a limited time. The clock keeps running through
/// sleep, so a Mac that wakes after `lifetime` reads the Keychain again.
private final class InMemorySecretCache: @unchecked Sendable {
    private let lock = NSLock()
    enum Entry { case value(String?) }
    private var cache: [String: (entry: Entry, storedAt: ContinuousClock.Instant)] = [:]
    private let lifetime: Duration
    private let now: @Sendable () -> ContinuousClock.Instant

    init(lifetime: Duration, now: @escaping @Sendable () -> ContinuousClock.Instant) {
        self.lifetime = lifetime
        self.now = now
    }

    func get(_ key: String) -> Entry? {
        lock.lock()
        defer { lock.unlock() }
        removeExpired()
        return cache[key]?.entry
    }

    func set(_ key: String, value: String?) {
        lock.lock()
        defer { lock.unlock() }
        removeExpired()
        cache[key] = (.value(value), now())
    }

    /// Every access clears all expired entries, so a secret that is never asked for again does
    /// not stay in memory for as long as the app runs.
    private func removeExpired() {
        let oldest = now() - lifetime
        cache = cache.filter { $0.value.storedAt > oldest }
    }

    func remove(_ key: String) {
        lock.lock()
        defer { lock.unlock() }
        cache.removeValue(forKey: key)
    }

    func removeAll() {
        lock.lock()
        defer { lock.unlock() }
        cache.removeAll()
    }
}

struct StoredOAuthSession: Codable, Equatable, Sendable {
    let accessToken: String
    let refreshToken: String
    let expiresAt: Date
    let lifetime: TimeInterval
    let generation: UInt64
    var previousRefreshTokenHashes: [Data]? = nil
}

enum OAuthSessionSlot: String, CaseIterable, Sendable {
    case polestarSession = "polestar-oauth-session"
    case polestarCommand = "polestar-command-oauth-session"
    case volvoSession = "volvo-oauth-session"
}

/// Serializes refresh grants per `(service, slot)` inside the current process and, for the
/// production Keychain service, across `Hisingen.app` and `Hisingen cli` using non-blocking
/// advisory file locks so single-use refresh tokens are not rotated out from under another
/// live process.
actor OAuthRefreshLockCoordinator {
    static let shared = OAuthRefreshLockCoordinator()

    private var lockedKeys: Set<String> = []
    private var waiters: [String: [CheckedContinuation<Void, Never>]] = [:]

    func withLock<T: Sendable>(
        key: String,
        fileLockURL: URL?,
        timeout: TimeInterval,
        body: @Sendable () async throws -> T
    ) async throws -> T {
        await acquireInProcess(key: key)
        defer { releaseInProcess(key: key) }

        try Task.checkCancellation()
        let lockFD = try await acquireFileLock(url: fileLockURL, timeout: timeout)
        defer {
            if let lockFD {
                var unlock = Darwin.flock()
                unlock.l_type = Int16(F_UNLCK)
                unlock.l_whence = Int16(SEEK_SET)
                _ = Darwin.fcntl(lockFD, F_SETLK, &unlock)
                _ = Darwin.close(lockFD)
            }
        }
        return try await body()
    }

    private func acquireInProcess(key: String) async {
        if !lockedKeys.contains(key) {
            lockedKeys.insert(key)
            return
        }
        await withCheckedContinuation { continuation in
            waiters[key, default: []].append(continuation)
        }
    }

    private func releaseInProcess(key: String) {
        if var queue = waiters[key], !queue.isEmpty {
            let next = queue.removeFirst()
            waiters[key] = queue.isEmpty ? nil : queue
            next.resume()
        } else {
            lockedKeys.remove(key)
        }
    }

    private func acquireFileLock(url: URL?, timeout: TimeInterval) async throws -> Int32? {
        guard let url else { return nil }
        let directory = url.deletingLastPathComponent()
        try FileManager.default.createDirectory(
            at: directory,
            withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700]
        )
        let fd = Darwin.open(url.path, O_CREAT | O_RDWR, 0o600)
        guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }

        var lock = Darwin.flock()
        lock.l_type = Int16(F_WRLCK)
        lock.l_whence = Int16(SEEK_SET)

        let deadline = Date().addingTimeInterval(timeout)
        while Darwin.fcntl(fd, F_SETLK, &lock) != 0 {
            let failure = errno
            if failure != EAGAIN && failure != EACCES {
                _ = Darwin.close(fd)
                throw POSIXError(POSIXErrorCode(rawValue: failure) ?? .EIO)
            }
            if Date() >= deadline {
                _ = Darwin.close(fd)
                throw POSIXError(.ETIMEDOUT)
            }
            do {
                try await Task.sleep(for: .milliseconds(25))
            } catch {
                _ = Darwin.close(fd)
                throw error
            }
        }
        return fd
    }
}

/// A short advisory lock for a synchronous read-change-write. `flock` belongs to the open file,
/// so it also excludes another instance in this process.
final class CredentialFileLock {
    private let descriptor: Int32

    init(url: URL, timeout: TimeInterval) throws {
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(), withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700])
        descriptor = Darwin.open(url.path, O_CREAT | O_RDWR | O_CLOEXEC, 0o600)
        guard descriptor >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        let deadline = Date().addingTimeInterval(timeout)
        while flock(descriptor, LOCK_EX | LOCK_NB) != 0 {
            let failure = errno
            guard failure == EWOULDBLOCK || failure == EINTR, Date() < deadline else {
                _ = Darwin.close(descriptor)
                throw POSIXError(failure == EWOULDBLOCK ? .ETIMEDOUT : POSIXErrorCode(rawValue: failure) ?? .EIO)
            }
            usleep(10_000)
        }
    }

    func release() {
        _ = flock(descriptor, LOCK_UN)
        _ = Darwin.close(descriptor)
    }
}

private final class OnceFlag: @unchecked Sendable {
    private let lock = NSLock()
    private var claimed = false

    var isClaimed: Bool { lock.withLock { claimed } }

    func claim() -> Bool {
        lock.lock()
        defer { lock.unlock() }
        defer { claimed = true }
        return !claimed
    }
}

private final class TestSecretStore: @unchecked Sendable {
    private let lock = NSLock()
    private var values: [String: String] = [:]

    func get(_ key: String) -> String? {
        lock.lock()
        defer { lock.unlock() }
        return values[key]
    }

    func set(_ key: String, value: String?) {
        lock.lock()
        defer { lock.unlock() }
        if let value { values[key] = value } else { values.removeValue(forKey: key) }
    }
}

private struct VolvoSecretBundle: Codable, Equatable {
    var clientSecret: String?
    var apiKey: String?
    var sessionToken: String?
}

private struct PolestarDataPortalSecretBundle: Codable, Equatable {
    var accountID: String?
    var clientID: String?
    var clientSecret: String?
}

struct KeychainStore: Sendable {
    static let app = KeychainStore(service: "io.kheirallah.hisingen")

    let service: String
    private let memoryCache: InMemorySecretCache
    private let volvoBundleLock = NSLock()
    private let polestarDataPortalBundleLock = NSLock()
    private let operationLock = NSRecursiveLock()
    private let security: any KeychainSecurity
    private let logger = AppLog.logger("keychain")

    static let cacheLifetime: Duration = .seconds(15 * 60)

    init(service: String, security: any KeychainSecurity = SystemKeychainSecurity(),
         now: @escaping @Sendable () -> ContinuousClock.Instant = { .now }) {
        self.service = service
        self.security = security
        self.memoryCache = InMemorySecretCache(lifetime: Self.cacheLifetime, now: now)
    }

    /// One single-value account and the non-secret presence bit that mirrors it in defaults.
    /// Keeping the account name and its bit together here means a copy-paste slip cannot pair
    /// one account's writes with another account's bit. The command session is the one account
    /// that does not mirror under a test service, because its reader asks the test store
    /// directly and a mirrored bit would leak one test's grant into another's keychain.
    private struct PresenceAccount {
        let name: String
        let presenceKey: String
        let mirrorsUnderTestService: Bool
    }

    private static let passwordAccount = PresenceAccount(
        name: "polestar-password", presenceKey: "has_polestar_password", mirrorsUnderTestService: true)
    private static let emailAccount = PresenceAccount(
        name: "polestar-email", presenceKey: "has_polestar_email", mirrorsUnderTestService: true)
    private static let sessionAccount = PresenceAccount(
        name: "polestar-refresh-token", presenceKey: "has_polestar_session", mirrorsUnderTestService: true)
    private static let volvoBundleAccount = "volvo-credentials-bundle"
    private static let commandSessionAccount = PresenceAccount(
        name: "polestar-command-refresh-token", presenceKey: "has_polestar_cmd_session", mirrorsUnderTestService: false)
    private static let polestarDataPortalBundleAccount = "polestar-dataportal-credentials"
    private static let polestarDataPortalTokenAccount = "polestar-dataportal-token"
    private static let homeAssistantTokenAccount = "home-assistant-long-lived-token"
    private static let electricityMapsKeyAccount = "electricity-maps-api-key"

    /// Non-secret mirrors used only to decide whether an explicit restore attempt is useful.
    /// Authentication still reads and validates the real Keychain values.
    var hasStoredPolestarSession: Bool { hasPresence(Self.sessionAccount) }
    var hasStoredPolestarPassword: Bool { hasPresence(Self.passwordAccount) }
    var hasStoredPolestarEmail: Bool { hasPresence(Self.emailAccount) }
    var hasStoredCommandSession: Bool { hasPresence(Self.commandSessionAccount) }
    var hasStoredVolvoSession: Bool {
        UserDefaults.standard.bool(forKey: "has_volvo_session")
    }
    var hasStoredVolvoAppCredentials: Bool {
        if isTestService {
            return (try? readVolvoClientSecret()) != nil
                && (try? readVolvoApiKey()) != nil
        }
        return UserDefaults.standard.bool(forKey: "has_volvo_client_secret")
            && UserDefaults.standard.bool(forKey: "has_volvo_api_key")
    }
    var hasStoredPolestarDataPortalCredentials: Bool {
        if isTestService {
            return (try? readPolestarDataPortalClientID()) != nil
                && (try? readPolestarDataPortalClientSecret()) != nil
        }
        return UserDefaults.standard.bool(forKey: "has_polestar_dataportal_credentials")
    }

    /// Presence-aware forms of the generic account operations below. Every save, read and
    /// delete of a `PresenceAccount` maintains its bit here, so the per-account methods under
    /// this comment carry no defaults writes of their own.
    private func setPresence(_ present: Bool, for account: PresenceAccount) {
        guard account.mirrorsUnderTestService || !isTestService else { return }
        UserDefaults.standard.set(present, forKey: account.presenceKey)
    }

    private func hasPresence(_ account: PresenceAccount) -> Bool {
        if isTestService {
            return Self.testStore.get(cacheKey(account: account.name))?.isEmpty == false
        }
        return UserDefaults.standard.bool(forKey: account.presenceKey)
    }

    private func save(_ value: String, account: PresenceAccount) throws {
        try save(value, account: account.name)
        setPresence(!value.isEmpty, for: account)
    }

    private func read(account: PresenceAccount) throws -> String? {
        let value = try read(account: account.name)
        setPresence(value?.isEmpty == false, for: account)
        return value
    }

    private func readFresh(account: PresenceAccount) throws -> String? {
        let value = try readFresh(account: account.name)
        setPresence(value?.isEmpty == false, for: account)
        return value
    }

    private func delete(account: PresenceAccount) throws {
        try delete(account: account.name)
        setPresence(false, for: account)
    }

    func saveEmail(_ email: String) throws {
        try save(email, account: Self.emailAccount)
    }
    func readEmail() throws -> String? {
        try read(account: Self.emailAccount)
    }
    func deleteEmail() throws {
        try delete(account: Self.emailAccount)
    }

    func savePassword(_ password: String) throws {
        try save(password, account: Self.passwordAccount)
    }
    func readPassword() throws -> String? {
        try read(account: Self.passwordAccount)
    }
    func deletePassword() throws {
        try delete(account: Self.passwordAccount)
    }

    func saveSessionToken(_ token: String) throws {
        try save(token, account: Self.sessionAccount)
        clearMismatchedOAuthSession(slot: .polestarSession, expectedRefreshToken: token)
    }
    func readSessionToken() throws -> String? {
        try read(account: Self.sessionAccount)
    }
    func readFreshSessionToken() throws -> String? {
        try readFresh(account: Self.sessionAccount)
    }
    func deleteSessionToken() throws {
        try deleteBoth({ try delete(account: Self.sessionAccount) }, oauthSession: .polestarSession)
    }

    /// Refresh token for the Polestar command client, kept separate from the primary session
    /// because the two are issued to different OAuth clients and expire independently.
    /// Its `PresenceAccount` is the one that does not mirror into defaults under a test service.
    func saveCommandSessionToken(_ token: String) throws {
        try save(token, account: Self.commandSessionAccount)
        clearMismatchedOAuthSession(slot: .polestarCommand, expectedRefreshToken: token)
    }
    func readCommandSessionToken() throws -> String? {
        try read(account: Self.commandSessionAccount)
    }
    func readFreshCommandSessionToken() throws -> String? {
        try readFresh(account: Self.commandSessionAccount)
    }
    func deleteCommandSessionToken() throws {
        try deleteBoth({ try delete(account: Self.commandSessionAccount) }, oauthSession: .polestarCommand)
    }

    /// Stores one account's exported credential bundle. The active account continues to use the
    /// fixed slots above, so every API and Keychain reader keeps its existing path; switching
    /// accounts swaps which bundle occupies those slots. The payload is opaque JSON, base64
    /// wrapped so it uses the same string Keychain path as every other secret.
    func saveAccountCredentialBundle(_ data: Data, accountID: String) throws {
        try save(data.base64EncodedString(), account: "account-credentials-\(accountID)")
    }

    func readAccountCredentialBundle(accountID: String) throws -> Data? {
        guard let encoded = try read(account: "account-credentials-\(accountID)"),
              let data = Data(base64Encoded: encoded) else { return nil }
        return data
    }

    /// Delete whole bundles on a full erase. Reading them first can migrate old secrets back in.
    func eraseVehicleCredentials() -> Bool {
        var complete = true
        for account in [Self.emailAccount, Self.passwordAccount, Self.sessionAccount, Self.commandSessionAccount] {
            do { try delete(account: account) } catch { complete = false }
        }
        for slot in OAuthSessionSlot.allCases {
            do { try deleteOAuthSession(slot: slot) } catch { complete = false }
        }
        do { try deletePolestarDataPortalToken() } catch { complete = false }
        do {
            try delete(account: Self.polestarDataPortalBundleAccount)
            Self.updatePolestarDataPortalPresenceFlags(PolestarDataPortalSecretBundle())
        } catch { complete = false }
        var volvoCleared = true
        for account in [Self.volvoBundleAccount, "volvo-client-secret", "volvo-vcc-api-key", "volvo-refresh-token"] {
            do { try delete(account: account) } catch { volvoCleared = false }
        }
        if volvoCleared {
            Self.updateVolvoPresenceFlags(VolvoSecretBundle(clientSecret: nil, apiKey: nil, sessionToken: nil))
        }
        invalidateMemoryCache()
        return complete && volvoCleared
    }

    func deleteAccountCredentialBundle(accountID: String) throws {
        try delete(account: "account-credentials-\(accountID)")
    }

    func saveVolvoSessionToken(_ token: String) throws {
        try mutateVolvoBundle { $0.sessionToken = token }
        clearMismatchedOAuthSession(slot: .volvoSession, expectedRefreshToken: token)
    }

    func readVolvoSessionToken() throws -> String? {
        try readVolvoBundle().sessionToken
    }

    func readFreshVolvoSessionToken() throws -> String? {
        try readVolvoBundle(fresh: true).sessionToken
    }

    func deleteVolvoSessionToken() throws {
        try deleteBoth({ try mutateVolvoBundle { $0.sessionToken = nil } }, oauthSession: .volvoSession)
    }

    /// The OAuth session item holds an access and a refresh token of its own, so a failure to
    /// delete it is a failed sign-out. Both deletions are attempted before either is reported.
    private func deleteBoth(_ deleteToken: () throws -> Void, oauthSession slot: OAuthSessionSlot) throws {
        let token = Result { try deleteToken() }
        let session = Result { try deleteOAuthSession(slot: slot) }
        try token.get()
        try session.get()
    }

    func readOAuthSession(slot: OAuthSessionSlot) throws -> StoredOAuthSession? {
        guard let raw = try readFresh(account: slot.rawValue, migrateLegacy: false),
              let data = raw.data(using: .utf8) else { return nil }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try? decoder.decode(StoredOAuthSession.self, from: data)
    }

    func saveOAuthSession(_ session: StoredOAuthSession, slot: OAuthSessionSlot) throws {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let data = try encoder.encode(session)
        guard let raw = String(data: data, encoding: .utf8) else { return }
        try save(raw, account: slot.rawValue)
    }

    func deleteOAuthSession(slot: OAuthSessionSlot) throws {
        try delete(account: slot.rawValue)
    }

    func withCrossProcessRefreshLock<T: Sendable>(
        slot: OAuthSessionSlot,
        timeout: TimeInterval = 15,
        body: @Sendable () async throws -> T
    ) async throws -> T {
        let fileLockURL: URL?
        if isTestService {
            fileLockURL = nil
        } else if let appSupport = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first {
            fileLockURL = appSupport
                .appendingPathComponent("Hisingen", isDirectory: true)
                .appendingPathComponent("Locks", isDirectory: true)
                .appendingPathComponent("\(slot.rawValue).lock", isDirectory: false)
        } else {
            throw POSIXError(.ENOENT)
        }
        return try await OAuthRefreshLockCoordinator.shared.withLock(
            key: cacheKey(account: slot.rawValue),
            fileLockURL: fileLockURL,
            timeout: timeout,
            body: body
        )
    }

    func sharedOAuthSessionStore(for slot: OAuthSessionSlot) -> TokenLifecycle.SharedSessionStore {
        let readRefresh: @Sendable () throws -> String? = switch slot {
        case .polestarSession: { try readFreshSessionToken() }
        case .polestarCommand: { try readFreshCommandSessionToken() }
        case .volvoSession: { try readFreshVolvoSessionToken() }
        }
        return TokenLifecycle.SharedSessionStore(
            readSession: { try readOAuthSession(slot: slot) },
            readRefreshToken: readRefresh,
            writeSession: { try saveOAuthSession($0, slot: slot) },
            withLock: { body in
                try await withCrossProcessRefreshLock(slot: slot, body: body)
            }
        )
    }

    private func clearMismatchedOAuthSession(slot: OAuthSessionSlot, expectedRefreshToken: String) {
        if let existing = try? readOAuthSession(slot: slot), existing.refreshToken != expectedRefreshToken {
            try? deleteOAuthSession(slot: slot)
        }
    }

    func saveVolvoClientSecret(_ value: String) throws {
        try mutateVolvoBundle { $0.clientSecret = value }
    }

    func readVolvoClientSecret() throws -> String? {
        try readVolvoBundle().clientSecret
    }

    func deleteVolvoClientSecret() throws {
        try mutateVolvoBundle { $0.clientSecret = nil }
    }

    func saveVolvoApiKey(_ value: String) throws {
        try mutateVolvoBundle { $0.apiKey = value }
    }

    func readVolvoApiKey() throws -> String? {
        try readVolvoBundle().apiKey
    }

    func deleteVolvoApiKey() throws {
        try mutateVolvoBundle { $0.apiKey = nil }
    }

    func savePolestarDataPortalCredentials(accountID: String? = nil, clientID: String, clientSecret: String) throws {
        try mutatePolestarDataPortalBundle {
            if let accountID { $0.accountID = accountID }
            $0.clientID = clientID
            $0.clientSecret = clientSecret
        }
    }

    func readPolestarDataPortalAccountID() throws -> String? {
        try readPolestarDataPortalBundle().accountID
    }

    func readPolestarDataPortalClientID() throws -> String? {
        try readPolestarDataPortalBundle().clientID
    }

    func readPolestarDataPortalClientSecret() throws -> String? {
        try readPolestarDataPortalBundle().clientSecret
    }

    func deletePolestarDataPortalCredentials() throws {
        try mutatePolestarDataPortalBundle {
            $0.accountID = nil
            $0.clientID = nil
            $0.clientSecret = nil
        }
    }

    /// Earlier versions stored a portal access token. The portal now signs in with its client
    /// credentials, so the item is only ever deleted.
    func deletePolestarDataPortalToken() throws {
        try delete(account: Self.polestarDataPortalTokenAccount)
    }

    /// Home Assistant long-lived access token for the optional Home Charging integration.
    /// Stored alone in its own item: it never joins a settings archive, an export or a log,
    /// and the presence mirror below lets views ask "is a token saved" without a Keychain read.
    var hasStoredHomeAssistantToken: Bool {
        if isTestService {
            return Self.testStore.get(cacheKey(account: Self.homeAssistantTokenAccount))?.isEmpty == false
        }
        return UserDefaults.standard.bool(forKey: "has_home_assistant_token")
    }
    func saveHomeAssistantToken(_ token: String) throws {
        try save(token, account: Self.homeAssistantTokenAccount)
        guard !isTestService else { return }
        UserDefaults.standard.set(!token.isEmpty, forKey: "has_home_assistant_token")
    }
    func readHomeAssistantToken() throws -> String? {
        let value = try read(account: Self.homeAssistantTokenAccount)
        if !isTestService {
            UserDefaults.standard.set(value?.isEmpty == false, forKey: "has_home_assistant_token")
        }
        return value
    }
    func deleteHomeAssistantToken() throws {
        try delete(account: Self.homeAssistantTokenAccount)
        guard !isTestService else { return }
        UserDefaults.standard.set(false, forKey: "has_home_assistant_token")
    }

    /// Electricity Maps API token for live grid carbon. Stored alone, like the other provider
    /// secrets: it never joins a settings archive, an export or a log, and the presence mirror
    /// lets the settings card say "key saved" without reading the Keychain.
    var hasStoredElectricityMapsKey: Bool {
        if isTestService {
            return Self.testStore.get(cacheKey(account: Self.electricityMapsKeyAccount))?.isEmpty == false
        }
        return UserDefaults.standard.bool(forKey: "has_electricity_maps_key")
    }
    func saveElectricityMapsKey(_ key: String) throws {
        try save(key, account: Self.electricityMapsKeyAccount)
        guard !isTestService else { return }
        UserDefaults.standard.set(!key.isEmpty, forKey: "has_electricity_maps_key")
    }
    func readElectricityMapsKey() throws -> String? {
        let value = try read(account: Self.electricityMapsKeyAccount)
        if !isTestService {
            UserDefaults.standard.set(value?.isEmpty == false, forKey: "has_electricity_maps_key")
        }
        return value
    }
    func deleteElectricityMapsKey() throws {
        try delete(account: Self.electricityMapsKeyAccount)
        guard !isTestService else { return }
        UserDefaults.standard.set(false, forKey: "has_electricity_maps_key")
    }

    func saveENTSOEToken(_ token: String) throws {
        try save(token, account: "entsoe-transparency-token")
    }

    func readENTSOEToken() throws -> String? {
        try read(account: "entsoe-transparency-token")
    }

    func deleteENTSOEToken() throws {
        try delete(account: "entsoe-transparency-token")
    }

    /// Where alerts for the phone go. An ntfy topic works like a password, so the whole target is
    /// stored here and not in the preferences.
    func savePhoneAlertTarget(_ target: String) throws {
        try save(target, account: "phone-alert-target")
    }

    func readPhoneAlertTarget() throws -> String? {
        try read(account: "phone-alert-target")
    }

    func deletePhoneAlertTarget() throws {
        try delete(account: "phone-alert-target")
    }

    /// Opens and writes encrypted backups. Kept so the weekly copy can be written unattended.
    func saveBackupPassphrase(_ passphrase: String) throws {
        try save(passphrase, account: "backup-passphrase")
    }

    func readBackupPassphrase() throws -> String? {
        try read(account: "backup-passphrase")
    }

    func deleteBackupPassphrase() throws {
        try delete(account: "backup-passphrase")
    }

    /// One Keychain item per direct charger vendor. Easee and Zaptec use a login JSON payload,
    /// while NexBlue stores a refresh token.
    func hasStoredChargerCredentials(vendor: String) -> Bool {
        let account = Self.chargerCredentialsAccount(vendor)
        if isTestService { return Self.testStore.get(cacheKey(account: account))?.isEmpty == false }
        return UserDefaults.standard.bool(forKey: Self.chargerCredentialsPresenceKey(vendor))
    }
    func saveChargerCredentials(_ value: String, vendor: String) throws {
        try save(value, account: Self.chargerCredentialsAccount(vendor))
        guard !isTestService else { return }
        UserDefaults.standard.set(!value.isEmpty, forKey: Self.chargerCredentialsPresenceKey(vendor))
    }
    func readChargerCredentials(vendor: String) throws -> String? {
        let value = try read(account: Self.chargerCredentialsAccount(vendor))
        if !isTestService {
            UserDefaults.standard.set(value?.isEmpty == false, forKey: Self.chargerCredentialsPresenceKey(vendor))
        }
        return value
    }
    func deleteChargerCredentials(vendor: String) throws {
        try delete(account: Self.chargerCredentialsAccount(vendor))
        guard !isTestService else { return }
        UserDefaults.standard.set(false, forKey: Self.chargerCredentialsPresenceKey(vendor))
    }
    private static func chargerCredentialsAccount(_ vendor: String) -> String { "charger-credentials-\(vendor)" }
    private static func chargerCredentialsPresenceKey(_ vendor: String) -> String { "has_charger_credentials_\(vendor)" }

    /// Read-modify-write of the Volvo credential bundle. The bundle is one Keychain item
    /// holding three secrets, so concurrent single-field writes (e.g. a sign-in flow saving
    /// the client secret while a token refresh persists the session token) would otherwise
    /// drop one of the fields – last writer wins with its stale copy of the other two.
    private func mutateVolvoBundle(_ mutate: (inout VolvoSecretBundle) -> Void) throws {
        volvoBundleLock.lock()
        defer { volvoBundleLock.unlock() }
        let fileLock = try acquireBundleFileLock()
        defer { fileLock?.release() }
        var bundle = try replacingUnreadable(with: VolvoSecretBundle()) { try readVolvoBundle(fresh: true) }
        let before = bundle
        mutate(&bundle)
        // Re-signing in with the credentials already on file writes the same values back. Skipping
        // that no-op matters: the write can fail for reasons unrelated to the sign-in (a full disk
        // returns ENOSPC), and it used to turn an otherwise completed sign-in into a failure.
        guard bundle != before else {
            Self.updateVolvoPresenceFlags(bundle)
            return
        }
        try saveVolvoBundle(bundle)
    }

    /// An item that cannot be decoded holds nothing worth merging into. Saving or removing a
    /// credential starts from an empty bundle instead of failing on every attempt.
    private func replacingUnreadable<Bundle>(with empty: Bundle, read: () throws -> Bundle) throws -> Bundle {
        do { return try read() } catch KeychainError.status(errSecDecode) { return empty }
    }

    /// The app and `Hisingen cli` both read, change and write these bundles. The lock is held for
    /// a few Keychain calls, so a wait this long means the other process is stuck on a prompt.
    private func acquireBundleFileLock() throws -> CredentialFileLock? {
        guard !isTestService, security is SystemKeychainSecurity,
              let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first else {
            return nil
        }
        return try CredentialFileLock(
            url: support.appendingPathComponent("Hisingen/Locks/credential-bundles.lock"), timeout: 2)
    }

    private func readVolvoBundle(fresh: Bool = false) throws -> VolvoSecretBundle {
        // Do not collapse a denied/corrupt bundle read into "no credentials": callers that
        // mutate this read-modify-write item must never overwrite an inaccessible bundle with
        // a partial value. Throwing also avoids three follow-on legacy queries/prompts.
        let bundleRaw = fresh ? try readFresh(account: Self.volvoBundleAccount) : try read(account: Self.volvoBundleAccount)
        if let raw = bundleRaw {
            do {
                let bundle = try JSONDecoder().decode(VolvoSecretBundle.self, from: Data(raw.utf8))
                Self.updateVolvoPresenceFlags(bundle)
                return bundle
            } catch {
                // Corrupt item is otherwise undeletable: every mutating path throws
                // before reaching the delete-empty branch. Drop it so credentials
                // can be re-created cleanly.
                try? delete(account: Self.volvoBundleAccount)
                Self.updateVolvoPresenceFlags(VolvoSecretBundle(clientSecret: nil, apiKey: nil, sessionToken: nil))
                throw KeychainError.status(errSecDecode)
            }
        }
        let legacySecret = fresh ? try readFresh(account: "volvo-client-secret") : try read(account: "volvo-client-secret")
        let legacyApiKey = fresh ? try readFresh(account: "volvo-vcc-api-key") : try read(account: "volvo-vcc-api-key")
        let legacySession = fresh ? try readFresh(account: "volvo-refresh-token") : try read(account: "volvo-refresh-token")
        let bundle = VolvoSecretBundle(clientSecret: legacySecret, apiKey: legacyApiKey,
                                       sessionToken: legacySession)
        if legacySecret != nil || legacyApiKey != nil || legacySession != nil {
            try? saveVolvoBundle(bundle)
        } else {
            Self.updateVolvoPresenceFlags(bundle)
        }
        return bundle
    }

    private func saveVolvoBundle(_ bundle: VolvoSecretBundle) throws {
        if bundle.clientSecret == nil && bundle.apiKey == nil && bundle.sessionToken == nil {
            try delete(account: Self.volvoBundleAccount)
            Self.updateVolvoPresenceFlags(bundle)
            return
        }
        let data = try JSONEncoder().encode(bundle)
        let str = String(decoding: data, as: UTF8.self)
        try save(str, account: Self.volvoBundleAccount)
        Self.updateVolvoPresenceFlags(bundle)
    }

    /// Non-secret presence bits let SwiftUI render account state without reading a protected
    /// Keychain item on every body evaluation. The actual values remain Keychain-only and are
    /// still read by the explicit sign-in/session paths that need them.
    private static func updateVolvoPresenceFlags(_ bundle: VolvoSecretBundle) {
        let defaults = UserDefaults.standard
        let hasSecret = bundle.clientSecret?.isEmpty == false
        let hasAPIKey = bundle.apiKey?.isEmpty == false
        defaults.set(hasSecret, forKey: "has_volvo_client_secret")
        defaults.set(hasAPIKey, forKey: "has_volvo_api_key")
        defaults.set(hasSecret && hasAPIKey && bundle.sessionToken?.isEmpty == false,
                     forKey: "has_volvo_session")
    }

    private func mutatePolestarDataPortalBundle(_ mutate: (inout PolestarDataPortalSecretBundle) -> Void) throws {
        polestarDataPortalBundleLock.lock()
        defer { polestarDataPortalBundleLock.unlock() }
        let fileLock = try acquireBundleFileLock()
        defer { fileLock?.release() }
        var isReadable = true
        var bundle = PolestarDataPortalSecretBundle()
        do { bundle = try readPolestarDataPortalBundle(fresh: true) } catch KeychainError.status(errSecDecode) { isReadable = false }
        let before = bundle
        mutate(&bundle)
        guard bundle != before || !isReadable else { return }
        try savePolestarDataPortalBundle(bundle)
    }

    private func readPolestarDataPortalBundle(fresh: Bool = false) throws -> PolestarDataPortalSecretBundle {
        let account = Self.polestarDataPortalBundleAccount
        if let raw = fresh ? try readFresh(account: account) : try read(account: account) {
            guard let bundle = try? JSONDecoder().decode(PolestarDataPortalSecretBundle.self, from: Data(raw.utf8)) else {
                Self.updatePolestarDataPortalPresenceFlags(PolestarDataPortalSecretBundle())
                throw KeychainError.status(errSecDecode)
            }
            Self.updatePolestarDataPortalPresenceFlags(bundle)
            return bundle
        }
        let bundle = PolestarDataPortalSecretBundle()
        Self.updatePolestarDataPortalPresenceFlags(bundle)
        return bundle
    }

    private func savePolestarDataPortalBundle(_ bundle: PolestarDataPortalSecretBundle) throws {
        if bundle.clientID == nil && bundle.clientSecret == nil && bundle.accountID == nil {
            try delete(account: Self.polestarDataPortalBundleAccount)
            Self.updatePolestarDataPortalPresenceFlags(bundle)
            return
        }
        let data = try JSONEncoder().encode(bundle)
        let str = String(decoding: data, as: UTF8.self)
        try save(str, account: Self.polestarDataPortalBundleAccount)
        Self.updatePolestarDataPortalPresenceFlags(bundle)
    }

    private static func updatePolestarDataPortalPresenceFlags(_ bundle: PolestarDataPortalSecretBundle) {
        let hasCredentials = bundle.clientID?.isEmpty == false && bundle.clientSecret?.isEmpty == false
        UserDefaults.standard.set(hasCredentials, forKey: "has_polestar_dataportal_credentials")
    }

    /// Only explicitly test-prefixed services bypass the real Keychain. The previous check
    /// treated *any* service name other than the production one as a test store, so renaming
    /// or adding a second production service would have silently persisted nothing.
    private var isTestService: Bool {
        service.hasPrefix("io.kheirallah.hisingen.tests.")
            || service.hasPrefix("io.kheirallah.hisingen.live-")
    }

    private static let testStore = TestSecretStore()

    /// True when this store would hit the real login Keychain from inside a test run. An
    /// injected `security` double never reaches it, so only the system implementation counts.
    private var wouldWriteProductionItemsFromTests: Bool {
        guard !isTestService, security is SystemKeychainSecurity else { return false }
        let env = ProcessInfo.processInfo.environment
        if env["XCTestConfigurationFilePath"] != nil
            || env["XCTestBundlePath"] != nil
            || env["SWIFT_TESTING_ENABLED"] != nil
            || NSClassFromString("XCTestCase") != nil { return true }
        // `swift test` with Swift Testing sets none of the above: no XCTest class is loaded, the
        // environment carries no XCTest keys, and the host process is SwiftPM's own helper. Without
        // this the guard let a test write into the login Keychain.
        let processName = ProcessInfo.processInfo.processName
        if processName.hasPrefix("swiftpm-testing") || processName == "xctest" { return true }
        return Bundle.main.bundlePath.hasSuffix(".xctest")
    }

    private func cacheKey(account: String) -> String {
        "\(service)|\(account)"
    }

    private func baseQuery(account: String, useDataProtection: Bool = true) -> [String: Any] {
        var query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account
        ]
        if useDataProtection {
            query[kSecUseDataProtectionKeychain as String] = true
        }
        return query
    }

    private func save(_ value: String, account: String) throws {
        operationLock.lock()
        defer { operationLock.unlock() }
        guard !wouldWriteProductionItemsFromTests else { throw KeychainError.productionItemsFromTests }
        // A rewrite of an unchanged secret still touches the item's access list, and a build
        // with a different code identity that does it can reset which apps may read it without
        // a password. The cache only suggests a match: another process may have changed or
        // deleted the item since, so the Keychain decides.
        if case .value(let cached?) = memoryCache.get(cacheKey(account: account)), cached == value,
           (try? readFresh(account: account)) == value {
            return
        }
        if isTestService {
            Self.testStore.set(cacheKey(account: account), value: value)
        } else {
            let status = write(value, account: account, useDataProtection: true)
            if status != errSecSuccess {
                guard status != errSecInteractionRequired else { throw KeychainError.interactionRequired }
                guard Self.dataProtectionUnavailable(status) else { throw KeychainError.status(status) }
                reportLoginKeychainFallback(status)
                let legacyStatus = write(value, account: account, useDataProtection: false)
                guard legacyStatus != errSecInteractionRequired else { throw KeychainError.interactionRequired }
                guard legacyStatus == errSecSuccess else { throw KeychainError.status(legacyStatus) }
            } else {
                // A save can come before the read that would have migrated the item. The copy left
                // in the login keychain would then hold an old secret with nothing to remove it.
                deleteLoginKeychainCopy(account: account)
            }
        }
        memoryCache.set(cacheKey(account: account), value: value)
    }

    private func deleteLoginKeychainCopy(account: String) {
        let status = security.delete(baseQuery(account: account, useDataProtection: false))
        guard status != errSecSuccess, status != errSecItemNotFound else { return }
        logger.error("The login keychain copy of \(Self.itemKind(account), privacy: .public) could not be deleted: OSStatus \(status, privacy: .public)")
    }

    /// Account bundles carry an account id in their name, which does not belong in a log.
    private static func itemKind(_ account: String) -> String {
        account.hasPrefix("account-credentials-") ? "account-credentials" : account
    }

    /// Logged once per launch. Without the entitlement every item goes to the login keychain,
    /// where the accessibility class has no effect, and nothing else would show it.
    private func reportLoginKeychainFallback(_ status: OSStatus) {
        guard Self.fallbackReport.claim() else { return }
        logger.notice("Secrets are stored in the login keychain because the data protection keychain is unavailable: OSStatus \(status, privacy: .public)")
    }
    private static let fallbackReport = OnceFlag()
    static var usedLoginKeychainFallback: Bool { fallbackReport.isClaimed }

    private static func dataProtectionUnavailable(_ status: OSStatus) -> Bool {
        status == errSecMissingEntitlement || status == errSecNotAvailable
    }

    private func write(_ value: String, account: String, useDataProtection: Bool) -> OSStatus {
        let query = baseQuery(account: account, useDataProtection: useDataProtection)
        let attributes: [String: Any] = [
            kSecValueData as String: Data(value.utf8),
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        ]
        let status = security.update(query, attributes: attributes)
        guard status == errSecItemNotFound else { return status }
        let addStatus = security.add(query.merging(attributes) { _, new in new })
        // Another process may have created the item between update and add.
        if addStatus == errSecDuplicateItem {
            return security.update(query, attributes: attributes)
        }
        return addStatus
    }

    private func read(account: String) throws -> String? {
        operationLock.lock()
        defer { operationLock.unlock() }
        if case .value(let cached) = memoryCache.get(cacheKey(account: account)) {
            return cached
        }
        return try readBacking(account: account)
    }

    private func readFresh(account: String, migrateLegacy: Bool = true) throws -> String? {
        operationLock.lock()
        defer { operationLock.unlock() }
        memoryCache.remove(cacheKey(account: account))
        return try readBacking(account: account, migrateLegacy: migrateLegacy)
    }

    private func readBacking(account: String, migrateLegacy: Bool = true) throws -> String? {
        if isTestService {
            let value = Self.testStore.get(cacheKey(account: account))
            memoryCache.set(cacheKey(account: account), value: value)
            return value
        }

        func query(_ dataProtection: Bool) -> [String: Any] {
            var result = baseQuery(account: account, useDataProtection: dataProtection)
            result[kSecReturnData as String] = true
            result[kSecMatchLimit as String] = kSecMatchLimitOne
            return result
        }
        func decode(_ data: Data?) throws -> String {
            guard let data, let value = String(data: data, encoding: .utf8) else {
                throw KeychainError.status(errSecDecode)
            }
            return value
        }

        let (dpStatus, dpData) = security.copy(query(true))
        if dpStatus == errSecSuccess {
            let value = try decode(dpData)
            memoryCache.set(cacheKey(account: account), value: value)
            return value
        }
        // A pending ACL consent lives in the data-protection keychain; querying the legacy
        // keychain here could raise a second prompt, so stop at the first one.
        guard dpStatus != errSecInteractionRequired else { throw KeychainError.interactionRequired }
        guard dpStatus == errSecItemNotFound || Self.dataProtectionUnavailable(dpStatus) else {
            throw KeychainError.status(dpStatus)
        }

        let (legacyStatus, legacyData) = security.copy(query(false))
        if legacyStatus == errSecItemNotFound {
            memoryCache.set(cacheKey(account: account), value: nil)
            return nil
        }
        guard legacyStatus != errSecInteractionRequired else { throw KeychainError.interactionRequired }
        guard legacyStatus == errSecSuccess else { throw KeychainError.status(legacyStatus) }
        let value = try decode(legacyData)
        if Self.dataProtectionUnavailable(dpStatus) { reportLoginKeychainFallback(dpStatus) }
        // Never use the fallback writer for migration: its success might only mean
        // that the legacy item was updated, leaving it as the sole durable copy.
        if migrateLegacy,
           dpStatus == errSecItemNotFound,
           write(value, account: account, useDataProtection: true) == errSecSuccess {
            deleteLoginKeychainCopy(account: account)
        }
        memoryCache.set(cacheKey(account: account), value: value)
        return value
    }

    private func delete(account: String) throws {
        operationLock.lock()
        defer { operationLock.unlock() }
        if isTestService {
            Self.testStore.set(cacheKey(account: account), value: nil)
        } else {
            guard !wouldWriteProductionItemsFromTests else { throw KeychainError.productionItemsFromTests }
            for dataProtection in [true, false] {
                let status = security.delete(baseQuery(account: account, useDataProtection: dataProtection))
                guard status != errSecInteractionRequired else { throw KeychainError.interactionRequired }
                guard status == errSecSuccess || status == errSecItemNotFound
                    || (dataProtection && Self.dataProtectionUnavailable(status)) else {
                    throw KeychainError.status(status)
                }
            }
        }
        memoryCache.set(cacheKey(account: account), value: nil)
    }

    /// Drops all in-memory cached entries so every subsequent read fetches cleanly from Keychain.
    /// Call after any lifecycle transition that deletes or swaps credentials.
    func invalidateMemoryCache() {
        memoryCache.removeAll()
    }
}

enum Keychain {
    /// Presence checks only. They intentionally never touch Security.framework, so views may
    /// evaluate them freely without triggering a Keychain authorization prompt.
    static var hasStoredPolestarEmail: Bool {
        KeychainStore.app.hasStoredPolestarEmail
    }
    static var hasStoredVolvoAppCredentials: Bool {
        KeychainStore.app.hasStoredVolvoAppCredentials
    }
    static func savePassword(_ password: String) throws { try KeychainStore.app.savePassword(password) }
    static func readPassword() throws -> String? { try KeychainStore.app.readPassword() }
    static func deletePassword() throws { try KeychainStore.app.deletePassword() }

    static func readVolvoSessionToken() throws -> String? { try KeychainStore.app.readVolvoSessionToken() }
    static func saveVolvoClientSecret(_ value: String) throws { try KeychainStore.app.saveVolvoClientSecret(value) }
    static func readVolvoClientSecret() throws -> String? { try KeychainStore.app.readVolvoClientSecret() }
    static func saveVolvoApiKey(_ value: String) throws { try KeychainStore.app.saveVolvoApiKey(value) }
    static func readVolvoApiKey() throws -> String? { try KeychainStore.app.readVolvoApiKey() }

    static var hasStoredPolestarDataPortalCredentials: Bool {
        KeychainStore.app.hasStoredPolestarDataPortalCredentials
    }
    static func savePolestarDataPortalCredentials(accountID: String? = nil, clientID: String, clientSecret: String) throws {
        try KeychainStore.app.savePolestarDataPortalCredentials(accountID: accountID, clientID: clientID, clientSecret: clientSecret)
    }
}
