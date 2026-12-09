using Hisingen.Domain;

namespace Hisingen.App.Views;

internal static class NowStatusPresentation
{
    /// <summary>One status line names why the page looks the way it does, never just a value.</summary>
    internal static string ComputeReason(
        NowVehicleSnapshot current,
        NowPlacementContext placement,
        IReadOnlySet<NowFeatureFlag> features)
    {
        var readouts = new List<NowStatusReadout>();
        var vehicle = placement.Vehicle;
        if (vehicle is { HasElectricRange: true } && NowStatusDecision.IsPlaced(current.Layout, NowCardKind.Hero))
        {
            readouts.Add(new(null, !string.IsNullOrWhiteSpace(current.BatteryText)));
            readouts.Add(new(null, !string.IsNullOrWhiteSpace(current.RangeText)));
            readouts.Add(new(null, !string.IsNullOrWhiteSpace(current.ChargingStateText)));
        }

        if (vehicle is { SupportsWeather: true }
            && features.Contains(NowFeatureFlag.VehicleWeather)
            && NowStatusDecision.IsPlaced(current.Layout, NowCardKind.Weather))
        {
            readouts.Add(new(null, !string.IsNullOrWhiteSpace(current.WeatherTemperatureText)));
        }

        if (vehicle is { HasElectricRange: true }
            && (features.Contains(NowFeatureFlag.VehicleHealth)
                || features.Contains(NowFeatureFlag.ExteriorStatus))
            && NowStatusDecision.IsPlaced(current.Layout, NowCardKind.Readiness))
        {
            readouts.Add(new(null, !string.IsNullOrWhiteSpace(current.ReadinessText)));
        }

        // The decision skips a detail card that the saved composition has hidden, so a card the
        // reader removed can no longer make the page report missing readings.
        foreach (var (kind, card) in current.DetailCards ?? new Dictionary<NowCardKind, NowDetailCard>())
        {
            readouts.Add(new(kind, card.HasReading));
        }

        return NowStatusDecision.Reason(
            current.IsLoading,
            current.IsOffline,
            current.IsCached,
            current.IsStale,
            current.IsSignedIn,
            features.Count,
            current.Layout,
            readouts).Key();
    }
}
