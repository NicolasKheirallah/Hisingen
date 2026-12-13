using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Typed descriptors for the settings this slice writes. Each key is the source preference name
/// so a Windows edit is the value the rest of the port reads. Bounds mirror the Swift setters;
/// a value outside them is coerced to the documented default instead of reaching a client.
/// Credential and token values are never described here: they belong in the protected store.
/// </summary>
public static class SettingsPreferences
{
    public const string MasterNotificationsKey = "notify_master_enabled";
    public const string CustomThemesKey = "custom_themes_v1";
    public const string NicknamesKey = "polestar_vehicle_nicknames_v1";
    public const string VehicleThemesKey = "vehicle_themes_v1";
    public const string DetachedKey = "detached_vehicles_v1";
    public const string InServiceKey = "vehicle_in_service_dates_v1";
    public const string SpecificationKey = "vehicle_specification_overrides_v1";
    public const string OverstayKey = "electricity_overstay_rules_v1";
    public const string HomeAssistantAddressKey = "home_assistant_address";
    public const string EraseOnSignOutKey = RenamedSettings.EraseHistoryOnSignOutKey;
    public const string StoreChargingHistoryKey = "store_charging_history";
    public const string ShowWarningBadgeKey = "show_warning_badge";

    public static readonly PreferenceDescriptor<string> CustomThemes =
        Text(CustomThemesKey, "[]");

    public static readonly PreferenceDescriptor<string> Nicknames =
        new(NicknamesKey, "{}", value => string.IsNullOrWhiteSpace(value) ? "{}" : value,
            transferable: false, nonSecretIdentityKey: true);

    public static readonly PreferenceDescriptor<string> VehicleThemes =
        Text(VehicleThemesKey, "{}");

    public static readonly PreferenceDescriptor<bool> Detached =
        Bool(DetachedKey, false);

    public static readonly PreferenceDescriptor<double> InServiceDate =
        Number(InServiceKey, 0, 0, 4_102_444_800);

    public static readonly PreferenceDescriptor<string> Specification =
        Text(SpecificationKey, "{}");

    public static readonly PreferenceDescriptor<string> OverstayRules =
        Text(OverstayKey, "[]");

    public static readonly PreferenceDescriptor<string> HomeAssistantAddress =
        new(HomeAssistantAddressKey, string.Empty,
            value => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim(), transferable: false);

    // The marker is non-secret and transferable; the token itself never enters preferences.
    public static readonly PreferenceDescriptor<bool> HasGridCarbonKey =
        Bool("has_electricity_maps_key", false);

    public static readonly PreferenceDescriptor<bool> MasterNotifications =
        Bool(MasterNotificationsKey, true);

    public static readonly PreferenceDescriptor<bool> EraseOnSignOut =
        Bool(EraseOnSignOutKey, false, transferable: false);

    public static readonly PreferenceDescriptor<bool> StoreChargingHistory =
        PreferenceKeys.StoreChargingHistory;

    public static readonly PreferenceDescriptor<bool> PersistLocationHistory =
        PreferenceKeys.PersistLocationHistory;

    // Panel presentation. The imported source keys now have descriptors, so an archive value
    // is coerced on read instead of staying an inert string.
    public static readonly PreferenceDescriptor<bool> CustomPanelSizeEnabled =
        Bool("custom_panel_size_enabled", false, transferable: true);

    public static readonly PreferenceDescriptor<double> CustomPanelWidth =
        Number("custom_panel_width", 440, 320, 1_400, transferable: true);

    public static readonly PreferenceDescriptor<double> CustomPanelHeight =
        Number("custom_panel_height", 620, 280, 1_400, transferable: true);

    public static readonly PreferenceDescriptor<string> PanelCloseBehavior = new(
        "panel_close_behavior", "keep-open",
        value => value is "close-on-focus-loss" ? "close-on-focus-loss" : "keep-open", transferable: true);

