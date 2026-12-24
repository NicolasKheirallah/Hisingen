import Foundation
import OSLog
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The single source of preference state for an application composition.
/// Storage intentionally uses the legacy keys so existing installations migrate in place.
@MainActor
final class PreferencesStore {
    /// Process-wide instance for call sites outside the view hierarchy (App Intents,
    /// service wiring) that previously constructed throwaway stores – each of which also
    /// opened its own Keychain handle set.
    static let shared = PreferencesStore()

    @Observable final class ThemeChanges {
        var revision = 0
    }

    let themeChanges = ThemeChanges()
    let d: UserDefaults
    let keychain: KeychainStore
    let logger = AppLog.logger("preferences")
    /// The per-brand account records built on this store's Keychain handle. Lazy so a store
    /// that only reads a preference does not migrate accounts, and so tests that inject a
    /// scoped Keychain get an isolated account store.
    lazy var accountStore = AccountStore(preferences: self, keychain: keychain, defaults: d)

    /// This session's changes made in Settings. On the store so closing the window keeps them.
    lazy var settingsHistory = SettingsChangeHistory(defaults: d)

    init(defaults: UserDefaults = .standard, keychain: KeychainStore = .app) {
        d = defaults
        self.keychain = keychain
    }
    var cachedEmail: String?
    /// One Keychain migration attempt per process. A failed attempt leaves the legacy value in
    /// UserDefaults, so without this flag every cache refill would retry the same failing write.
    var legacyEmailMigrationAttempted = false
    var cachedHasResumableSession: [VehicleBrand: Bool] = [:]
    /// The last decoded tab layout, with the stored bytes it came from. The panel reads the
    /// layout a dozen or more times per render; comparing bytes is cheaper than decoding and
    /// normalising them again, and any write to the key changes the bytes, so it self-invalidates.
    var tabCompositionMemo: (raw: Data, value: TabComposition)?

    func invalidateSessionCache() {
        cachedEmail = nil
        cachedHasResumableSession.removeAll()
    }

    /// Typed read of a property-list dictionary value. The cast is the contract: a stored
    /// value of another shape reads as absent, exactly as a `dictionary(forKey:) as?` cast
    /// at each old call site did.
    func map<T>(_ key: String) -> [String: T]? {
        d.dictionary(forKey: key) as? [String: T]
    }

    /// Whose fact a store holds, which is what decides the fleet-wide erases that may take it.
    enum Ownership {
        /// Reported by the vehicle, so a session that ends discards it: a snapshot, a command
        /// receipt, a charging baseline, the planner's notification dedupe stamp.
        case vehicleDerived
        /// Authored by the reader about the vehicle: a name, a colour, a mute, a hidden trip.
        /// These are the reader's, not the vehicle's, so ending a session must not take them –
        /// only the reader asking for that vehicle to be gone may.
        case readerAuthored
    }

    /// The legacy pre-SQLite snapshot mirror, keyed by VIN. In the table because every per-vehicle
    /// erase reaches it; named here as well because the location erase invalidates this store
    /// *alone* – a held snapshot still carries the coordinates just deleted, while a baseline, a
    /// receipt and everything the reader authored are untouched by a location change.
    static let snapshotMirrorKey = "cached_vehicle_snapshots_v1"

    /// Vehicles the reader signed out of a connected multi-vehicle account. They stay on the
    /// account, so their credentials remain valid; Hisingen hides them until the reader brings
    /// one back or signs the account in again.
    static let detachedVehiclesKey = "detached_vehicles_v1"

    /// Every `UserDefaults` store keyed by VIN, each with the ownership that decides which
    /// fleet-wide erase may take it and the removal that matches the shape its accessors write:
    /// a JSON `Codable` payload, a property-list dictionary, or – for the mute list – a
    /// property-list array of VINs. One table, so the per-vehicle erase, both fleet-wide erases
    /// and the reader-facing accessors cannot drift apart.
    static let perVehicleStores: [(
        key: String, ownership: Ownership, remove: @Sendable (UserDefaults, String, String) -> Void
    )] = [
        (snapshotMirrorKey, .vehicleDerived, removeSnapshotMirrorEntry),
        (detachedVehiclesKey, .vehicleDerived, { d, key, vin in
            removeJSONEntry(DetachedVehicle.self, key: key, vin: vin, from: d)
        }),
        ("command_receipts_v1", .vehicleDerived, { d, key, vin in
            removeJSONEntry(StoredCommandReceipts.self, key: key, vin: vin, from: d)
        }),
        ("charging_baselines_v1", .vehicleDerived, { d, key, vin in
            removeJSONEntry(ChargingBaseline.self, key: key, vin: vin, from: d)
        }),
        ("polestar_vehicle_nicknames_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_notified_window_ends_v2", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_windows_v1", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_window_executors_v1", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_executors_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_handovers_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_unconfirmed_stops_v1", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_limit_overrides_v1", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_car_timers_v1", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("planner_last_start_v1", .vehicleDerived, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("history_selected_session_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("history_hidden_trips_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("vehicle_in_service_dates_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("vehicle_specification_overrides_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("dismissed_software_events_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("vehicle_log_filters_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("vehicle_log_settings_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("vehicle_now_controls_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        (vehicleAutomationPausesKey, .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("vehicle_themes_v1", .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        }),
        ("muted_vehicle_vins_v1", .readerAuthored, { d, key, vin in
            removeListEntry(key, vin: vin, from: d)
        }),
        // Goes with the mute above: without it a Focus could never take its mute back.
        (focusMuteKey, .readerAuthored, { d, key, vin in
            removeDictionaryEntry(key, vin: vin, from: d)
        })
    ]

    func boolDefaultTrue(_ key: String) -> Bool { d.object(forKey: key) == nil || d.bool(forKey: key) }

    static let tabCompositionKey = "tab_composition_v1"
    static let unreadableTabCompositionKey = unreadableCopyKey(for: tabCompositionKey)

    /// Where the bytes of a setting that failed to decode are kept.
    static func unreadableCopyKey(for key: String) -> String { key + "_unreadable" }

    /// Decodes a JSON setting. When the stored bytes cannot be read, the caller falls back to an
    /// empty or shipped value and the reader's next edit replaces them, so the first unreadable
    /// bytes are kept under a second key where they stay recoverable.
    func decodedSetting<Value: Decodable>(_ type: Value.Type, forKey key: String) -> Value? {
        guard let data = d.data(forKey: key) else { return nil }
        if let decoded = try? JSONDecoder().decode(type, from: data) { return decoded }
        let copyKey = Self.unreadableCopyKey(for: key)
        if d.data(forKey: copyKey) == nil { d.set(data, forKey: copyKey) }
        return nil
    }

    /// Bundle identifiers the app shipped with before `CFBundleIdentifier` was collapsed to
    /// `io.kheirallah.hisingen`. Each was a distinct `UserDefaults` domain.
    static let legacyDefaultsDomains = ["io.kheirallah.hisingen-cc97f41c-af39-4eb1-a7e6-0014f6e1c80f"]

}

private struct PreferencesStoreKey: EnvironmentKey {
    static let defaultValue: PreferencesStore? = nil
}

@MainActor
extension EnvironmentValues {
    var preferencesStore: PreferencesStore {
        get { self[PreferencesStoreKey.self] ?? PreferencesStore() }
        set { self[PreferencesStoreKey.self] = newValue }
    }
}
