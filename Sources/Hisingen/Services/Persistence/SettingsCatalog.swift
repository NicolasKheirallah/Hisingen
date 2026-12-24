import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Every stored setting Settings can change, with the name a reader knows it by, the page it is
/// on and the value it has when nobody touched it. Undo, "changed from default", section reset,
/// export and the import preview all read this one table.
///
/// A setting absent from here still works; it cannot be undone, reset or exported. The switch that
/// asks for Touch ID before remote commands is absent on purpose: undoing it would turn the
/// protection off without the check that guards it.
@MainActor
enum SettingsCatalog {
    enum Travel {
        /// Goes into a settings file.
        case yes
        /// Stays on this Mac: it names a car or a charger, needs something else set up here, or
        /// consents to something acting on its own.
        case no
    }

    struct Item {
        let key: String
        /// The English localization key of the control's label.
        let label: String
        let page: SettingsDestination
        /// The property-list value an untouched install behaves as if it had. Nil when the value
        /// depends on the Mac or the other settings, so only an unset key counts as default.
        let fallback: Any?
        let travel: Travel
        var title: String { L10n.text(label) }
    }

    private static func item(_ key: String, _ label: String, _ page: SettingsDestination,
                             _ fallback: Any? = nil, travel: Travel = .yes) -> Item {
        Item(key: key, label: label, page: page, fallback: fallback, travel: travel)
    }

    static let featuresKey = "enabled_features_v2"

    /// Things the reader made rather than chose. An import adds to them, and no reset removes them.
    static let ownWork: Set<String> = [CustomThemeStore.key, PreferencesStore.layoutsKey]

    /// What the reader typed about each car, which no reset removes.
    static let carDetails: Set<String> = [
        "polestar_vehicle_nicknames_v1", "garage_vehicle_order_v1", "vehicle_in_service_dates_v1",
        "vehicle_specification_overrides_v1"
    ]

