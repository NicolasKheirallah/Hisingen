import Foundation
import OSLog
import Security
@testable import HisingenDomain
@testable import HisingenSupport

/// One account Hisingen keeps for a brand. Secrets never live here: the record holds identity
/// and the non-secret preferences that belong to the account, while an exported credential
/// bundle sits in the Keychain under the account id.
struct StoredAccount: Codable, Identifiable, Equatable, Sendable {
    var id: String
    var brand: VehicleBrand
    var label: String
    var email: String
    var vin: String
    var knownVINs: [String]
    var connectionMode: String
    var dataPortalAccountID: String
    var dataPortalClientID: String
    var volvoClientID: String
    var volvoSessionIdentity: String
    var volvoRestrictedScopesEnabled: Bool
    var createdAt: Date
    /// The account that inherited the pre-multi-account Keychain slots when the store migrated.
    /// Its secrets are already in the active slots; no copy is read at migration time.
    var ownsLegacySlots: Bool
}

/// The credential values that move with an account. Exported only on an explicit switch or
/// account update, so launch and migration never touch a Keychain prompt.
private struct AccountCredentials: Codable {
    var email: String?
    var password: String?
    var polestarSession: String?
    var polestarCommandSession: String?
    var volvoClientSecret: String?
    var volvoAPIKey: String?
    var volvoSession: String?
    var portalAccountID: String?
    var portalClientID: String?
    var portalClientSecret: String?
}

/// Multiple accounts per brand, with the active account's credentials occupying the fixed
/// Keychain slots every provider already reads. Adding or switching accounts moves the exported
/// bundle; single-account installs keep their existing slots untouched and become account one.
///
/// The store owns the records and the switch sequence; it does not drive sign-in. The app calls
/// `commitActiveAccount()` after a successful sign-in so the account's identity and secrets are
/// captured for the next switch.
@MainActor
final class AccountStore {
    private let logger = AppLog.logger("accounts")
    private let preferences: PreferencesStore
    private let keychain: KeychainStore
    private let defaults: UserDefaults
    private(set) var accounts: [StoredAccount] = []
    /// True while a provider is still deleting the fixed slots it signed out of. A switch in that
    /// window would restore an account into slots that are about to be deleted.
    private(set) var isSigningOut = false

    private static let pendingDeletionKey = "pending_account_bundle_deletions_v1"
    static let accountsKey = "accounts_v1"
    /// Written before a switch starts moving secrets and removed once the target's credentials
    /// are in place. It holds the id of the account being switched to, so a launch can tell a
    /// switch that was cut short from an account that is simply signed out.
    static let switchMarkerKey = "account_switch_in_progress_v1"

    init(preferences: PreferencesStore, keychain: KeychainStore = .app,
         defaults: UserDefaults = .standard) {
        self.preferences = preferences
        self.keychain = keychain
        self.defaults = defaults
        loadOrMigrate()
        repairInterruptedSwitches()
        retryPendingBundleDeletions()
    }

    // MARK: - Reads

    func accounts(for brand: VehicleBrand) -> [StoredAccount] {
        accounts.filter { $0.brand == brand }
    }

    func account(id: String) -> StoredAccount? {
        accounts.first { $0.id == id }
    }

    func activeAccountID(for brand: VehicleBrand) -> String? {
        if let stored = defaults.string(forKey: activeKey(for: brand)),
           accounts.contains(where: { $0.id == stored && $0.brand == brand }) {
            return stored
        }
        let first = accounts(for: brand).first
        if let first { defaults.set(first.id, forKey: activeKey(for: brand)) }
        return first?.id
    }

    func activeAccount(for brand: VehicleBrand) -> StoredAccount? {
        activeAccountID(for: brand).flatMap(account(id:))
    }

    // MARK: - Adding and switching

