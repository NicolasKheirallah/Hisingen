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
    public const string EraseOnSignOutKey = "erase_data_on_sign_out";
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
        Bool(StoreChargingHistoryKey, false, transferable: true);

    public static readonly PreferenceDescriptor<bool> ShowWarningBadge =
        Bool(ShowWarningBadgeKey, false, transferable: true);

    public static readonly PreferenceDescriptor<string> MarketCountry =
        new("electricity_market_country", "sweden",
            value => value is "sweden" or "other" ? value : "sweden", transferable: true);

    public static readonly PreferenceDescriptor<string> PriceZone =
        new("electricity_price_zone", "SE3",
            value => value is "SE1" or "SE2" or "SE3" or "SE4" ? value : "SE3", transferable: true);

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

    public static readonly PreferenceDescriptor<double> ChargerPower =
        Number("electricity_charger_power_kw", 7.4, 1, 250, transferable: true);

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
    public static readonly PreferenceDescriptor<bool> NotifyConvenience =
        Bool("notify_usage_convenience", false);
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
    public static readonly PreferenceDescriptor<int> PriceQuietMinutes =
        Whole("notify_price_threshold_quiet_minutes", 60, 15, 720);

    public static readonly PreferenceDescriptor<bool> AutomaticallyDownloadUpdates =
        Bool("automatically_download_updates", false, transferable: true);

    public static readonly PreferenceDescriptor<string> UpdateCheckInterval =
        new("update_check_interval", "daily",
            value => value is "daily" or "weekly" or "manual" ? value : "daily", transferable: true);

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
            UsageConvenience = preferences.Get(SettingsPreferences.NotifyConvenience),
            PriceThreshold = preferences.Get(SettingsPreferences.NotifyPriceThreshold),
            QuietHours = preferences.Get(SettingsBindings.QuietHoursEnabled),
            ShowWarningBadge = preferences.Get(SettingsPreferences.ShowWarningBadge),
            QuietHoursStartHour = preferences.Get(SettingsBindings.QuietHoursStart),
            QuietHoursEndHour = preferences.Get(SettingsBindings.QuietHoursEnd)
        };

        if (!preferences.Get(SettingsPreferences.MasterNotifications))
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
            policy.UsageConvenience = false;
            policy.PriceThreshold = false;
        }

        return policy;
    }
}