    static let items: [Item] = [
        // Appearance
        item("his_appearanceMode", "Mode", .appearance, AppearanceMode.system.rawValue),
        item("theme_for_polestar", "Theme", .appearance),
        item("theme_for_volvo", "Theme", .appearance),
        item(CustomThemeStore.key, "Your Themes", .appearance),
        item(PreferencesStore.textSizeKey, "Text size", .textSize, TextSize.standard.rawValue),
        item("content_density", "Content density", .textSize, ContentDensity.standard.rawValue),
        item("car_render_angle", "Vehicle Perspective", .vehicleAppearance, CarRenderAngle.frontThreeQuarter.rawValue),
        item("now_readings_position", "Position relative to car", .vehicleAppearance, NowReadingsPosition.below.rawValue),
        item("now_first_reading", "First reading", .vehicleAppearance, NowFirstReading.battery.rawValue),
        item("vehicle_model_badge_position", "Model badge position", .vehicleAppearance, VehicleModelBadgePosition.inlineHeader.rawValue),
        item("registration_badge_position", "License plate position", .vehicleAppearance, RegistrationNumberBadgePosition.belowGreeting.rawValue),
        item("vehicle_label_format", "Vehicle display name", .vehicleAppearance, VehicleLabelFormat.modelAndYear.rawValue),

        // Menu bar and panel
        item("statusbar_display_option", "Menu bar display", .menuBar, MenuBarStyle.battery.rawValue),
        item("menu_bar_items_idle", "While parked", .menuBar, MenuBarLayout().idle.map(\.rawValue)),
        item("menu_bar_items_charging", "While charging", .menuBar, MenuBarLayout().charging.map(\.rawValue)),
        item("menu_bar_shows_lock", "Show the lock", .menuBar, false),
        item("tint_menu_bar_icon", "Color the menu bar icon", .menuBar, true),
        item("panel_close_behavior", "Panel auto-close", .panel, PanelCloseBehavior.keepOpen.rawValue),
        item("floating_charging_panel", "Floating Charging Panel", .panel, false),
        item("panel_size", "Panel size", .panel, PanelSize.standard.rawValue),
        item("custom_panel_size_enabled", "Panel size", .panel, false),
        item("custom_panel_width", "Panel width", .panel),
        item("custom_panel_height", "Panel height", .panel),

        // Tabs and cards
        item(PreferencesStore.tabCompositionKey, "Tabs & Cards", .tabLayout),
        item("simple_mode_v1", "Mode", .tabLayout, false),
        item(PreferencesStore.hiddenCardSectionsKey, "Show in card", .tabLayout),
        item("wide_card_layout", "Card Layout", .tabLayout, WideCardLayout.fullWidth.rawValue),
        item(PreferencesStore.historyPageSizesKey, "Rows per page", .tabLayout),
        item(PreferencesStore.layoutsKey, "Saved layouts", .tabLayout),
        item("compact_now_summary", "Compact summary", .nowControls, false),
        item("now_quick_controls", "Controls on Now", .nowControls, NowQuickControl.defaults.map(\.rawValue).joined(separator: ",")),
        item("now_limit_step", "Limit step", .nowControls, LimitStep.five.rawValue),
        item("vehicle_now_controls_v1", "Customize controls for this vehicle", .nowControls, travel: .no),
        item("charging_stat_order", "Charging Card Rows", .chargingLayout),
        item("charge_level_chart", "Charge level chart", .chargingLayout, ChargeLevelChartStyle.automatic.rawValue),

        // General
        item("interface_language", "Language", .general, InterfaceLanguage.system.rawValue),
        item(AppTimeFormat.storageKey, "Time Format", .general, AppTimeFormat.twentyFourHour.rawValue),
        item("distance_unit", "Distance unit", .general, DistanceUnit.kilometers.rawValue),
        item("temperature_unit", "Temperature unit", .general),
        item("pressure_unit", "Tyre pressure unit", .general),
        item("fuel_volume_unit", "Fuel volume unit", .general, FuelVolumeUnit.liters.rawValue),
        item("fuel_economy_unit", "Fuel economy unit", .general, FuelEconomyUnit.litersPer100Km.rawValue),
        item("energy_consumption_unit", "Electric consumption unit", .general),
        item("launch_at_login", "Launch at login", .startup, false),
        item("show_dock_icon", "Dock icon", .startup, false),
        item("show_warning_badge", "Warning badge", .startup, false),
        item("global_hotkeys_v1", "Keyboard Shortcuts", .shortcuts),

        // Vehicles
        item("vehicle_themes_v1", "Theme", .garage, travel: .no),
        item("polestar_vehicle_nicknames_v1", "Nickname", .garage, travel: .no),
        item("garage_vehicle_order_v1", "Vehicle order", .garage, travel: .no),
        item("muted_vehicle_vins_v1", "Mute alerts", .garage, travel: .no),
        item("vehicle_in_service_dates_v1", "Warranty in-service date", .vehicleReferences, travel: .no),
        item("vehicle_specification_overrides_v1", "Vehicle References", .vehicleReferences, travel: .no),
        item(featuresKey, "Vehicle Data", .vehicleData),

        // Electricity
        item("electricity_market_country", "Country", .electricity),
        item("electricity_rate_mode", "Rate", .electricity, ElectricityRateMode.fixed.rawValue),
        item("electricity_provider", "Provider", .electricity, ElectricityProvider.other.rawValue),
        item("electricity_price_zone", "Price Zone", .electricity),
        item("electricity_price_contract", "Contract", .electricity, ElectricityPriceContract.quarterHour.rawValue),
        item("electricity_price_per_kwh", "Price per kWh", .electricity, 2.0),
        item("electricity_currency_symbol", "Currency symbol", .electricity),
        item("electricity_markup_ore_per_kwh", "Provider markup", .electricity, 0.0),
        item("electricity_other_charges_ore_per_kwh", "Tax and grid fee", .electricity, 0.0),
        item("electricity_includes_vat", "Add 25% VAT", .electricity, true),
        item("electricity_charger_power_kw", "Charging Power", .electricity, 7.4),
        item("night_tariff_enabled", "Night tariff", .electricity, false),
        item("night_electricity_price_per_kwh", "Night rate", .electricity),
        item("night_tariff_start_hour", "Night hours", .electricity, 22),
        item("night_tariff_end_hour", "Night hours", .electricity, 6),
        item("grid_carbon_intensity_g_per_kwh", "Grid Carbon Intensity", .electricity),
        item(PreferencesStore.chargingOverstayRulesKey, "Idle and Overstay Fees", .electricity, travel: .no),
        item("european_spot_zone", "Price Zone", .electricity),
        item("demand_peak_rule", "Demand rule", .gridTariff, MonthlyDemandPeaks.Rule.distinctDays.rawValue),
        item("demand_plan_cap_kw", "Estimated household cap", .gridTariff, 0.0),
        item("solar_array_kwp", "Array size", .plannerSettings, 0.0, travel: .no),
        item("solar_array_tilt_degrees", "Panel tilt", .plannerSettings, 35.0, travel: .no),
        item("solar_array_azimuth_degrees", "Panel direction", .plannerSettings, 0.0, travel: .no),
        item("planner_ready_by_minute", "Ready By", .plannerSettings),
        item("planner_ready_by_weekdays", "Ready By", .plannerSettings),
        item("planner_cap_is_strict", "When the Cap and Ready By Conflict", .plannerSettings, false),
        item("planner_negative_price_target", "Below-zero Prices", .plannerSettings, 0),
        item("planner_finish_late_when_cold", "Cold Mornings", .plannerSettings, false),
        item("notify_planner_last_start", "Last Start Warning", .plannerSettings, true),
        item("planner_minimum_percentage", "Minimum charge", .plannerSettings, 0),
        item("planner_splits_windows", "Split Charging", .plannerSettings, false),

        // Automations
        item(PreferencesStore.scheduledCommandsKey, "Scheduled Actions", .automation),
        item(PreferencesStore.locationTriggersKey, "Arrival & Departure", .automation),
        item(PreferencesStore.conditionTriggersKey, "Battery, Cable & Price", .automation),
        item(PreferencesStore.commandRoutinesKey, "Routines", .automation),
        item(PreferencesStore.ruleEffectsKey, "Action", .automation, travel: .no),
        item("calendar_preconditioning_enabled_v1", "Start climate before calendar events", .automation, false, travel: .no),
        item("calendar_preconditioning_lead_minutes_v1", "Lead Time", .automation),
        item("calendar_preconditioning_target_vin_v1", "Vehicle", .automation, travel: .no),
        item("calendar_preconditioning_calendar_ids_v1", "Selected calendars", .automation, travel: .no),
        item("planner_auto_start_enabled", "Auto-Start Charging in the Window", .automation, false, travel: .no),
        item("planner_keep_awake_enabled", "Keep the Mac Awake for the Window", .automation, false, travel: .no),
        item("recurring_report_enabled", "Show a banner when the period ends", .automation, false),
        item("recurring_report_folder", "Also save each report as a file.", .automation, travel: .no),
        item(PreferencesStore.recurringReportCadenceKey, "Report period", .automation, ReportCadence.monthly.rawValue),
        item("mileage_rate_per_km", "Mileage rate", .automation),

        // Notifications
        item("notify_charging_started", "Charging Started", .notifications, true),
        item("notify_charging_complete", "Charging Complete", .notifications, true),
        item("notify_charging_problem", "Charging interrupted", .notifications, true),
        item("notify_low_battery", "Low Battery Warning", .notifications, true),
        item("low_battery_threshold", "Low battery level", .notifications, 20),
        item("notify_slow_charging", "Unusually Slow Charging", .notifications, true),
        item("notify_slow_charging_watts", "Slow below", .notifications, 2_000),
        item("notify_slow_charging_minutes", "Slow for", .notifications, 15),
        item("notify_plugin_reminder", "Plug-in reminder", .notifications, true),
        item("notify_plugin_threshold", "Plug-in battery threshold", .notifications, 40),
        item(ReminderWriter.pluginAutomationDefaultsKey, "Also Add to Reminders", .notifications, false, travel: .no),
        item("notify_charger_connection", "Charging cable", .notifications, true),
        item("notify_vehicle_warnings", "Vehicle warnings & alarm", .notifications, true),
        item("notify_openings_left_open", "Open Door or Window", .notifications, true),
        item("notify_openings_delay_minutes", "Open-alert delay", .notifications, 15),
        item("notify_evening_unlocked", "Evening Unlocked Reminder", .notifications, true),
        item("notify_evening_unlocked_hour", "Evening reminder starts", .notifications, 21),
        item("notify_rain_with_windows", "Rain Alert (Windows Open)", .notifications, true),
        item("notify_climate_changes", "Climate start & stop", .notifications, true),
        item("notify_software_updates", "Software updates", .notifications, true),
        item("notify_service_due", "Service Due Soon", .notifications, true),
        item("notify_service_due_days", "Days before service", .notifications, 30),
        item("notify_service_due_km", "Distance before service", .notifications, 1_000),
        item("notify_usage_convenience", "Left in convenience mode", .notifications, false),
        item("notify_usage_convenience_minutes", "Convenience mode for", .notifications, 30),
        item("notify_stale_telemetry", "Stale Vehicle Data", .notifications, true),
        item("notify_daily_summary", "Daily summary", .notifications, false),
        item("notify_daily_summary_hour", "Summary time", .notifications, 8),
        item("notify_delivery_v1", "Alert delivery", .notifications),
        item("notify_sounds", "Notification sounds", .notifications, true),
        item("private_notification_details", "Private Notification Banners", .notifications, true),
        item("notify_quiet_hours_enabled", "Quiet Hours", .notifications, false),
        item("notify_quiet_hours_start", "Quiet hours start time", .notifications, 22),
        item("notify_quiet_hours_start_minute", "Quiet hours start time", .notifications, 0),
        item("notify_quiet_hours_end", "Quiet hours end time", .notifications, 7),
        item("notify_quiet_hours_end_minute", "Quiet hours end time", .notifications, 0),
        item("notify_quiet_hours_days", "Quiet days", .notifications),
        item("phone_alerts_enabled", "Phone Alerts", .notifications, false, travel: .no),
        item("notify_planner_window_start", "Notify When the Cheap Window Opens", .plannerAlerts, true),
        item("planner_window_lead_minutes", "Lead Time", .plannerAlerts, 15),
        item("notify_planner_prices_published", "Notify When Tomorrow's Prices Arrive", .plannerAlerts, false),
        item("notify_price_threshold", "Price Threshold Alert", .plannerAlerts, false),
        item("notify_price_threshold_value", "Price level", .plannerAlerts, 0.0),
        item("notify_price_threshold_by_currency", "Price level", .plannerAlerts),
        item("notify_price_threshold_quiet_minutes", "Quiet period", .plannerAlerts, 60),

        // Privacy, data and updates
        item(PreferencesStore.privacyRedactionKey, "Screenshot privacy mode", .privacy, false),
        item("store_charging_history", "Charging Session History", .localData, false),
        item("persist_location_history", "Store precise location history", .localData, false, travel: .no),
        item("history_sample_retention_days", "Keep detailed readings for", .localData, 90),
        item("erase_history_on_sign_out", "Erase local history on sign out", .localData, false, travel: .no),
        item("automatically_check_for_updates", "Automatic updates", .updates, true),
        item("automatically_download_updates", "Automatic updates", .updates, false),
        item("update_check_interval", "Check frequency", .updates, UpdateCheckInterval.daily.rawValue)
    ]

