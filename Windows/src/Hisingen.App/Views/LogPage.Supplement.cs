using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.UI.Xaml;

namespace Hisingen.App.Views;

public sealed partial class LogPage
{
    private double? referenceCapacityKwh;

    /// <summary>
    /// Overlays the stored families and reader-owned trip facts onto the context the shell
    /// supplied. The Vin gate keeps a supplement read for one car from appearing under another.
    /// </summary>
    private void ApplySupplement(LogHistorySupplement? value)
    {
        if (value is null)
        {
            return;
        }

        // The supplement is built for the selected scope in the same read that supplies the
        // context VIN, so a missing context VIN adopts the supplement's. A different car's
        // supplement is still refused outright.
        if (string.IsNullOrWhiteSpace(context.Vin))
        {
            context.Vin = value.Vin;
        }
        else if (!string.Equals(value.Vin, context.Vin, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        hiddenTripIds.Clear();
        foreach (var id in value.HiddenTripIds)
        {
            hiddenTripIds.Add(id);
        }

        tripPurposes.Clear();
        foreach (var pair in value.TripPurposes)
        {
            tripPurposes[pair.Key] = pair.Value;
        }

        if (context.Observations.Count == 0)
        {
            context.Observations = value.Observations;
        }

        if (context.FuelFills.Count == 0)
        {
            context.FuelFills = value.FuelFills;
        }

        if (context.BatteryHealthReadings.Count == 0 && value.BatteryHealth.Count > 0)
        {
            context.BatteryHealthReadings = value.BatteryHealth;
        }

        if (context.Maintenance.Count == 0)
        {
            context.Maintenance = value.Maintenance;
        }

        if (value.ReferenceCapacityKwh is { } reference)
        {
            referenceCapacityKwh = reference;
        }

        if (value.Coverage is { } coverage)
        {
            context.Coverage = coverage;
            context.DataConfidenceNote ??= coverage.ConfidenceNote;
        }

        if (context.AirQualityReadings.Count == 0)
        {
            context.AirQualityReadings = value.AirQuality ?? [];
        }

        if (context.TyrePressureReadings.Count == 0)
        {
            context.TyrePressureReadings = value.TyrePressures ?? [];
        }

        if (context.BatteryLevels.Count == 0)
        {
            context.BatteryLevels = value.BatteryLevels ?? [];
        }

        if (context.SoftwareChanges.Count == 0)
        {
            context.SoftwareChanges = value.SoftwareChanges ?? [];
        }

        if (context.SavedLocations.Count == 0)
        {
            context.SavedLocations = value.SavedLocations ?? [];
        }

        if (context.EnergyBreakdowns.Count == 0)
        {
            context.EnergyBreakdowns = value.EnergyBreakdowns ?? [];
        }
    }

    /// <summary>
    /// Finds the newest stored supplement after a refresh. The page never reads SQLite itself;
    /// the host builds this during its background history read.
    /// </summary>
    private static LogHistorySupplement? CurrentSupplement() =>
        (Application.Current as App)?.CurrentLogHistorySupplement;

    private void PersistTripHidden(string tripId, bool hidden) =>
        (Application.Current as App)?.PersistTripHidden(tripId, hidden);

    private void PersistTripPurpose(string tripId, string? purpose) =>
        (Application.Current as App)?.PersistTripPurpose(tripId, purpose);
}