    public static readonly PreferenceDescriptor<string> StatusbarDisplayOption = new(
        "statusbar_display_option", "battery",
        value => value is "battery-and-range" or "range" or "icon-only"
            ? value : "battery", transferable: true);

    public static readonly PreferenceDescriptor<bool> TintMenuBarIcon =
        Bool("tint_menu_bar_icon", true, transferable: true);

    /// <summary>Ambient pulse for remote-operation and charge-complete glyphs, plus charging.</summary>
    public static readonly PreferenceDescriptor<bool> TrayAnimations =
        Bool("tray_animations_enabled", true, transferable: true);

    public static readonly PreferenceDescriptor<string> VehicleModelBadgePosition = new(
        "vehicle_model_badge_position", "inline-header",
        value => value is "top-right-overlay" or "top-left-overlay" or "subheadline" or "hidden"
            ? value : "inline-header", transferable: true);

    public static readonly PreferenceDescriptor<string> RegistrationBadgePosition = new(
        "registration_badge_position", "below-greeting",
        value => value is "plate-pill" or "inline-header" or "top-right-overlay"
            or "top-left-overlay" or "hidden"
            ? value : "below-greeting", transferable: true);

    public static readonly PreferenceDescriptor<string> NowReadingsPosition = new(
        "now_readings_position", "below",
        value => value is "left" or "right" or "above" ? value : "below", transferable: true);

    public static readonly PreferenceDescriptor<string> NowFirstReading = new(
        "now_first_reading", "battery",
        value => value is "range" ? "range" : "battery", transferable: true);

    public static readonly PreferenceDescriptor<string> VehicleLabelFormat = new(
        "vehicle_label_format", "model-and-year",
        value => value is "registration" or "nickname" or "model-only"
            or "nickname-and-registration" or "registration-and-model"
            ? value : "model-and-year", transferable: true);

    public static readonly PreferenceDescriptor<string> HistoryPageSizes =
        Text("history_page_sizes", "{}");

    /// <summary>
    /// The imported presentation keys in one typed object. Presentation code takes this instead
    /// of re-reading raw strings, so a value from a macOS archive reaches the same fields a local
    /// change does.
    /// </summary>
    public sealed record PresentationPreferences(
        string PanelSize,
        string ContentDensity,
        bool CustomPanelSize,
        double CustomPanelWidth,
        double CustomPanelHeight,
        string PanelCloseBehavior,
        string StatusbarDisplay,
        bool TintMenuBarIcon,
        string ModelBadgePosition,
        string RegistrationBadgePosition,
        string ReadingsPosition,
        string FirstReading,
        string VehicleLabelFormat,
        string HistoryPageSizes);

    public static PresentationPreferences Presentation(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return new(
            preferences.Get(PreferenceKeys.PanelSize),
            preferences.Get(PreferenceKeys.ContentDensity),
            preferences.Get(CustomPanelSizeEnabled),
            preferences.Get(CustomPanelWidth),
            preferences.Get(CustomPanelHeight),
            preferences.Get(PanelCloseBehavior),
            preferences.Get(StatusbarDisplayOption),
            preferences.Get(TintMenuBarIcon),
            preferences.Get(VehicleModelBadgePosition),
            preferences.Get(RegistrationBadgePosition),
            preferences.Get(NowReadingsPosition),
            preferences.Get(NowFirstReading),
            preferences.Get(VehicleLabelFormat),
            preferences.Get(HistoryPageSizes));
    }

    /// <summary>One remote-command family the reader left enabled after granting consent.</summary>
    public static readonly PreferenceDescriptor<string[]> EnabledRemoteFeatures =
        PreferenceKeys.EnabledRemoteFeatures;

    public static readonly PreferenceDescriptor<bool> ShowWarningBadge =
        Bool(ShowWarningBadgeKey, false, transferable: true);

    public static readonly PreferenceDescriptor<string> MarketCountry =
        new("electricity_market_country", "sweden",
            value => value is "sweden" or "other" ? value : "sweden", transferable: true);