    private static let byKey = Dictionary(items.map { ($0.key, $0) }, uniquingKeysWith: { first, _ in first })

    static func item(for key: String) -> Item? { byKey[key] }

    // MARK: Values

    static func snapshot(_ defaults: UserDefaults) -> [String: NSObject] {
        var values: [String: NSObject] = [:]
        for item in items {
            if let value = defaults.object(forKey: item.key) as? NSObject { values[item.key] = value }
        }
        return values
    }

    static func isDefault(_ value: NSObject?, for item: Item) -> Bool {
        guard let value else { return true }
        if let fallback = item.fallback as? NSObject { return value.isEqual(fallback) }
        // An emptied list is the same as one never written.
        if let list = value as? [Any] { return list.isEmpty }
        if let map = value as? [String: Any] { return map.isEmpty }
        if let data = value as? Data { return data == Data("[]".utf8) }
        return false
    }

    // MARK: Changed from default

    /// The settings in one section that differ from a new install, by name.
    static func changes(in section: SettingsSection, preferences: PreferencesStore) -> [Item] {
        items.filter { item in
            guard item.key != featuresKey, !ownWork.contains(item.key), !carDetails.contains(item.key),
                  item.page.section == section else { return false }
            return !isDefault(preferences.d.object(forKey: item.key) as? NSObject, for: item)
        }
    }

