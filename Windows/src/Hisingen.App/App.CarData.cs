using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

/// <summary>
/// Turns the car service's equipment, software, trip, connectivity and timer reads into the rows
/// and cards the pages draw. A member the car did not answer adds nothing.
/// </summary>
public sealed partial class App
{
    private PolestarCarData? CarDataOf(TripHistoryScope? scope) =>
        scope is { } selected && selected.Provider == PolestarProvider.ProviderName
            ? polestarProvider?.CarData(selected)
            : null;

    private static FactoryBuild WithEquipment(FactoryBuild build, PolestarCarData? data)
    {
        if (data is null)
        {
            return build;
        }

        var equipment = data.Equipment;
        return build with
        {
            Market = build.Market ?? equipment?.Market,
            DriveType = build.DriveType ?? equipment?.Drivetrain,
            GrossWeightKg = build.GrossWeightKg ?? equipment?.GrossWeightKg,
            SoftwareVersion = build.SoftwareVersion ?? equipment?.InstalledSoftwareVersion
                ?? (data.Software?.State == "Up to date" ? data.Software.Version : null)
        };
    }

    private static IEnumerable<SpecificationCategory> CategoriesWith(PolestarCarData? data, ReadingSnapshot? reading)
    {
        if (data?.Equipment is { } equipment)
        {
            yield return SpecificationCategory.Identity;
            yield return SpecificationCategory.Powertrain;
            if (equipment.ChargePort is not null || equipment.Doors is not null || equipment.DriverSide is not null)
            {
                yield return SpecificationCategory.Exterior;
            }

            if (equipment.Infotainment is not null || equipment.DigitalKey is not null)
            {
                yield return SpecificationCategory.Interior;
            }
        }

        if (data?.Software is not null || data?.Equipment?.InstalledSoftwareVersion is not null)
        {
            yield return SpecificationCategory.Ota;
        }

        if (data?.Connectivity is not null)
        {
            yield return SpecificationCategory.Connectivity;
        }

        if (data?.Health?.FailedLights is not null || data?.Equipment?.MonitoredLights is not null)
        {
            yield return SpecificationCategory.Lighting;
        }

        if (NowTelemetry.Warnings.Any(key => key.EndsWith("Warning", StringComparison.Ordinal)
                && NowTelemetry.Flag(reading, key) is not null))
        {
            yield return SpecificationCategory.Fluids;
        }

        if (data?.Trips is not null)
        {
            yield return SpecificationCategory.Identity;
        }
    }

