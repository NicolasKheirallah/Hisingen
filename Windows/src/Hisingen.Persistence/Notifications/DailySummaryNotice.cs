using System.Globalization;
using System.Text.RegularExpressions;

namespace Hisingen.Persistence.Notifications;

/// <summary>The readings a daily summary may mention. Every field is already formatted or null.</summary>
public readonly record struct DailySummaryInputs(
    string VehicleId,
    string? VehicleLabel,
    string? BatteryText,
    double? BatteryPercentage,
    string? RangeText,
    string? ChargingStateText,
    string? AttentionText,
    bool IsOffline,
    bool IsStale);

/// <summary>
/// Builds the once-a-day summary draft from the existing daily-summary switch and hour. The
/// caller passes its in-memory attempt day so a refresh loop cannot queue the same summary again;
/// the durable once-per-day claim remains the cross-restart latch. Quiet hours, redaction and mute
/// are applied by <see cref="NotificationPublishPolicy"/> exactly as for every other banner.
/// </summary>
public static class DailySummaryNotice
{
    private static readonly Regex ExtraSpaces = new(
        @"[ \t]{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static NotificationDraft? Evaluate(
        DailySummaryInputs inputs,
        bool masterEnabled,
        bool dailySummaryEnabled,
        int dueHour,
        DateTimeOffset now,
        TimeZoneInfo homeTimeZone,
        DateOnly? lastAttemptDay)
    {
        ArgumentNullException.ThrowIfNull(homeTimeZone);
        if (!masterEnabled || !dailySummaryEnabled || string.IsNullOrWhiteSpace(inputs.VehicleId))
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(now, homeTimeZone);
        var today = DateOnly.FromDateTime(local.DateTime);
        if (local.Hour < Math.Clamp(dueHour, 0, 23) || lastAttemptDay == today)
        {
            return null;
        }

        return new NotificationDraft(
            NotificationKind.DailySummary,
            "Daily summary",
            ComposeBody(inputs),
            IsUrgent: false,
            inputs.VehicleId);
    }

    private static string ComposeBody(DailySummaryInputs inputs)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(inputs.BatteryText))
        {
            parts.Add(inputs.BatteryText.Trim());
        }
        else if (inputs.BatteryPercentage is { } percentage && double.IsFinite(percentage))
        {
            parts.Add(percentage.ToString("0", CultureInfo.InvariantCulture) + "% battery");
        }

        if (!string.IsNullOrWhiteSpace(inputs.RangeText))
        {
            parts.Add(inputs.RangeText.Trim() + " range");
        }

        if (!string.IsNullOrWhiteSpace(inputs.ChargingStateText))
        {
            parts.Add(inputs.ChargingStateText.Trim());
        }

        if (!string.IsNullOrWhiteSpace(inputs.AttentionText))
        {
            parts.Add(inputs.AttentionText.Trim());
        }

        if (parts.Count == 0)
        {
            parts.Add(inputs.IsOffline || inputs.IsStale
                ? "The latest vehicle data is stale."
                : "No new vehicle readings today.");
        }

        var label = SafeLabel(inputs.VehicleLabel, inputs.VehicleId);
        return ExtraSpaces.Replace(label + ": " + string.Join(", ", parts) + ".", " ").Trim();
    }

    private static string SafeLabel(string? label, string vehicleId)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "Your vehicle";
        }

        var safe = label.Replace(vehicleId, string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return safe.Length == 0 ? "Your vehicle" : safe;
    }
}
