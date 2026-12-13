namespace Hisingen.Persistence.Notifications;

/// <summary>
/// One visible notification switch. The catalog is the single list the Settings section renders
/// and the producer matrix test walks, so a new switch cannot appear without a matching
/// <see cref="NotificationKind"/> and producer.
/// </summary>
public sealed record NotificationToggleDefinition(
    NotificationKind Kind,
    string PreferenceKey,
    string LabelResourceKey,
    string FallbackLabel,
    bool IsPlanner = false);

/// <summary>
/// The notification switches this host shows. A kind that has no producer is absent from both the
/// catalog and Settings; the provider model has no convenience-mode reading on Windows, so that
/// source switch is intentionally not surfaced rather than left inert.
/// </summary>
public static class NotificationToggleCatalog
{
    public static IReadOnlyList<NotificationToggleDefinition> All { get; } =
        Array.AsReadOnly(new NotificationToggleDefinition[]
    {
        new(NotificationKind.ChargingStarted, "notify_charging_started",
            "Settings.Notifications.ChargingStarted", "Charging started"),
        new(NotificationKind.ChargingComplete, "notify_charging_complete",
            "Settings.Notifications.ChargingComplete", "Charging complete"),
        new(NotificationKind.ChargingProblem, "notify_charging_problem",
            "Settings.Notifications.ChargingProblem", "Charging problem"),
        new(NotificationKind.LowBattery, "notify_low_battery",
            "Settings.Notifications.LowBattery", "Low battery"),
        new(NotificationKind.PluginReminder, "notify_plugin_reminder",
            "Settings.Notifications.PluginReminder", "Plug-in reminder"),
        new(NotificationKind.SoftwareUpdate, "notify_software_updates",
            "Settings.Notifications.Software", "Vehicle software update"),
        new(NotificationKind.VehicleWarning, "notify_vehicle_warnings",
            "Settings.Notifications.VehicleWarning", "Vehicle warning"),
        new(NotificationKind.OpeningsLeftOpen, "notify_openings_left_open",
            "Settings.Notifications.Openings", "Doors or windows left open"),
        new(NotificationKind.ServiceDue, "notify_service_due",
            "Settings.Notifications.ServiceDue", "Service due"),
        new(NotificationKind.StaleTelemetry, "notify_stale_telemetry",
            "Settings.Notifications.Stale", "Stale vehicle data"),
        new(NotificationKind.SlowCharging, "notify_slow_charging",
            "Settings.Notifications.SlowCharging", "Slow charging"),
        new(NotificationKind.RainWithWindows, "notify_rain_with_windows",
            "Settings.Notifications.Rain", "Rain with windows open"),
        new(NotificationKind.EveningUnlocked, "notify_evening_unlocked",
            "Settings.Notifications.EveningUnlocked", "Unlocked in the evening"),
        new(NotificationKind.ChargerConnection, "notify_charger_connection",
            "Settings.Notifications.ChargerConnection", "Charger connection"),
        new(NotificationKind.ClimateChange, "notify_climate_changes",
            "Settings.Notifications.Climate", "Climate change"),
        new(NotificationKind.DailySummary, "notify_daily_summary",
            "Settings.Notifications.DailySummary", "Daily summary"),
        new(NotificationKind.PlannerWindowStart, "notify_planner_window_start",
            "Settings.Notifications.PlannerWindow", "Planned cheap window", IsPlanner: true),
        new(NotificationKind.PlannerPricesPublished, "notify_planner_prices_published",
            "Settings.Notifications.TomorrowPrices", "Tomorrow's prices", IsPlanner: true),
        new(NotificationKind.PriceAlert, "notify_price_threshold",
            "Settings.Notifications.PriceThreshold", "Price threshold", IsPlanner: true)
    });

    public static IEnumerable<NotificationToggleDefinition> EventToggles =>
        All.Where(toggle => !toggle.IsPlanner);

    public static IEnumerable<NotificationToggleDefinition> PlannerToggles =>
        All.Where(toggle => toggle.IsPlanner);

    public static NotificationToggleDefinition For(NotificationKind kind) =>
        All.First(toggle => toggle.Kind == kind);
}

/// <summary>
/// The numeric thresholds that change a producer's answer. The matrix test walks this list; a
/// threshold without a producer or a producer without a threshold fails the same test.
/// </summary>
public sealed record NotificationThresholdDefinition(
    NotificationKind Kind,
    string PreferenceKey);

public static class NotificationThresholdCatalog
{
    public static IReadOnlyList<NotificationThresholdDefinition> All { get; } =
        Array.AsReadOnly(new NotificationThresholdDefinition[]
    {
        new(NotificationKind.LowBattery, "low_battery_threshold"),
        new(NotificationKind.PluginReminder, "notify_plugin_threshold"),
        new(NotificationKind.OpeningsLeftOpen, "notify_openings_delay_minutes"),
        new(NotificationKind.EveningUnlocked, "notify_evening_unlocked_hour"),
        new(NotificationKind.DailySummary, "notify_daily_summary_hour"),
        new(NotificationKind.PlannerWindowStart, "planner_window_lead_minutes"),
        new(NotificationKind.PriceAlert, "notify_price_threshold_value"),
        new(NotificationKind.PriceAlert, "notify_price_threshold_quiet_minutes")
    });
}
