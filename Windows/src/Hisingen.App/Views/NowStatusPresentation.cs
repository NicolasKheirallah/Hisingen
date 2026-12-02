using Hisingen.Domain;

namespace Hisingen.App.Views;

internal static class NowStatusPresentation
{
    private static string Reason(string key, string fallback) => key;

    /// <summary>One status line names why the page looks the way it does, never just a value.</summary>
    internal static string ComputeReason(
        NowVehicleSnapshot current,
        NowPlacementContext placement,
        IReadOnlySet<NowFeatureFlag> features)
    {
        if (current.IsLoading)
        {
            return Reason("loading", "loading status");
        }

        if (!current.IsSignedIn)
        {
            return Reason("not-signed-in", "not signed in status");
        }

        if (current.IsOffline)
        {
            return Reason("offline", "offline status");
        }

        if (current.IsCached)
        {
            return Reason("cached", "cached status");
        }

        if (features.Count == 0)
        {
            return Reason("switched-off", "switched off status");
        }

        var expected = new List<bool>();
        if (placement.Vehicle is { HasElectricRange: true })
        {
            expected.Add(!string.IsNullOrWhiteSpace(current.BatteryText));
            expected.Add(!string.IsNullOrWhiteSpace(current.RangeText));
            expected.Add(!string.IsNullOrWhiteSpace(current.ChargingStateText));
        }

        if (placement.Vehicle is { SupportsWeather: true }
            && features.Contains(NowFeatureFlag.VehicleWeather))
        {
            expected.Add(!string.IsNullOrWhiteSpace(current.WeatherTemperatureText));
        }

        if (placement.Vehicle is { HasElectricRange: true }
            && (features.Contains(NowFeatureFlag.VehicleHealth)
                || features.Contains(NowFeatureFlag.ExteriorStatus)))
        {
            expected.Add(!string.IsNullOrWhiteSpace(current.ReadinessText));
        }

        foreach (var (kind, card) in current.DetailCards ?? new Dictionary<NowCardKind, NowDetailCard>())
        {
            if (kind.PlacementAvailability(features, placement)
                is NowCardAvailability.Drawable or NowCardAvailability.NotReported)
            {
                expected.Add(card.HasReading);
            }
        }

        return FunctionalUxPresentation.ClassifyReadouts(expected) switch
        {
            FunctionalUxReadoutCompleteness.Complete => Reason("reported", "reported status"),
            FunctionalUxReadoutCompleteness.Partial => Reason("partial", "partial status"),
            _ => Reason("not-reported", "not reported status")
        };
    }
}