    /// Captures the brand's current account, then makes a fresh empty account active so the
    /// existing sign-in form can fill it. The previous account keeps its record and secrets.
    @discardableResult
    func addAccount(brand: VehicleBrand, label: String) throws -> StoredAccount {
        guard !isSigningOut else { throw AccountStoreError.signOutInProgress }
        let previous = try captureActiveAccount(for: brand)
        let trimmed = label.trimmingCharacters(in: .whitespacesAndNewlines)
        let account = StoredAccount(
            id: UUID().uuidString,
            brand: brand,
            label: trimmed.isEmpty ? brand.displayName : trimmed,
            email: "",
            vin: "",
            knownVINs: [],
            connectionMode: PolestarConnectionMode.polestarID.rawValue,
            dataPortalAccountID: "",
            dataPortalClientID: "",
            volvoClientID: "",
            volvoSessionIdentity: VolvoIdentityProvider.legacy.rawValue,
            volvoRestrictedScopesEnabled: true,
            createdAt: Date(),
            ownsLegacySlots: false)
        do {
            try clearCredentials(for: brand)
        } catch {
            restoreAfterFailedChange(previous)
            throw error
        }
        accounts.append(account)
        defaults.set(account.id, forKey: activeKey(for: brand))
        preferences.activeBrand = brand
        apply(account)
        preferences.invalidateSessionCache()
        save()
        return account
    }

    /// Switches the active account. The current account's secrets are exported first; the
    /// target's bundle then replaces the fixed slots, so every existing provider path reads the
    /// newly selected account without knowing accounts exist. A switch that fails puts the
    /// previous account back, so one account's identity never runs on another's credentials.
    func switchTo(accountID: String) throws {
        guard !isSigningOut else { throw AccountStoreError.signOutInProgress }
        guard let target = account(id: accountID) else {
            throw AccountStoreError.unknownAccount
        }
        if activeAccountID(for: target.brand) == target.id {
            // The account already owns this brand's slots; only the active brand moves.
            preferences.activeBrand = target.brand
            apply(target)
            if defaults.string(forKey: Self.switchMarkerKey) == target.id {
                preferences.clearExplicitSignOut(for: target.brand)
            }
            try restoreIfSlotsAreEmpty(for: target)
            preferences.invalidateSessionCache()
            save()
            return
        }
        // The brand being switched may not be the active brand, so capture by the target's brand:
        // those are the slots about to be replaced.
        let previous = try captureActiveAccount(for: target.brand)
        do {
            try activate(target)
        } catch {
            if let previous { defaults.set(previous.id, forKey: activeKey(for: target.brand)) }
            restoreAfterFailedChange(previous)
            throw error
        }
        preferences.activeBrand = target.brand
        apply(target)
        preferences.invalidateSessionCache()
        save()
    }

    /// Called after an interactive sign-in (or a credential save) so the account's identity
    /// matches what was just written. `brand` is the one that signed in, which is not yet the
    /// active brand when a second brand is added.
    func commitActiveAccount(for brand: VehicleBrand) {
        guard let active = activeAccount(for: brand) else {
            // A fresh install signs in before any account record exists.
            let created = recordFromCurrentState(brand: brand, label: "")
            accounts.append(created)
            defaults.set(created.id, forKey: activeKey(for: brand))
            save()
            return
        }
        refreshRecord(of: active)
        if defaults.string(forKey: Self.switchMarkerKey) == active.id {
            defaults.removeObject(forKey: Self.switchMarkerKey)
        }
        // The slots hold the only current copy of an active account's secrets. A copy exported by
        // an earlier version or an earlier switch still holds tokens that have since rotated.
        discardBundle(of: active.id)
        save()
        preferences.invalidateSessionCache()
    }

    // MARK: - Removing and erasing

    /// Blocks account changes until `completeSignOut` runs.
    func beginSignOut() { isSigningOut = true }

    /// Finishes a sign-out once the provider has deleted its slots. Restoring the next account
    /// any earlier would hand its credentials to that deletion.
    /// Returns true when another account of the same brand took over the slots.
    @discardableResult
    func completeSignOut(removing accountID: String?) throws -> Bool {
        isSigningOut = false
        guard let accountID, let target = account(id: accountID) else { return false }
        try removeAccount(id: accountID)
        return activeAccount(for: target.brand) != nil
    }

