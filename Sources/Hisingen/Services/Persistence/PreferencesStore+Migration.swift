import Foundation
import OSLog
import SwiftUI

extension PreferencesStore {
    func migrateLegacyPassword() { guard let legacy = d.string(forKey: "polestar_password"), !legacy.isEmpty else { return }; do { if try keychain.readPassword() == nil { try keychain.savePassword(legacy) }; d.removeObject(forKey: "polestar_password") } catch { logger.error("Legacy Polestar password migration to Keychain failed: \(DiagnosticRedaction.describe(error), privacy: .public)") } }

    /// Earlier versions kept the Polestar portal's access token in the Keychain and nothing has read
    /// it since. Removed once, off the main thread; a failed deletion is tried again next launch.
    @discardableResult
    func removeUnusedPortalToken() -> Task<Void, Never>? {
        let key = "removed_unused_portal_token_v1"
        guard !d.bool(forKey: key) else { return nil }
        let keychain = keychain
        return Task {
            let removed = await Task.detached(priority: .utility) {
                (try? keychain.deletePolestarDataPortalToken()) != nil
            }.value
            if removed { d.set(true, forKey: key) }
        }
    }

    /// One-time carry-over of stored preferences from a previous bundle identifier.
    /// `UserDefaults.standard` is keyed on `CFBundleIdentifier`, so without this the feature
    /// selection, per-VIN nickname and theme maps, unit choices and notification tuning would
    /// all silently reset on the update that changes the identifier. Keychain credentials and
    /// the SQLite database live outside the defaults domain and are unaffected regardless.
    /// Existing keys are never overwritten, so running this after real use is a no-op.
    func migrateLegacyDefaults(domains: [String] = PreferencesStore.legacyDefaultsDomains) {
        let flagKey = "defaults_domain_migrated_v1"
        guard !d.bool(forKey: flagKey) else { return }
        for domain in domains where domain != Bundle.main.bundleIdentifier {
            guard let legacy = d.persistentDomain(forName: domain), !legacy.isEmpty else { continue }
            var carried = 0
            for (key, value) in legacy where d.object(forKey: key) == nil {
                d.set(value, forKey: key)
                carried += 1
            }
            if carried > 0 {
                logger.notice("Carried \(carried, privacy: .public) preference key(s) forward from \(domain, privacy: .public)")
            }
        }
        d.set(true, forKey: flagKey)
    }

    static let renamedThemeIdentifiers = [
        "swedishGold": "charcoalGold",
        "cyanRacing": "circuitBlue"
    ]
    /// Launch entry point. A settings import still calls `migrateRenamedThemeIdentifiers()` itself,
    /// because an old export can carry the previous names after this flag is set.
    func migrateRenamedThemeIdentifiersOnce() {
        let flagKey = "theme_identifiers_renamed_v1"
        guard !d.bool(forKey: flagKey) else { return }
        migrateRenamedThemeIdentifiers()
        d.set(true, forKey: flagKey)
    }

    func migrateRenamedThemeIdentifiers() {
        let renames = Self.renamedThemeIdentifiers
        for key in d.dictionaryRepresentation().keys where key == "app_theme" || key.hasPrefix("theme_for_") {
            if let stored = d.string(forKey: key), let renamed = renames[stored] {
                d.set(renamed, forKey: key)
            }
        }
        if let perVehicle = map("vehicle_themes_v1") as [String: String]?,
           perVehicle.values.contains(where: { renames[$0] != nil }) {
            d.set(perVehicle.mapValues { renames[$0] ?? $0 }, forKey: "vehicle_themes_v1")
        }
    }
}