    private IEnumerable<CarInfoCard> CarDataCards(PolestarCarData data, string source, DateTimeOffset? fetchedAt,
        double? fallbackOdometerKm, DateTimeOffset? fallbackOdometerAt)
    {
        var culture = CultureInfo.CurrentCulture;
        var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var rows = new List<CarInfoReading>();
        void Row(string key, string label, string? value, DateTimeOffset? at = null)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                rows.Add(new CarInfoReading(Localized(key, label), value, source, at ?? fetchedAt));
            }
        }

        CarInfoCard? Take(string id, string key, string title, string group, DateTimeOffset? at = null)
        {
            if (rows.Count == 0)
            {
                return null;
            }

            var card = new CarInfoCard(id, Localized(key, title), group, rows.ToArray(),
                new CarInfoProvenance(source, at ?? fetchedAt));
            rows.Clear();
            return card;
        }

        string? Distance(double? km) => km is { } value ? format.FormatDistance(value) : null;
        string? Speed(int? speed) => speed is { } value
            ? string.Format(culture, "{0:N0} {1}", format.DistanceUnit.ConvertedKm(value),
                format.DistanceUnit == DistanceUnit.Miles ? "mph" : "km/h") : null;
        string? Particles(int? value) => value is { } amount ? string.Format(culture, "{0} µg/m³", amount) : null;
        string? When(DateTimeOffset? at) => at?.ToLocalTime().ToString("g", culture);

        var cards = new List<CarInfoCard?>();
        if (data.Equipment is { } equipment)
        {
            Row("Car.Data.Motor", "Motor", equipment.Motor);
            Row("Car.Data.BatteryCapacity", "Battery capacity (factory record)",
                equipment.BatteryCapacityKwh is { } capacity ? string.Format(culture, "{0:0.#} kWh", capacity) : null);
            Row("Car.Data.DailyTarget", "Daily charge target",
                equipment.DailyChargeTarget is { } daily ? string.Format(culture, "{0} %", daily) : null);
            Row("Car.Data.PlugAndCharge", "Plug and charge", equipment.PlugAndCharge is { } plug
                ? Localized(plug ? "Car.Data.Yes" : "Car.Data.No", plug ? "Supported" : "Not supported") : null);
            cards.Add(Take("powertrain", "Car.Data.Powertrain", "Powertrain & Specs", "Specifications"));

            Row("Car.Data.Doors", "Doors", equipment.Doors?.ToString(culture));
            Row("Car.Data.ChargePort", "Charge port side", equipment.ChargePort);
            Row("Car.Data.DriverSide", "Driver side", equipment.DriverSide);
            cards.Add(Take("exterior", "Car.Data.Exterior", "Exterior & Styling", "Specifications"));

            Row("Car.Data.Infotainment", "Infotainment", equipment.Infotainment);
            Row("Car.Data.DigitalKey", "Digital key", equipment.DigitalKey);
            Row("Car.Data.Phones", "Compatible phones",
                equipment.CompatiblePhones is { Count: > 0 } phones ? string.Join(", ", phones) : null);
            cards.Add(Take("interior", "Car.Data.Interior", "Interior & Cabin", "Specifications"));
        }

        if (data.Software is { } software)
        {
            Row("Car.Data.Update", "Update", software.State);
            Row("Car.Data.UpdateVersion", "Update version", software.Version);
            Row("Car.Data.UpdateTitle", "Update name", software.Title == software.Version ? null : software.Title);
            Row("Car.Info.LastChecked", "Last checked", When(software.UpdatedAt), software.UpdatedAt);
            Row("Car.Data.Scheduled", "Scheduled", When(software.ScheduledAt));
            cards.Add(Take("software", "Car.Data.Software", "Software", "Service"));
        }

        if (data.Trips is { } trips)
        {
            var at = trips.ReportedAt;
            Row("Car.Info.Odometer", "Odometer", Distance(trips.OdometerKm ?? fallbackOdometerKm),
                trips.OdometerKm is null ? fallbackOdometerAt : at);
            Row("Car.Data.TripManual", "Manual trip", Distance(trips.ManualKm), at);
            Row("Car.Data.TripManualSpeed", "Manual trip average speed", Speed(trips.ManualSpeedKmH), at);
            Row("Car.Data.TripAutomatic", "Automatic trip", Distance(trips.AutomaticKm), at);
            Row("Car.Data.TripAutomaticSpeed", "Automatic trip average speed", Speed(trips.AutomaticSpeedKmH), at);
            Row("Car.Data.TripSinceCharge", "Since last charge", Distance(trips.SinceChargeKm), at);
            Row("Car.Data.TripSinceChargeSpeed", "Since charge average speed",
                Speed(trips.SinceChargeSpeedKmH), at);
            cards.Add(Take("trip-computer", "Car.Info.TripComputer", "Trip Computer & Odometer", "Specifications", at));
        }

        if (data.Connectivity is { } link)
        {
            Row("Car.Data.Connection", "Connection", link.State, link.UpdatedAt);
            Row("Car.Data.Network", "Network", link.Network, link.UpdatedAt);
            Row("Car.Data.Signal", "Signal", link.Signal, link.UpdatedAt);
            Row("Car.Data.Wake", "Last wake reason", link.WakeReason, link.UpdatedAt);
            cards.Add(Take("connectivity", "Car.Data.Connectivity", "Connectivity & Wake", "Access", link.UpdatedAt));
        }

        if (data.AirQuality is { } air)
        {
            var at = air.MeasuredAt;
            Row("Car.Data.AirIndex", "Air quality index", air.Index?.ToString(culture), at);
            Row("Car.Data.Pm25", "Cabin PM2.5", Particles(air.Pm25), at);
            Row("Car.Data.Pm10", "Cabin PM10", Particles(air.Pm10), at);
            Row("Car.Data.OutsidePm25", "Outside PM2.5", Particles(air.OutsidePm25), at);
            Row("Car.Data.Filter", "Filter remaining",
                air.FilterPercent is { } left ? string.Format(culture, "{0} %", left) : null, at);
            cards.Add(Take("air-quality", "Car.Data.Air", "CleanZone Air Quality", "Access", at));
        }

        if (data.ChargeLocations is { Count: > 0 } places)
        {
            if (PrivacyRedactionEnabled)
            {
                // The provider did report saved places. Privacy replaces their names with one
                // explicit withheld row instead of pretending the car reported nothing.
                rows.Add(new CarInfoReading(
                    Localized("Car.Info.SavedLocations", "Saved Charge Locations"),
                    Localized("Car.Info.Withheld", "Withheld"),
                    source, fetchedAt,
                    reason: Localized(
                        "Car.Info.RedactionWithheld", "Withheld — privacy redaction is on")));
            }
            else
            {
                var unnamed = Localized("Car.Data.UnnamedPlace", "Unnamed place");
                foreach (var place in places)
                {
                    var parts = new List<string>();
                    if (place.AmpLimit is { } amps)
                    {
                        parts.Add(string.Format(culture, "{0} A", amps));
                    }

                    if (place.MinimumCharge is { } minimum)
                    {
                        parts.Add(string.Format(culture, Localized("Car.Data.Minimum", "minimum {0} %"), minimum));
                    }

                    if (place.OptimisedCharging)
                    {
                        parts.Add(Localized("Car.Data.Optimised", "optimised charging"));
                    }

                    rows.Add(new CarInfoReading(place.Name ?? unnamed,
                        parts.Count == 0 ? Localized("Car.Data.Saved", "Saved") : string.Join(" · ", parts),
                        source, fetchedAt, isPrivate: true));
                }
            }

            cards.Add(Take("saved-charge-locations", "Car.Info.SavedLocations", "Saved Charge Locations", "Access"));
        }

        if (data.Health is { } health)
        {
            var at = health.ReportedAt;
            if (health.FailedLights is { } failed)
            {
                Row("Car.Data.Lamps", "Lamps", failed.Count == 0
                    ? Localized("Car.Data.NoLampFailure", "No failure reported")
                    : string.Join(", ", failed), at);
            }
            Row("Car.Data.LowVoltage", "12 V battery", health.LowVoltageWarning is { } low
                ? Localized(low ? "Car.Info.FluidWarning" : "Car.Info.FluidOk", low ? "Needs attention" : "No warning")
                : null, at);
            cards.Add(Take("lighting", "Car.Data.Lighting", "Lighting", "Specifications", at));
        }

        return cards.OfType<CarInfoCard>();
    }
}