    public static readonly PreferenceDescriptor<string> PriceZone =
        new("electricity_price_zone", "SE3",
            value => value is "SE1" or "SE2" or "SE3" or "SE4" ? value : "SE3", transferable: true);

    /// <summary>The ENTSO-E bidding zone used when the market is outside Sweden. The token itself
    /// lives in protected storage; this key only names the zone.</summary>
    public static readonly PreferenceDescriptor<string> EuropeanSpotZone =
        new("european_spot_zone", string.Empty,
            value => EuropeanSpotZones.FromRaw(value)?.RawValue() ?? string.Empty, transferable: true);

    /// <summary>A non-secret marker so Settings can say whether a European token is stored.</summary>
    public static readonly PreferenceDescriptor<bool> HasEuropeanSpotKey =
        Bool("has_european_spot_key", false);

    public static readonly PreferenceDescriptor<string> RateMode =
        new("electricity_rate_mode", "fixed", value => value is "automatic" ? value : "fixed", true);

    public static readonly PreferenceDescriptor<string> ElectricityProvider =
        new("electricity_provider", "other", value => value is "tibber" ? value : "other", true);

    public static readonly PreferenceDescriptor<string> PriceContract =
        new("electricity_price_contract", "quarterHour",
            value => value is "hourly" ? value : "quarterHour", true);