    /// Removes one account. The active brand is left to the caller, which owns the live session;
    /// another brand's slots already hold that brand's current account.
    func removeAccount(id: String) throws {
        guard let target = account(id: id) else { return }
        let wasActive = activeAccountID(for: target.brand) == id
        discardBundle(of: id)
        if defaults.string(forKey: Self.switchMarkerKey) == id {
            defaults.removeObject(forKey: Self.switchMarkerKey)
        }
        accounts.removeAll { $0.id == id }
        guard wasActive else {
            save()
            return
        }
        defaults.removeObject(forKey: activeKey(for: target.brand))
        defer {
            save()
            preferences.invalidateSessionCache()
        }
        guard let replacement = accounts(for: target.brand).first else {
            if target.brand == .polestar { preferences.email = "" }
            clearBrandDefaults(target.brand)
            try clearCredentials(for: target.brand)
            return
        }
        let moved = Result { try activate(replacement) }
        apply(replacement)
        try moved.get()
    }

    /// Every refresh token this Mac holds, the inactive accounts' included. An unreadable item is
    /// skipped: this only serves revocation, which is best effort.
    func storedGrants() -> [StoredGrant] {
        let active = Self.grants(
            polestar: (try? keychain.readSessionToken()) ?? nil,
            command: (try? keychain.readCommandSessionToken()) ?? nil,
            volvo: (try? keychain.readVolvoSessionToken()) ?? nil,
            clientID: preferences.volvoClientID,
            secret: (try? keychain.readVolvoClientSecret()) ?? nil)
        return accounts.reduce(into: active) { all, account in
            for grant in exportedGrants(of: account.id) where !all.contains(grant) { all.append(grant) }
        }
    }

    /// The refresh tokens in an inactive account's bundle.
    func exportedGrants(of id: String) -> [StoredGrant] {
        guard let account = account(id: id),
              let data = (try? keychain.readAccountCredentialBundle(accountID: id)) ?? nil,
              let bundle = try? JSONDecoder().decode(AccountCredentials.self, from: data) else { return [] }
        return Self.grants(polestar: bundle.polestarSession, command: bundle.polestarCommandSession,
                           volvo: bundle.volvoSession, clientID: account.volvoClientID,
                           secret: bundle.volvoClientSecret)
    }

    private static func grants(polestar: String?, command: String?, volvo: String?,
                               clientID: String, secret: String?) -> [StoredGrant] {
        var grants: [StoredGrant] = []
        if let polestar, !polestar.isEmpty {
            grants.append(StoredGrant(client: .polestar(clientID: PolestarConfig.webClientID), token: polestar))
        }
        if let command, !command.isEmpty {
            grants.append(StoredGrant(client: .polestar(clientID: PolestarConfig.commandClientID), token: command))
        }
        let secret = secret ?? BuiltinVolvoSecrets.clientSecret
        if let volvo, !volvo.isEmpty, !clientID.isEmpty, !secret.isEmpty {
            grants.append(StoredGrant(client: .volvo(clientID: clientID, clientSecret: secret), token: volvo))
        }
        return grants
    }

    /// A blocked Keychain deletion needs the bundle ID on the next erase, even after relaunch.
    func removeAll() throws {
        var ids = Set(defaults.stringArray(forKey: Self.pendingDeletionKey) ?? [])
        ids.formUnion(accounts.map(\.id))
        var pending: [String] = []
        for id in ids {
            do { try keychain.deleteAccountCredentialBundle(accountID: id) }
            catch { pending.append(id) }
        }
        if pending.isEmpty {
            defaults.removeObject(forKey: Self.pendingDeletionKey)
        } else {
            defaults.set(pending, forKey: Self.pendingDeletionKey)
        }
        defaults.removeObject(forKey: "polestar_password")
        defaults.removeObject(forKey: "polestar_email")
        accounts = []
        for brand in VehicleBrand.allCases {
            preferences.setExplicitSignOut(for: brand)
            clearBrandDefaults(brand)
            defaults.removeObject(forKey: activeKey(for: brand))
        }
        defaults.removeObject(forKey: Self.accountsKey)
        defaults.removeObject(forKey: Self.switchMarkerKey)
        let cleared = keychain.eraseVehicleCredentials()
        preferences.invalidateSessionCache()
        guard cleared && pending.isEmpty else { throw CredentialEraseError() }
    }

