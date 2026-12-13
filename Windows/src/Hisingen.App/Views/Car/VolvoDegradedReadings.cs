using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App.Views.Car;

/// <summary>
/// The degraded readings a Volvo refresh answered with a status instead of a value,
/// mirroring macOS <c>VolvoScopeCatalog.degradedReadings</c> for the fields the Windows
/// provider decodes. Each row shows the provider's own sanitised reason code through the
/// established <see cref="CarInfoReading.Reason"/> channel; a field that did answer keeps
/// its normal row and gains no degraded duplicate.
/// </summary>
public static class VolvoDegradedReadings
{
    // Keys reuse the Car/Settings rows already carrying the identical English label, so the
    // degraded label resolves from the same resource entry as its healthy counterpart.
    private static readonly (string Field, string Key, string Fallback, string? SnapshotKey)[] Fields =
    [
        ("batteryChargeLevel", "Settings.Capability.Row.batteryChargeLevel", "Battery charge level",
            VolvoProvider.BatteryChargeLevelKey),
        ("electricRange", "Settings.Capability.Row.electricRange", "Electric range",
            VolvoProvider.ElectricRangeKey),
        ("chargingPower", "Car.Info.ChargingPower", "Charging power",
            VolvoProvider.ChargingPowerKey),
        ("chargingCurrentLimit", "Settings.Capability.Row.chargingCurrentLimit", "Charging current limit",
            VolvoProvider.ChargingCurrentLimitKey),
        ("targetBatteryChargeLevel", "Car.Info.ChargeTarget", "Charge target",
            VolvoProvider.TargetChargeLevelKey),
        ("targetBatteryLevel", "Car.Info.ChargeTarget", "Charge target",
            VolvoProvider.TargetChargeLevelKey),
        ("estimatedChargingTimeToTargetBatteryChargeLevel",
            "Settings.Capability.Row.estimatedChargingTimeToTarget",
            "Estimated charging time to target", VolvoProvider.EstimatedChargingTimeKey),
        ("odometer", "Car.Info.Odometer", "Odometer", VolvoProvider.OdometerKey),
        ("fuelLevelPercent", "Car.Info.FuelLevel", "Fuel level", VolvoProvider.FuelLevelKey),
        ("speed", "Car.Info.Speed", "Speed", VolvoProvider.SpeedKey),
        (NowTelemetry.AvailabilityStatusField, "Settings.VehicleData.Availability", "Availability", null)
    ];

    public static IReadOnlyList<CarInfoReading> Rows(
        ReadingSnapshot? reading, string source, Func<string, string, string> localized)
    {
        ArgumentNullException.ThrowIfNull(localized);
        if (reading is not { } snapshot || snapshot.Reasons.Count == 0)
        {
            return [];
        }

        var rows = new List<CarInfoReading>();
        foreach (var (field, key, fallback, snapshotKey) in Fields)
        {
            if (!snapshot.Reasons.TryGetValue(field, out var stored) || !IsReasonToken(stored))
            {
                continue;
            }

            if (snapshotKey is not null && NowTelemetry.Number(snapshot, snapshotKey) is not null)
            {
                continue;
            }

            if (snapshotKey is null
                && NowTelemetry.Flag(snapshot, NowTelemetry.VehicleAvailable) != false)
            {
                continue;
            }

            rows.Add(new CarInfoReading(
                localized(key, fallback), null, source, snapshot.FetchedAt, reason: stored.Trim()));
        }

        return rows;
    }

    /// <summary>Re-checks the token class before display, so a reason stored by any other
    /// path still cannot carry free text or markup into a row.</summary>
    private static bool IsReasonToken(string? code) =>
        code?.Trim().ToUpperInvariant() is { Length: > 0 and <= 64 } upper
        && upper.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
        && string.Equals(code.Trim(), upper, StringComparison.Ordinal);
}
