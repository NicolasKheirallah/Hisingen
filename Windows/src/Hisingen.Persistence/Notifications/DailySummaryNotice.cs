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
/// One vehicle's line in the multi-car daily summary. A missing reading is null, never zero; the
/// copy then says it was not reported. Charged energy is the sum of completed sessions in the
/// summary window, with its estimate flag carried from the session source.
/// </summary>
public readonly record struct DailySummaryVehicle(
    string VehicleId,
    string? VehicleLabel = null,
    string? BatteryText = null,
    double? BatteryPercentage = null,
    string? RangeText = null,
    string? ChargingStateText = null,
    string? AttentionText = null,
    double? ChargedEnergyKwh = null,
    bool ChargedEnergyIsEstimate = false,
    int? WarningCount = null,
    bool? ServiceDueSoon = null,
    bool AlarmTriggered = false,
    int FailedCommands = 0,
    bool IsOffline = false,
    bool IsStale = false);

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
        DateOnly? lastAttemptDay,
        NotificationLocalizer? localize = null) =>
        Evaluate(
            [
                new DailySummaryVehicle(
                    inputs.VehicleId,
                    inputs.VehicleLabel,
                    inputs.BatteryText,
                    inputs.BatteryPercentage,
                    inputs.RangeText,
                    inputs.ChargingStateText,
                    inputs.AttentionText,
                    IsOffline: inputs.IsOffline,
                    IsStale: inputs.IsStale)
            ],
            masterEnabled,
            dailySummaryEnabled,
            dueHour,
            now,
            homeTimeZone,
            lastAttemptDay,
            localize);

    /// <summary>
    /// One summary for every unmuted car the host supplies. The caller filters muted cars before
    /// this call; the draft is vehicle-neutral when more than one car contributes so it can use
    /// the once-per-day global claim rather than one claim per car.
    /// </summary>
    public static NotificationDraft? Evaluate(
        IReadOnlyList<DailySummaryVehicle> vehicles,
        bool masterEnabled,
        bool dailySummaryEnabled,
        int dueHour,
        DateTimeOffset now,
        TimeZoneInfo homeTimeZone,
        DateOnly? lastAttemptDay,
        NotificationLocalizer? localize = null)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(homeTimeZone);
        if (!masterEnabled || !dailySummaryEnabled || vehicles.Count == 0)
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(now, homeTimeZone);
        var today = DateOnly.FromDateTime(local.DateTime);
        if (local.Hour < Math.Clamp(dueHour, 0, 23) || lastAttemptDay == today)
        {
            return null;
        }

        var copy = NotificationCopy.OrEnglish(localize);
        var lines = vehicles
            .Where(vehicle => !string.IsNullOrWhiteSpace(vehicle.VehicleId))
            .OrderBy(vehicle => vehicle.VehicleId, StringComparer.Ordinal)
            .Select(vehicle => ComposeVehicleLine(vehicle, copy))
            .ToArray();
        if (lines.Length == 0)
        {
            return null;
        }

        var vehicleId = vehicles.Count == 1 ? vehicles[0].VehicleId : string.Empty;
        return new NotificationDraft(
            NotificationKind.DailySummary,
            copy("Settings.Notifications.DailySummary", "Daily summary"),
            string.Join("\n", lines),
            IsUrgent: false,
            vehicleId);
    }

    private static string ComposeVehicleLine(
        DailySummaryVehicle vehicle, NotificationLocalizer copy)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(vehicle.BatteryText))
        {
            parts.Add(vehicle.BatteryText.Trim());
        }
        else if (vehicle.BatteryPercentage is { } percentage && double.IsFinite(percentage))
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.DailySummaryBattery", "{0}% battery"),
                percentage.ToString("0", CultureInfo.InvariantCulture)));
        }
        else
        {
            parts.Add(copy("Notification.DailySummaryBatteryNotReported", "Battery not reported"));
        }

        if (!string.IsNullOrWhiteSpace(vehicle.RangeText))
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.DailySummaryRange", "{0} range"),
                vehicle.RangeText.Trim()));
        }
        else
        {
            parts.Add(copy("Notification.DailySummaryRangeNotReported", "Range not reported"));
        }

        if (!string.IsNullOrWhiteSpace(vehicle.ChargingStateText))
        {
            parts.Add(vehicle.ChargingStateText.Trim());
        }

        if (vehicle.ChargedEnergyKwh is { } energy && double.IsFinite(energy) && energy > 0)
        {
            var amount = string.Format(
                CultureInfo.CurrentCulture, "{0:0.#} kWh", energy);
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy(
                    vehicle.ChargedEnergyIsEstimate
                        ? "Notification.DailySummaryChargedAbout"
                        : "Notification.DailySummaryCharged",
                    vehicle.ChargedEnergyIsEstimate ? "About {0} charged" : "{0} charged"),
                amount));
        }

        if (vehicle.WarningCount is { } warnings)
        {
            parts.Add(warnings switch
            {
                0 => copy("Notification.DailySummaryNoWarnings", "No warnings"),
                1 => copy("Notification.DailySummaryOneWarning", "1 warning"),
                _ => string.Format(
                    CultureInfo.CurrentCulture,
                    copy("Notification.DailySummaryWarnings", "{0} warnings"), warnings)
            });
        }
        else if (vehicle.ServiceDueSoon is null)
        {
            parts.Add(copy(
                "Notification.DailySummaryWarningsNotReported",
                "Warnings and service not reported"));
        }
        else
        {
            parts.Add(copy("Notification.DailySummaryNoWarnings", "No warnings"));
        }

        if (vehicle.ServiceDueSoon == true)
        {
            parts.Add(copy("Notification.DailySummaryServiceDue", "Service due soon"));
        }
        else if (vehicle.ServiceDueSoon is null && vehicle.WarningCount is not null)
        {
            parts.Add(copy(
                "Notification.DailySummaryServiceNotReported", "Service not reported"));
        }

        if (vehicle.AlarmTriggered)
        {
            parts.Add(copy("Notification.DailySummaryAlarm", "Alarm triggered"));
        }

        if (vehicle.FailedCommands == 1)
        {
            parts.Add(copy(
                "Notification.DailySummaryOneFailedCommand", "1 failed command in 24 h"));
        }
        else if (vehicle.FailedCommands > 1)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                copy("Notification.DailySummaryFailedCommands", "{0} failed commands in 24 h"),
                vehicle.FailedCommands));
        }

        if (!string.IsNullOrWhiteSpace(vehicle.AttentionText))
        {
            parts.Add(vehicle.AttentionText.Trim());
        }

        if (parts.Count == 0)
        {
            parts.Add(vehicle.IsOffline || vehicle.IsStale
                ? copy("Notification.DailySummaryStale", "The latest vehicle data is stale.")
                : copy("Notification.DailySummaryEmpty", "No new vehicle readings today."));
        }

        var label = SafeLabel(vehicle.VehicleLabel, vehicle.VehicleId, copy);
        return ExtraSpaces.Replace(label + ": " + string.Join(", ", parts) + ".", " ").Trim();
    }

    private static string SafeLabel(
        string? label, string vehicleId, NotificationLocalizer copy)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return copy("Notification.DailySummaryVehicle", "Your vehicle");
        }

        var safe = label.Replace(vehicleId, string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return safe.Length == 0 ? copy("Notification.DailySummaryVehicle", "Your vehicle") : safe;
    }
}