    // MARK: - Migration

    private func loadOrMigrate() {
        if let data = defaults.data(forKey: Self.accountsKey),
           let decoded = try? JSONDecoder().decode([StoredAccount].self, from: data),
           !decoded.isEmpty {
            accounts = decoded
            return
        }
        accounts = []
        for brand in VehicleBrand.allCases where hasLegacyAccountData(for: brand) {
            let account = recordFromCurrentState(brand: brand, label: "")
            accounts.append(account)
            if preferences.activeBrand == brand || activeAccountID(for: brand) == nil {
                defaults.set(account.id, forKey: activeKey(for: brand))
            }
        }
        if !accounts.isEmpty {
            // The migrated account's credentials are already in the fixed slots; do not read
            // them here. The first switch away captures them into the account bundle.
            save()
        }
    }

    /// Presence-only evidence. No secret is read, so upgrading does not trigger a Keychain
    /// prompt and a signed-in installation keeps its session untouched.
    private func hasLegacyAccountData(for brand: VehicleBrand) -> Bool {
        switch brand {
        case .polestar:
            return !preferences.email.isEmpty
                || !preferences.vin(for: .polestar).isEmpty
                || !preferences.polestarDataPortalClientID.isEmpty
                || !preferences.polestarDataPortalAccountID.isEmpty
                || preferences.hasResumableSession(for: .polestar)
        case .volvo:
            // `preferences.volvoClientID` falls back to the built-in developer client. Only a
            // stored client id proves the reader configured an account.
            let storedClientID = defaults.string(forKey: "volvo_client_id") ?? ""
            return !preferences.vin(for: .volvo).isEmpty
                || !storedClientID.isEmpty
                || preferences.hasResumableSession(for: .volvo)
        }
    }

    // MARK: - Interrupted switches

    /// A switch moves secrets in several Keychain writes. If the app quits or a write fails after
    /// the old slots are cleared, the target account is active with empty slots, and its bundle
    /// still holds the credentials. Called at launch and when switching to the account that is
    /// already active.
    ///
    /// Only an account whose switch the marker shows as unfinished is restored. An account that
    /// lost its session some other way (a refused refresh, a sign-out) has a bundle that holds the
    /// same dead credentials, and putting them back would only repeat the failure. An account that
    /// has a resumable session already is left alone, so the common launch reads no secret at all.
    private func restoreIfSlotsAreEmpty(for account: StoredAccount) throws {
        guard defaults.string(forKey: Self.switchMarkerKey) == account.id,
              !preferences.hasResumableSession(for: account.brand),
              !preferences.hasExplicitSignOut(for: account.brand) else { return }
        try restoreCredentials(for: account)
        defaults.removeObject(forKey: Self.switchMarkerKey)
        preferences.invalidateSessionCache()
    }