    static func featureChanges(in section: SettingsSection, preferences: PreferencesStore) -> [AppFeature] {
        let chosen = preferences.features
        return AppFeature.allCases.filter {
            SettingsDestination.owner(of: $0).section == section
                && chosen.contains($0) != FeatureSelection.default.contains($0)
        }
    }

    /// Names of the changed settings in a section, without repeats, in reading order.
    static func changedNames(in section: SettingsSection, preferences: PreferencesStore) -> [String] {
        var seen = Set<String>()
        let names = changes(in: section, preferences: preferences).map(\.title)
            + featureChanges(in: section, preferences: preferences).map(\.title)
        return names.filter { seen.insert($0).inserted }
    }

    static func reset(_ section: SettingsSection, preferences: PreferencesStore) {
        for item in changes(in: section, preferences: preferences) { preferences.d.removeObject(forKey: item.key) }
        let features = featureChanges(in: section, preferences: preferences)
        if !features.isEmpty {
            var updated = preferences.features
            for feature in features { updated.set(feature, enabled: FeatureSelection.default.contains(feature)) }
            preferences.features = updated
        }
        preferences.settingsWereReplaced()
    }

    // MARK: One choice inside a stored value

    /// The smallest thing that can be changed by itself. All data switches share one stored list and
    /// all alert deliveries one map, so a key alone would tie unrelated choices together.
    struct Part: Hashable {
        let key: String
        var member: String?
    }

