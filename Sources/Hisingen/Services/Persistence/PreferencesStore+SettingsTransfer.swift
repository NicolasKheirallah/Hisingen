import Foundation
import OSLog
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    enum SettingsTransferError: LocalizedError {
        case invalidArchive
        var errorDescription: String? { L10n.text("The selected file is not a valid Hisingen settings archive.") }
    }

    /// Settings transfer deliberately excludes account identifiers, vehicle identifiers,
    /// Keychain material, and session/cache state. The exported property list is suitable
    /// for moving presentation and alert preferences between Macs without leaking identity.
    private static func isTransferableSettingsKey(_ key: String) -> Bool {
        // Checked first: "driving" contains "vin", which the identity filter below rejects.
        if LogChart.storageKeys.contains(key) { return true }
        let folded = key.lowercased()
        let forbiddenFragments = ["email", "password", "secret", "api_key", "session", "token", "vin", "nickname"]
        guard !forbiddenFragments.contains(where: folded.contains) else { return false }
        let exact: Set<String> = [
            "charging_stat_order", "floating_charging_panel",
            "privacy_redaction_enabled", "statusbar_display_option", "panel_size",
            "content_density", textSizeKey, "custom_panel_size_enabled", "custom_panel_width",
            "custom_panel_height", "wide_card_layout", "panel_close_behavior",
            "car_render_angle", "vehicle_model_badge_position", "registration_badge_position",
            "now_readings_position", "now_first_reading", "now_quick_controls", "compact_now_summary", "now_limit_step", "custom_themes_v1",
            "charge_level_chart", "vehicle_label_format", "distance_unit", "temperature_unit", "pressure_unit",
            "fuel_volume_unit", "fuel_economy_unit", "energy_consumption_unit",
            "history_sample_retention_days", "interface_language", AppTimeFormat.storageKey, "tint_menu_bar_icon",
            "launch_at_login", "his_appearanceMode", "app_theme", "enabled_features_v2",
            "store_charging_history", "private_notification_details",
            "low_battery_threshold",
            "automatically_check_for_updates", "automatically_download_updates",
            "update_check_interval",
            "show_warning_badge", "grid_carbon_intensity_g_per_kwh", "tab_composition_v1", historyPageSizesKey
        ]
        return exact.contains(key)
            || ["notify_", "remote_", "night_", "electricity_", "theme_for_"].contains(where: key.hasPrefix)
    }

    private static func transferableFeatures(_ rawFeatures: [String]) -> [String] {
        rawFeatures.filter { AppFeature(rawValue: $0)?.isRemoteControl == false }
    }

    func exportSettingsPropertyList() throws -> Data {
        var values = d.dictionaryRepresentation().filter { Self.isTransferableSettingsKey($0.key) }
        if let rawFeatures = values["enabled_features_v2"] as? [String] {
            values["enabled_features_v2"] = Self.transferableFeatures(rawFeatures)
        }
        return try PropertyListSerialization.data(fromPropertyList: values, format: .xml, options: 0)
    }

    func importSettingsPropertyList(_ data: Data) throws {
        guard data.count <= 1_000_000,
              let archive = try PropertyListSerialization.propertyList(from: data, options: [], format: nil) as? [String: Any],
              archive.keys.allSatisfy(Self.isTransferableSettingsKey) else {
            throw SettingsTransferError.invalidArchive
        }
        for key in d.dictionaryRepresentation().keys where Self.isTransferableSettingsKey(key) {
            d.removeObject(forKey: key)
        }
        for (key, value) in archive {
            if key == "enabled_features_v2", let rawFeatures = value as? [String] {
                // Importing a convenience profile must not grant remote-command access.
                d.set(Self.transferableFeatures(rawFeatures), forKey: key)
            } else {
                d.set(value, forKey: key)
            }
        }
        // An archive exported before a theme was renamed still carries the old identifier.
        migrateRenamedThemeIdentifiers()
        CustomThemeStore.invalidate()
        themeChanges.revision &+= 1
    }

    func resetTransferableSettings() {
        for key in d.dictionaryRepresentation().keys where Self.isTransferableSettingsKey(key) {
            d.removeObject(forKey: key)
        }
        themeChanges.revision &+= 1
    }
}
