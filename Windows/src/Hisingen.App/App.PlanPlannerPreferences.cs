using Hisingen.Domain;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App;

/// <summary>
/// The descriptors the plan controller and card own. They live beside the planner rather than in
/// the Settings surface: Settings only edits the two consents it already exposes, while these
/// keys describe the planner's own committed state and optional demand filter.
/// </summary>
internal static class PlanPlannerPreferences
{
    public static readonly PreferenceDescriptor<double> DemandPlanCapKw = new(
        "demand_plan_cap_kw", 0, value => double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0,
        transferable: true);

    public static readonly PreferenceDescriptor<string> DemandPeakRule = new(
        "demand_peak_rule", "distinctDays", MonthlyDemandPeaks.Normalize, transferable: true);

    public static readonly PreferenceDescriptor<string> TargetVin = new(
        "planner_target_vin", string.Empty,
        value => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim().ToUpperInvariant(),
        nonSecretIdentityKey: true);

    /// <summary>
    /// The committed window, as "startTicks;endTicks", stored per vehicle. Its end is fixed when
    /// the start is acknowledged, so a relaunch inside the window still stops it at the same
    /// instant. A malformed or inverted pair reads as no window.
    /// </summary>
    public static readonly PreferenceDescriptor<string> Window = new(
        "planner_window_v1", string.Empty, NormalizeWindow);

    /// <summary>The window end already announced, per vehicle, so a relaunch does not repeat it.</summary>
    public static readonly PreferenceDescriptor<string> NotifiedWindowEnd = new(
        "planner_notified_window_ends_v2", string.Empty, NormalizeWindowEnd);

    /// <summary>Local publication days already announced, as a zone-to-day JSON object.</summary>
    public static readonly PreferenceDescriptor<string> PricesNotifiedDays = new(
        "planner_prices_notified_days_v1", "{}", value => string.IsNullOrWhiteSpace(value) ? "{}" : value);

    private static string NormalizeWindow(string value)
    {
        var parts = (value ?? string.Empty).Split(';', StringSplitOptions.TrimEntries);
        return parts.Length == 2
            && long.TryParse(parts[0], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var start)
            && long.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var end)
            && start > 0 && end > start
            && end <= DateTimeOffset.MaxValue.UtcTicks
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{start};{end}")
                : string.Empty;
    }

    private static string NormalizeWindowEnd(string value) =>
        long.TryParse(value, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var ticks)
        && ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks
            ? ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;
}