    public static readonly PreferenceDescriptor<double> Markup =
        Number("electricity_markup_ore_per_kwh", 0, 0, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<double> OtherCharges =
        Number("electricity_other_charges_ore_per_kwh", 0, 0, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<bool> NightTariff =
        Bool("night_tariff_enabled", false, transferable: true);

    public static readonly PreferenceDescriptor<double> NightPrice =
        Number("night_electricity_price_per_kwh", 0, 0.01, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<int> NightStart =
        Whole("night_tariff_start_hour", 22, 0, 23, transferable: true);

    public static readonly PreferenceDescriptor<int> NightEnd =
        Whole("night_tariff_end_hour", 6, 0, 23, transferable: true);

    public static readonly PreferenceDescriptor<double> GridCarbon =
        Number("grid_carbon_intensity_g_per_kwh", 120, 1, 1_200, transferable: true);

    public static readonly PreferenceDescriptor<string> GridRegion = new(
        "grid_tariff_region", "sweden",
        value => value is "sweden" or "norway" or "denmark" or "germany" or "netherlands"
            ? value : "sweden", transferable: true);

    public static readonly PreferenceDescriptor<string> GridKind = new(
        "grid_tariff_kind", "none",
        value => value is "flat" or "vattenfallSingle" or "vattenfallTime" or "elvia"
            or "ellevio" or "radius" or "germanStandard" or "liander" or "custom"
            ? value : "none", transferable: true);

    public static readonly PreferenceDescriptor<double> GridPeakRate =
        Number("grid_tariff_peak_ore_per_kwh", 0, 0, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<double> GridOffPeakRate =
        Number("grid_tariff_offpeak_ore_per_kwh", 0, 0, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<int> GridHighLoadStart =
        Whole("grid_tariff_high_load_start", 6, 0, 23, transferable: true);

    public static readonly PreferenceDescriptor<int> GridHighLoadEnd =
        Whole("grid_tariff_high_load_end", 22, 0, 23, transferable: true);

    public static readonly PreferenceDescriptor<int> GridFuse =
        Whole("grid_tariff_fuse", 25, 1, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<double> GridFixedFee =
        Number("grid_tariff_fixed_fee", 0, 0, 100_000, transferable: true);

    /// <summary>A monthly capacity fee ("effektavgift") beside the per-kWh transfer fee. A zero
    /// rate means the reader did not add one; the other fields are then kept for later.</summary>
    public static readonly PreferenceDescriptor<double> GridCapacityRate =
        Number("grid_tariff_capacity_rate_per_kw", 0, 0, 10_000, transferable: true);

    public static readonly PreferenceDescriptor<int> GridCapacityPeaks =
        Whole("grid_tariff_capacity_peaks", 3, 1, 31, transferable: true);

    public static readonly PreferenceDescriptor<double> GridCapacityNightFactor =
        Number("grid_tariff_capacity_night_factor", 0.5, 0, 1, transferable: true);

    public static readonly PreferenceDescriptor<int> GridCapacityNightStart =
        Whole("grid_tariff_capacity_night_start", 22, 0, 23, transferable: true);

    public static readonly PreferenceDescriptor<int> GridCapacityNightEnd =
        Whole("grid_tariff_capacity_night_end", 6, 0, 23, transferable: true);

    /// <summary>The saved capacity fee, or null when the rate is zero or outside the usable band.</summary>
    public static CapacityPeakTariff? ReadCapacityPeak(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var peak = new CapacityPeakTariff
        {
            RatePerKw = preferences.Get(GridCapacityRate),
            TopPeaksCount = preferences.Get(GridCapacityPeaks),
            NightDiscountFactor = preferences.Get(GridCapacityNightFactor),
            NightStartHour = preferences.Get(GridCapacityNightStart),
            NightEndHour = preferences.Get(GridCapacityNightEnd)
        };
        return peak.IsUsable ? peak : null;
    }

    /// <summary>
    /// Builds the typed tariff the planner and Log cost figures should use. A preset the reader
    /// picked keeps the published rates; any other kind uses the saved custom figures. Ellevio
    /// keeps its published capacity peak until the reader saves one, and a custom tariff carries
    /// the saved capacity fields with its per-kWh rates.
    /// </summary>
    public static GridTariff ReadGridTariff(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var region = preferences.Get(GridRegion) switch
        {
            "norway" => GridTariffRegion.Norway,
            "denmark" => GridTariffRegion.Denmark,
            "germany" => GridTariffRegion.Germany,
            "netherlands" => GridTariffRegion.Netherlands,
            _ => GridTariffRegion.Sweden
        };
        var tariff = preferences.Get(GridKind) switch
        {
            "flat" => GridTariff.Flat(preferences.Get(GridPeakRate)) with { Region = region },
            "vattenfallSingle" => GridTariff.Vattenfall(GridTariffKind.VattenfallSingle,
                preferences.Get(GridFuse)),
            "vattenfallTime" => GridTariff.Vattenfall(GridTariffKind.VattenfallTime,
                preferences.Get(GridFuse)),
            "elvia" => GridTariff.Elvia(),
            "ellevio" => GridTariff.Ellevio(preferences.Get(GridFuse)),
            "radius" => GridTariff.RadiusDenmark(),
            "germanStandard" => GridTariff.GermanStandard(),
            "liander" => GridTariff.LianderNetherlands(),
            "custom" => new GridTariff
            {
                Region = region,
                Kind = GridTariffKind.Custom,
                PeakOrePerKwh = preferences.Get(GridPeakRate),
                OffPeakOrePerKwh = preferences.Get(GridOffPeakRate),
                PeakMonths = GridTariff.AllMonths,
                PeakStartHour = preferences.Get(GridHighLoadStart),
                PeakEndHour = preferences.Get(GridHighLoadEnd),
                PeakWeekdaysOnly = true,
                FuseAmps = preferences.Get(GridFuse),
                FixedKrPerYear = preferences.Get(GridFixedFee)
            },
            _ => GridTariff.None
        };
        if (tariff.Kind is not (GridTariffKind.Custom or GridTariffKind.EllevioSweden))
        {
            return tariff;
        }

        return ReadCapacityPeak(preferences) is { } capacity
            ? tariff with { CapacityPeak = capacity }
            : tariff;
    }

    public static readonly PreferenceDescriptor<double> ChargerPower =
        Number("electricity_charger_power_kw", 7.4, 1, 250, transferable: true);

    /// <summary>The grid company's transfer fee added to a home charger's plan and prices.</summary>
    public static readonly PreferenceDescriptor<double> HomeChargingNetworkFee =
        Number("home_charging_network_fee_ore_per_kwh", 0, 0, 1_000, transferable: true);

    public static readonly PreferenceDescriptor<double> SolarKwp =
        Number("solar_array_kwp", 0, 0, 100, transferable: true);

    public static readonly PreferenceDescriptor<double> SolarTilt =
        Number("solar_array_tilt_degrees", 35, 0, 90, transferable: true);

    public static readonly PreferenceDescriptor<double> SolarAzimuth =
        Number("solar_array_azimuth_degrees", 0, -180, 180, transferable: true);

    public static readonly PreferenceDescriptor<bool> PlannerAutoStart =
        Bool("planner_auto_start_enabled", false);

    public static readonly PreferenceDescriptor<bool> PlannerKeepAwake =
        Bool("planner_keep_awake_enabled", false);

    public static readonly PreferenceDescriptor<bool> CalendarPreconditioning =
        Bool("calendar_preconditioning_enabled", false);

    /// <summary>Which price a threshold rule compares: the billed retail figure or the raw all-in slot.</summary>
    public static readonly PreferenceDescriptor<string> AutomationPriceBasis = new(
        "automation_price_basis", "retail",
        value => value is "allIn" ? "allIn" : "retail", transferable: false);

    // Notification policy keys. Every switch below is read by NotificationPreferences.Snapshot,
    // which is the object the native publisher must use; none of these values are hard-coded there.
    public static readonly PreferenceDescriptor<bool> NotifyPlannerWindow =
        Bool("notify_planner_window_start", true);
    public static readonly PreferenceDescriptor<int> PlannerLeadMinutes =
        Whole("planner_window_lead_minutes", 15, 0, 1_440);
    public static readonly PreferenceDescriptor<bool> NotifyChargingStarted =
        Bool("notify_charging_started", true);
    public static readonly PreferenceDescriptor<bool> NotifyChargingComplete =
        Bool("notify_charging_complete", true);
    public static readonly PreferenceDescriptor<bool> NotifyChargingProblem =
        Bool("notify_charging_problem", true);
    public static readonly PreferenceDescriptor<bool> NotifyLowBattery =
        Bool("notify_low_battery", true);
    public static readonly PreferenceDescriptor<int> LowBatteryThreshold =
        Whole("low_battery_threshold", 20, 5, 50, transferable: true);
    public static readonly PreferenceDescriptor<bool> NotifyPluginReminder =
        Bool("notify_plugin_reminder", true);
    public static readonly PreferenceDescriptor<int> PluginThreshold =
        Whole("notify_plugin_threshold", 40, 10, 80);
    public static readonly PreferenceDescriptor<bool> NotifySoftware =
        Bool("notify_software_updates", true);
    public static readonly PreferenceDescriptor<bool> NotifyVehicleWarning =
        Bool("notify_vehicle_warnings", true);
    public static readonly PreferenceDescriptor<bool> NotifyOpenings =
        Bool("notify_openings_left_open", true);
    public static readonly PreferenceDescriptor<int> OpeningsDelay =
        Whole("notify_openings_delay_minutes", 15, 5, 60);
    public static readonly PreferenceDescriptor<bool> NotifyServiceDue =
        Bool("notify_service_due", true);
    public static readonly PreferenceDescriptor<bool> NotifyStale =
        Bool("notify_stale_telemetry", true);
    public static readonly PreferenceDescriptor<bool> NotifySlowCharging =
        Bool("notify_slow_charging", true);
    public static readonly PreferenceDescriptor<bool> NotifyRainWithWindows =
        Bool("notify_rain_with_windows", true);
    public static readonly PreferenceDescriptor<bool> NotifyEveningUnlocked =
        Bool("notify_evening_unlocked", true);
    public static readonly PreferenceDescriptor<int> EveningStart =
        Whole("notify_evening_unlocked_hour", 21, 18, 23);
    public static readonly PreferenceDescriptor<bool> NotifyChargerConnection =
        Bool("notify_charger_connection", true);
    public static readonly PreferenceDescriptor<bool> NotifyClimate =
        Bool("notify_climate_changes", true);
    public static readonly PreferenceDescriptor<bool> NotifyDailySummary =
        Bool("notify_daily_summary", false);
    public static readonly PreferenceDescriptor<int> DailySummaryHour =
        Whole("notify_daily_summary_hour", 8, 0, 23);
    public static readonly PreferenceDescriptor<bool> NotifySounds =
        Bool("notify_sounds", true);
    public static readonly PreferenceDescriptor<bool> NotifyPriceThreshold =
        Bool("notify_price_threshold", false);
    public static readonly PreferenceDescriptor<double> PriceThreshold =
        Number("notify_price_threshold_value", 0, 0, 1_000);
    public static readonly PreferenceDescriptor<string> PriceThresholdByCurrency =
        new("notify_price_threshold_by_currency", "{}",
            SettingsBindings.NormalizePriceThresholdMap, transferable: true);
    public static readonly PreferenceDescriptor<int> PriceQuietMinutes =
        Whole("notify_price_threshold_quiet_minutes", 60, 15, 720);

    public static readonly PreferenceDescriptor<bool> AutomaticallyDownloadUpdates =
        Bool("automatically_download_updates", false, transferable: true);

    public static readonly PreferenceDescriptor<string> UpdateCheckInterval =
        new("update_check_interval", "daily",
            value => value is "hour" or "six_hours" or "daily" or "weekly" or "monthly" or "manual"
                ? value : "daily", transferable: true);

    /// <summary>
    /// One descriptor per navigation, refresh or panel shortcut. The key names an action and a
    /// binding, never a credential; the Domain codec coerces every stored value to an allowlisted
    /// modifier-and-letter combination before it reaches a Win32 registration.
    /// </summary>
    public static string HotkeyKey(HotkeyAction action) => HotkeyBindings.PreferenceKey(action);

    public static PreferenceDescriptor<string> Hotkey(HotkeyAction action) =>
        new(HotkeyKey(action), HotkeyBindings.DefaultText(action),
            value => HotkeyBindings.Normalize(value, action), transferable: true);

    private static PreferenceDescriptor<bool> Bool(string key, bool fallback, bool transferable = true) =>
        new(key, fallback, value => value, transferable);

    private static PreferenceDescriptor<int> Whole(
        string key, int fallback, int min, int max, bool transferable = true) =>
        new(key, fallback, value => value >= min && value <= max ? value : fallback, transferable);

    private static PreferenceDescriptor<double> Number(
        string key, double fallback, double min, double max, bool transferable = true) =>
        new(key, fallback,
            value => double.IsFinite(value) && value >= min && value <= max ? value : fallback, transferable);

    private static PreferenceDescriptor<string> Text(string key, string fallback) =>
        new(key, fallback, value => string.IsNullOrWhiteSpace(value) ? fallback : value, true);
}

/// <summary>
/// Builds the policy object from the same preference keys the Settings controls write. The
/// native publisher and the activation authority take this snapshot; they no longer need to
/// read PreferencesStore themselves. A master switch turns every family off without erasing
/// the reader's per-event choices.
/// </summary>
public static class NotificationPreferences
{
    public static NotificationPolicy Snapshot(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var policy = new NotificationPolicy
        {
            PlannerWindowStart = preferences.Get(SettingsPreferences.NotifyPlannerWindow),
            ChargingStarted = preferences.Get(SettingsPreferences.NotifyChargingStarted),
            ChargingComplete = preferences.Get(SettingsPreferences.NotifyChargingComplete),
            ChargingProblem = preferences.Get(SettingsPreferences.NotifyChargingProblem),
            LowBattery = preferences.Get(SettingsPreferences.NotifyLowBattery),
            PluginReminder = preferences.Get(SettingsPreferences.NotifyPluginReminder),
            SoftwareUpdate = preferences.Get(SettingsPreferences.NotifySoftware),
            VehicleWarning = preferences.Get(SettingsPreferences.NotifyVehicleWarning),
            OpeningsLeftOpen = preferences.Get(SettingsPreferences.NotifyOpenings),
            ServiceDue = preferences.Get(SettingsPreferences.NotifyServiceDue),
            StaleTelemetry = preferences.Get(SettingsPreferences.NotifyStale),
            SlowCharging = preferences.Get(SettingsPreferences.NotifySlowCharging),
            RainWithWindowsOpen = preferences.Get(SettingsPreferences.NotifyRainWithWindows),
            EveningUnlocked = preferences.Get(SettingsPreferences.NotifyEveningUnlocked),
            ChargerConnection = preferences.Get(SettingsPreferences.NotifyChargerConnection),
            ClimateChanges = preferences.Get(SettingsPreferences.NotifyClimate),
            Sounds = preferences.Get(SettingsPreferences.NotifySounds),
            PrivateDetails = preferences.Get(PreferenceKeys.PrivateNotificationDetails),
            DailySummary = preferences.Get(SettingsPreferences.NotifyDailySummary),
            PriceThreshold = preferences.Get(SettingsPreferences.NotifyPriceThreshold),
            PlannerPricesPublished = preferences.Get(NotificationPreferenceDescriptors.PlannerPricesPublished),
            QuietHours = preferences.Get(SettingsBindings.QuietHoursEnabled),
            ShowWarningBadge = preferences.Get(SettingsPreferences.ShowWarningBadge),
            QuietHoursStartHour = preferences.Get(SettingsBindings.QuietHoursStart),
            QuietHoursEndHour = preferences.Get(SettingsBindings.QuietHoursEnd)
        };

        // The Vehicle Data "Notifications" feature is a second master gate beside
        // notify_master_enabled: with the feature off no automatic banner posts, whatever the
        // per-kind switches say. The feature defaults on for fresh installs
        // (AppFeatures.DefaultEnabled), so wiring it here changes nothing until the reader turns
        // it off. The explicit Settings test is deliberately not gated by the feature: it stays
        // governed by the raw master switch and quiet hours (see PublishTest), because it is the
        // diagnostic that proves the delivery pipeline itself works.
        var notificationsFeatureEnabled = Array.IndexOf(
            preferences.Get(PreferenceKeys.EnabledDataFeatures),
            AppFeatures.Id(AppFeature.Notifications)) >= 0;
        if (!notificationsFeatureEnabled || !preferences.Get(SettingsPreferences.MasterNotifications))
        {
            policy.PlannerWindowStart = false;
            policy.ChargingStarted = false;
            policy.ChargingComplete = false;
            policy.ChargingProblem = false;
            policy.LowBattery = false;
            policy.PluginReminder = false;
            policy.SoftwareUpdate = false;
            policy.VehicleWarning = false;
            policy.OpeningsLeftOpen = false;
            policy.ServiceDue = false;
            policy.StaleTelemetry = false;
            policy.SlowCharging = false;
            policy.RainWithWindowsOpen = false;
            policy.EveningUnlocked = false;
            policy.ChargerConnection = false;
            policy.ClimateChanges = false;
            policy.DailySummary = false;
            policy.PriceThreshold = false;
            policy.PlannerPricesPublished = false;
        }

        // A fixed tariff has no moving price to compare with the threshold.
        if (!string.Equals(preferences.Get(SettingsPreferences.RateMode), "automatic",
                StringComparison.OrdinalIgnoreCase))
        {
            policy.PriceThreshold = false;
        }

        return policy;
    }
}
