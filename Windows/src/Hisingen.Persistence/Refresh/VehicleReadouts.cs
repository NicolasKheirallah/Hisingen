using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;

namespace Hisingen.Persistence.Refresh;

public readonly record struct VehicleReadouts(
    double? BatteryPercentage,
    double? RangeKilometers,
    double? ChargeTargetPercentage,
    double? ChargingPowerWatts,
    DomainChargingState ChargingState,
    bool IsCached)
{
    public const string ChargingStateKey = "chargingState";

    public bool HasChargingReading => ChargeTargetPercentage is not null
        || ChargingPowerWatts is not null || ChargingState != DomainChargingState.Unknown;

    public SurfaceReadout Battery => Format(BatteryPercentage, "%");

    public SurfaceReadout Range => Format(RangeKilometers, "km");

    public SurfaceReadout Target => Format(ChargeTargetPercentage, "%");

    public SurfaceReadout Power => Format(ChargingPowerWatts / 1000d, "kW");

    public static VehicleReadouts From(SessionRefreshResult result)
    {
        if (!result.Selected || result.Status == RefreshStatus.Cancelled
            || result.Reading?.Snapshot is not { } reading)
        {
            return default;
        }

        var polestar = result.Scope!.Provider == ProviderRegistry.PolestarProviderName;
        var battery = Number(reading, VolvoProvider.BatteryChargeLevelKey)
            ?? (polestar ? Number(reading, "battery") : null);
        var range = Number(reading, VolvoProvider.ElectricRangeKey)
            ?? (polestar ? Number(reading, "range") : null);
        var target = Number(reading, VolvoProvider.TargetChargeLevelKey)
            ?? (polestar ? Number(reading, "targetSoc") : null);
        var power = Number(reading, VolvoProvider.ChargingPowerKey);
        var state = ChargingStateOf(reading);

        return new VehicleReadouts(
            battery is >= 0 and <= 100 ? battery : null,
            range is >= 0 ? range : null,
            target is >= 0 and <= 100 ? target : null,
            power is >= 0 ? power : null,
            state,
            result.IsCached);
    }

    public static DomainChargingState ChargingStateOf(ReadingSnapshot? reading)
    {
        if (reading is not { } current)
        {
            return DomainChargingState.Unknown;
        }

        if (Number(current, ChargingStateKey) is { } raw
            && raw is > 0 and <= int.MaxValue && raw == Math.Truncate(raw)
            && Enum.IsDefined((DomainChargingState)(int)raw))
        {
            return (DomainChargingState)(int)raw;
        }

        return Number(current, TraySignals.ChargingKey) switch
        {
            1d => DomainChargingState.Charging,
            0d => DomainChargingState.Idle,
            _ => DomainChargingState.Unknown
        };
    }

    private static double? Number(ReadingSnapshot reading, string key) =>
        reading.Values.TryGetValue(key, out var value)
        && value is { } number && double.IsFinite(number) ? number : null;

    private SurfaceReadout Format(double? value, string unit) =>
        value is { } number
            ? SurfaceReadouts.Ready(number.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit,
                IsCached ? "last-known" : "reported")
            : SurfaceReadouts.Unavailable("not-reported");
}
