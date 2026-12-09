using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;

namespace Hisingen.Persistence.Notifications;

/// <summary>
/// Pure edge-triggered rules that compare the previous and current vehicle reading and return
/// notification candidates. Ported from the charging and battery rules in
/// <c>Notifier+Charging.swift</c> and <c>ChargingTransitionDetector.swift</c>.
/// </summary>
/// <remarks>
/// Only kinds whose inputs exist in <see cref="ReadingSnapshot"/> are produced: battery
/// percentage, charging power and the charge target. A key that is missing or non-finite is
/// unknown and never triggers. The first reading (<paramref name="previous"/> null) never
/// triggers. Candidates are not filtered by preferences or quiet hours; pass them through
/// <see cref="ActivationAuthority"/>, which applies the policy and the once-per-day latch.
/// Titles and bodies never contain the VIN or coordinates. The caller supplies the VIN only as
/// <paramref name="vehicleId"/>, which travels in <see cref="NotificationDraft.VehicleId"/>.
/// </remarks>
public static class VehicleNotificationRules
{
    public const string BatteryKey = "battery";
    public const string ChargingPowerKey = "chargingPowerWatts";
    public const string TargetSocKey = "targetSoc";
    private const string VolvoTargetKey = "targetChargeLevelPercent";
    private const string VolvoBatteryKey = "batteryChargeLevelPercent";

    public const int MinimumLowBatteryThreshold = 5;
    public const int MaximumLowBatteryThreshold = 50;

    // Mirrors VehicleState.isComplete: without a reported target, a battery at 99.5% or more is full.
    private const double FallbackFullChargePercentage = 99.5;
    private const double TargetTolerancePercentage = 0.5;

    /// <summary>
    /// Returns the notification candidates for one transition between two readings.
    /// </summary>
    /// <param name="previous">The reading before this one, or null for the first reading.</param>
    /// <param name="current">The newest reading for the same vehicle.</param>
    /// <param name="vehicleId">The VIN, carried in the draft's VehicleId and never in its text.</param>
    /// <param name="lowBatteryThreshold">The user's alert level, clamped to 5 through 50 as in Swift.</param>
    /// <param name="privateDetails">True hides the percentages from the banner body.</param>
    public static IReadOnlyList<NotificationDraft> Evaluate(
        ReadingSnapshot? previous,
        ReadingSnapshot current,
        string vehicleId,
        int lowBatteryThreshold,
        bool privateDetails)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);

        var drafts = new List<NotificationDraft>(capacity: 3);
        if (previous is not { } before)
        {
            return drafts;
        }

        var threshold = Math.Clamp(lowBatteryThreshold, MinimumLowBatteryThreshold, MaximumLowBatteryThreshold);
        var wasCharging = IsCharging(before);
        var isCharging = IsCharging(current);
        var beforeState = VehicleReadouts.ChargingStateOf(before);
        var currentState = VehicleReadouts.ChargingStateOf(current);
        var battery = Battery(current);
        var previousBattery = Battery(before);

        if (wasCharging == false && isCharging == true)
        {
            var body = privateDetails || battery is not { } level
                ? "Started charging."
                : "Started charging at " + Percent(level) + ".";
            drafts.Add(Draft(NotificationKind.ChargingStarted, "Charging started", body, vehicleId));
        }

        if (wasCharging == true && isCharging == false && battery is { } full && IsFullyCharged(current, full))
        {
            var body = privateDetails
                ? "Finished charging."
                : "Finished charging at " + Percent(full) + ".";
            drafts.Add(Draft(NotificationKind.ChargingComplete, "Charging complete", body, vehicleId));
        }

        if (currentState == DomainChargingState.Fault && beforeState != DomainChargingState.Fault)
        {
            drafts.Add(Draft(
                NotificationKind.ChargingProblem,
                "Charging problem",
                "The vehicle reported a charging fault.",
                vehicleId));
        }

        // Crossing from above the threshold into it, while not charging. Repeats inside the same
        // day are suppressed by ActivationAuthority, so a bouncing reading cannot alert twice.
        if (battery is { } low && previousBattery is { } priorLow
            && priorLow > threshold && low <= threshold && isCharging == false)
        {
            var body = privateDetails
                ? "Battery is low."
                : "Battery is low at " + Percent(low) + ".";
            drafts.Add(Draft(
                NotificationKind.LowBattery,
                "Battery at " + threshold.ToString(CultureInfo.InvariantCulture) + "%",
                body,
                vehicleId));
        }

        return drafts;
    }

    private static NotificationDraft Draft(NotificationKind kind, string title, string body, string vehicleId) =>
        new(kind, title, body, NotificationPolicy.IsUrgent(kind), vehicleId);

    private static bool IsFullyCharged(ReadingSnapshot snapshot, double battery)
    {
        // Polestar and Volvo report the target under different keys.
        var target = Value(snapshot, TargetSocKey) ?? Value(snapshot, VolvoTargetKey);
        var floor = target is { } reported
            ? reported - TargetTolerancePercentage
            : FallbackFullChargePercentage;
        return battery >= floor;
    }

    private static double? Battery(ReadingSnapshot snapshot) =>
        Value(snapshot, BatteryKey) ?? Value(snapshot, VolvoBatteryKey);

    /// <summary>True or false when charging power is known; null when it is missing.</summary>
    private static bool? IsCharging(ReadingSnapshot snapshot)
    {
        if (Value(snapshot, ChargingPowerKey) is not { } watts)
        {
            return null;
        }

        return watts > 0;
    }

    /// <summary>The numeric reading, or null when it is missing, absent or non-finite.</summary>
    private static double? Value(ReadingSnapshot snapshot, string key)
    {
        if (snapshot.Missing.Contains(key))
        {
            return null;
        }

        if (!snapshot.Values.TryGetValue(key, out var value) || value is not { } number)
        {
            return null;
        }

        return double.IsFinite(number) ? number : null;
    }

    private static string Percent(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";
}