    /// Equal as settings. Encoded values can hold the same content in another order.
    static func same(_ old: NSObject?, _ new: NSObject?) -> Bool {
        if old == new { return true }
        guard let old, let new, let first = decoded(old), let second = decoded(new) else { return false }
        return first == second
    }

    private static func decoded(_ value: NSObject) -> NSObject? {
        if let data = value as? Data {
            return (try? JSONSerialization.jsonObject(with: data, options: .fragmentsAllowed)) as? NSObject
        }
        guard let list = value as? [Data] else { return nil }
        let items = list.compactMap { decoded($0 as NSData) }
        return items.count == list.count ? items as NSArray : nil
    }

    private static func features(_ value: NSObject?) -> Set<String> {
        (value as? [String]).map(Set.init) ?? Set(FeatureSelection.default.enabled.map(\.rawValue))
    }

    /// The parts of one stored value that differ, with both sides.
    static func differences(in key: String, from old: NSObject?, to new: NSObject?) -> [Part: (old: NSObject?, new: NSObject?)] {
        if key == featuresKey {
            let before = features(old), after = features(new)
            return Dictionary(uniqueKeysWithValues: before.symmetricDifference(after).map {
                (Part(key: key, member: $0), (before.contains($0) as NSNumber, after.contains($0) as NSNumber))
            })
        }
        if old == nil || old is [String: NSObject], new == nil || new is [String: NSObject], old != nil || new != nil {
            let before = old as? [String: NSObject] ?? [:], after = new as? [String: NSObject] ?? [:]
            return Dictionary(uniqueKeysWithValues: Set(before.keys).union(after.keys).filter { !same(before[$0], after[$0]) }.map {
                (Part(key: key, member: $0), (before[$0], after[$0]))
            })
        }
        return same(old, new) ? [:] : [Part(key: key): (old, new)]
    }

    static func value(of part: Part, in defaults: UserDefaults) -> NSObject? {
        let stored = defaults.object(forKey: part.key) as? NSObject
        guard let member = part.member else { return stored }
        if part.key == featuresKey { return features(stored).contains(member) as NSNumber }
        return (stored as? [String: NSObject])?[member]
    }

    static func set(_ value: NSObject?, for part: Part, in defaults: UserDefaults) {
        guard let member = part.member else {
            if let value { defaults.set(value, forKey: part.key) } else { defaults.removeObject(forKey: part.key) }
            return
        }
        let stored = defaults.object(forKey: part.key) as? NSObject
        if part.key == featuresKey {
            var chosen = features(stored)
            if value as? Bool == true { chosen.insert(member) } else { chosen.remove(member) }
            defaults.set(chosen.sorted(), forKey: part.key)
        } else {
            var map = stored as? [String: NSObject] ?? [:]
            map[member] = value
            if map.isEmpty { defaults.removeObject(forKey: part.key) } else { defaults.set(map, forKey: part.key) }
        }
    }

    // MARK: Naming a change

    /// The parts in the reader's words, in reading order and without repeats.
    static func names(of parts: some Collection<Part>) -> [String] {
        var seen = Set<String>()
        let byKey = Dictionary(grouping: parts, by: \.key)
        return items.flatMap { item in (byKey[item.key] ?? []).map { name(of: $0, item: item) }.sorted() }
            .filter { seen.insert($0).inserted }
    }

    private static func name(of part: Part, item: Item) -> String {
        guard let member = part.member else { return item.title }
        if part.key == featuresKey { return AppFeature(rawValue: member)?.title ?? item.title }
        if part.key == PreferencesStore.deliveryKey, let kind = AlertKind(rawValue: member) {
            return L10n.format("Delivery for %@", kind.title)
        }
        return item.title
    }

    static func summary(of names: [String]) -> String {
        switch names.count {
        case 0: L10n.text("Settings")
        case 1...3: names.formatted(.list(type: .and).locale(L10n.displayLocale))
        default: L10n.format("%@ and %d more", names.prefix(2).joined(separator: ", "), names.count - 2)
        }
    }
}

extension PreferencesStore {
    /// After values were written behind the accessors' backs, so nothing keeps an old copy.
    func settingsWereReplaced() {
        CustomThemeStore.invalidate()
        themeChanges.revision &+= 1
    }
}