    private func repairInterruptedSwitches() {
        for brand in VehicleBrand.allCases {
            guard let active = activeAccount(for: brand) else { continue }
            do {
                try restoreIfSlotsAreEmpty(for: active)
            } catch {
                logger.error("Restoring an interrupted account switch failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
            }
        }
    }

    // MARK: - Credential movement

    /// Moves `target`'s bundle into its brand's slots. On success the sign-out flag goes: it
    /// recorded a sign-out of the account that was active before, and it would keep this one from
    /// resuming. The bundle goes too, because the slots are now the only copy that stays current.
    private func activate(_ target: StoredAccount) throws {
        defaults.set(target.id, forKey: Self.switchMarkerKey)
        defaults.set(target.id, forKey: activeKey(for: target.brand))
        try restoreCredentials(for: target)
        defaults.removeObject(forKey: Self.switchMarkerKey)
        preferences.clearExplicitSignOut(for: target.brand)
        discardBundle(of: target.id)
    }

    /// Puts the captured account back after a change failed part-way. If that fails as well the
    /// marker stays, and the next launch repairs it from the bundle.
    private func restoreAfterFailedChange(_ previous: StoredAccount?) {
        guard let previous else {
            defaults.removeObject(forKey: Self.switchMarkerKey)
            return
        }
        defaults.set(previous.id, forKey: Self.switchMarkerKey)
        do {
            try putBackCredentials(of: previous)
            defaults.removeObject(forKey: Self.switchMarkerKey)
        } catch {
            logger.error("Restoring the previous account failed: \(String(describing: error), privacy: .private)")
        }
        preferences.invalidateSessionCache()
    }

    /// Deletes an exported bundle, or records it so the next launch or erase tries again.
    private func discardBundle(of id: String) {
        var pending = Set(defaults.stringArray(forKey: Self.pendingDeletionKey) ?? [])
        do {
            try keychain.deleteAccountCredentialBundle(accountID: id)
            pending.remove(id)
        } catch {
            pending.insert(id)
            logger.error("Deleting an account bundle failed: \(String(describing: error), privacy: .private)")
        }
        storePendingDeletions(pending)
    }

    private func storePendingDeletions(_ ids: Set<String>) {
        if ids.isEmpty {
            defaults.removeObject(forKey: Self.pendingDeletionKey)
        } else {
            defaults.set(ids.sorted(), forKey: Self.pendingDeletionKey)
        }
    }

    private func retryPendingBundleDeletions() {
        for id in defaults.stringArray(forKey: Self.pendingDeletionKey) ?? [] {
            discardBundle(of: id)
        }
    }

    /// Exports the account that occupies `brand`'s slots. A sign-in that never got a record is
    /// given one here, because the caller is about to clear those slots.
    private func captureActiveAccount(for brand: VehicleBrand) throws -> StoredAccount? {
        if activeAccount(for: brand) == nil, hasLegacyAccountData(for: brand) {
            let created = recordFromCurrentState(brand: brand, label: "")
            accounts.append(created)
            defaults.set(created.id, forKey: activeKey(for: brand))
        }
        guard let active = activeAccount(for: brand) else { return nil }
        refreshRecord(of: active)
        // After an interrupted switch the slots may be empty and the bundle is the good copy.
        if defaults.string(forKey: Self.switchMarkerKey) != active.id {
            try captureCredentials(into: active.id, brand: brand)
        }
        storePendingDeletions(Set(defaults.stringArray(forKey: Self.pendingDeletionKey) ?? [])
            .subtracting([active.id]))
        save()
        return account(id: active.id)
    }

    private func refreshRecord(of active: StoredAccount) {
        var updated = recordFromCurrentState(brand: active.brand, label: active.label)
        updated.id = active.id
        updated.createdAt = active.createdAt
        updated.ownsLegacySlots = active.ownsLegacySlots
        if let index = accounts.firstIndex(where: { $0.id == active.id }) {
            accounts[index] = updated
        }
    }

    private func captureCredentials(into accountID: String, brand: VehicleBrand) throws {
        var bundle = AccountCredentials()
        switch brand {
        case .polestar:
            bundle.email = try keychain.readEmail()
            bundle.password = try keychain.readPassword()
            bundle.polestarSession = try keychain.readSessionToken()
            bundle.polestarCommandSession = try keychain.readCommandSessionToken()
            do {
                bundle.portalAccountID = try keychain.readPolestarDataPortalAccountID()
                bundle.portalClientID = try keychain.readPolestarDataPortalClientID()
                bundle.portalClientSecret = try keychain.readPolestarDataPortalClientSecret()
            } catch KeychainError.status(errSecDecode) {
                logger.error("The portal credentials are unreadable and do not move with the account")
            }
        case .volvo:
            bundle.volvoClientSecret = try keychain.readVolvoClientSecret()
            bundle.volvoAPIKey = try keychain.readVolvoApiKey()
            bundle.volvoSession = try keychain.readVolvoSessionToken()
        }
        let data = try JSONEncoder().encode(bundle)
        try keychain.saveAccountCredentialBundle(data, accountID: accountID)
    }

    private func restoreCredentials(for account: StoredAccount) throws {
        guard let data = try keychain.readAccountCredentialBundle(accountID: account.id),
              let bundle = try? JSONDecoder().decode(AccountCredentials.self, from: data) else {
            // No usable bundle: the slots must not keep the previous account's secrets under this
            // account's name, so the account starts signed out.
            try clearCredentials(for: account.brand)
            return
        }
        try clearCredentials(for: account.brand)
        try write(bundle, brand: account.brand)
    }

    /// Restores the account a failed change interrupted. The Keychain may still refuse the very
    /// deletion that failed, so this overwrites instead of insisting on empty slots. Only an item
    /// the account never had must go, because it belongs to the other account.
    private func putBackCredentials(of account: StoredAccount) throws {
        guard let data = try keychain.readAccountCredentialBundle(accountID: account.id),
              let bundle = try? JSONDecoder().decode(AccountCredentials.self, from: data) else {
            throw AccountStoreError.unknownAccount
        }
        try? clearCredentials(for: account.brand)
        try write(bundle, brand: account.brand)
        func removeIfAbsent(_ value: String?, _ delete: () throws -> Void) throws {
            if value?.isEmpty ?? true { try delete() }
        }
        switch account.brand {
        case .polestar:
            try removeIfAbsent(bundle.email, keychain.deleteEmail)
            try removeIfAbsent(bundle.password, keychain.deletePassword)
            try removeIfAbsent(bundle.polestarSession, keychain.deleteSessionToken)
            try removeIfAbsent(bundle.polestarCommandSession, keychain.deleteCommandSessionToken)
            try removeIfAbsent(bundle.portalClientID, keychain.deletePolestarDataPortalCredentials)
        case .volvo:
            try removeIfAbsent(bundle.volvoClientSecret, keychain.deleteVolvoClientSecret)
            try removeIfAbsent(bundle.volvoAPIKey, keychain.deleteVolvoApiKey)
            try removeIfAbsent(bundle.volvoSession, keychain.deleteVolvoSessionToken)
        }
    }

    private func write(_ bundle: AccountCredentials, brand: VehicleBrand) throws {
        switch brand {
        case .polestar:
            try save(bundle.email, using: keychain.saveEmail)
            try save(bundle.password, using: keychain.savePassword)
            try save(bundle.polestarSession, using: keychain.saveSessionToken)
            try save(bundle.polestarCommandSession, using: keychain.saveCommandSessionToken)
            if let id = bundle.portalClientID, !id.isEmpty {
                try keychain.savePolestarDataPortalCredentials(
                    accountID: bundle.portalAccountID,
                    clientID: id,
                    clientSecret: bundle.portalClientSecret ?? "")
            }
        case .volvo:
            try save(bundle.volvoClientSecret, using: keychain.saveVolvoClientSecret)
            try save(bundle.volvoAPIKey, using: keychain.saveVolvoApiKey)
            try save(bundle.volvoSession, using: keychain.saveVolvoSessionToken)
        }
    }

    /// Empties a brand's slots. Every item is attempted; the first failure is reported, because a
    /// secret left behind would be used under the next account's name.
    private func clearCredentials(for brand: VehicleBrand) throws {
        let deletions: [() throws -> Void] = switch brand {
        case .polestar:
            [keychain.deleteEmail, keychain.deletePassword, keychain.deleteSessionToken,
             keychain.deleteCommandSessionToken, keychain.deletePolestarDataPortalCredentials,
             keychain.deletePolestarDataPortalToken]
        case .volvo:
            [keychain.deleteVolvoSessionToken, keychain.deleteVolvoClientSecret, keychain.deleteVolvoApiKey]
        }
        var firstError: Error?
        for delete in deletions {
            do { try delete() } catch { firstError = firstError ?? error }
        }
        if let firstError { throw firstError }
    }

    private func save(_ value: String?, using write: (String) throws -> Void) throws {
        guard let value, !value.isEmpty else { return }
        try write(value)
    }

    // MARK: - Records

    private func recordFromCurrentState(brand: VehicleBrand, label: String) -> StoredAccount {
        let vin = preferences.vin(for: brand)
        return StoredAccount(
            id: UUID().uuidString,
            brand: brand,
            label: resolvedLabel(brand: brand, fallback: label),
            email: brand == .polestar ? preferences.email : "",
            vin: vin,
            knownVINs: preferences.knownVINs(for: brand),
            connectionMode: preferences.polestarConnectionMode.rawValue,
            dataPortalAccountID: preferences.polestarDataPortalAccountID,
            dataPortalClientID: preferences.polestarDataPortalClientID,
            volvoClientID: preferences.volvoClientID,
            volvoSessionIdentity: preferences.volvoSessionIdentity.rawValue,
            volvoRestrictedScopesEnabled: preferences.volvoRestrictedScopesEnabled,
            createdAt: Date(),
            ownsLegacySlots: true)
    }

    private func resolvedLabel(brand: VehicleBrand, fallback: String) -> String {
        let email = brand == .polestar ? preferences.email : ""
        if !email.isEmpty { return email }
        let vin = preferences.vin(for: brand)
        if !vin.isEmpty {
            let nickname = preferences.vehicleNickname(for: vin)
            if !nickname.isEmpty { return nickname }
            return vin
        }
        let trimmed = fallback.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? brand.displayName : trimmed
    }

    private func apply(_ account: StoredAccount) {
        switch account.brand {
        case .polestar:
            preferences.email = account.email
            preferences.polestarConnectionMode = PolestarConnectionMode(
                rawValue: account.connectionMode) ?? .polestarID
            preferences.polestarDataPortalAccountID = account.dataPortalAccountID
            preferences.polestarDataPortalClientID = account.dataPortalClientID
        case .volvo:
            preferences.volvoClientID = account.volvoClientID
            preferences.volvoSessionIdentity = VolvoIdentityProvider(
                rawValue: account.volvoSessionIdentity) ?? .legacy
            preferences.volvoRestrictedScopesEnabled = account.volvoRestrictedScopesEnabled
        }
        preferences.clearKnownVINs(for: account.brand)
        preferences.rememberKnownVINs(account.knownVINs, for: account.brand)
        preferences.setVin(account.vin, for: account.brand)
    }

    private func clearBrandDefaults(_ brand: VehicleBrand) {
        preferences.setVin("", for: brand)
        preferences.clearKnownVINs(for: brand)
        preferences.clearDetachedVehicles(for: brand)
        if brand == .polestar {
            preferences.polestarDataPortalAccountID = ""
            preferences.polestarDataPortalClientID = ""
        } else {
            preferences.volvoClientID = ""
        }
        preferences.invalidateSessionCache()
    }

    // MARK: - Persistence

    private func activeKey(for brand: VehicleBrand) -> String {
        PreferencesStore.activeAccountKey(for: brand)
    }

    private func save() {
        guard let data = try? JSONEncoder().encode(accounts) else { return }
        defaults.set(data, forKey: Self.accountsKey)
    }
}

struct CredentialEraseError: LocalizedError {
    var errorDescription: String? {
        L10n.text("Couldn't remove credentials from the Keychain. Please try again.")
    }
}

enum AccountStoreError: Error, Equatable {
    case unknownAccount
    case signOutInProgress
}
