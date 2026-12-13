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
            FuelType = build.FuelType ?? equipment?.Motor,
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

    private IEnumerable<CarInfoCard> CarDataCards(
        PolestarCarData data,
        ReadingSnapshot? reading,
        string source,
        DateTimeOffset? fetchedAt,
        double? fallbackOdometerKm,
        DateTimeOffset? fallbackOdometerAt,
        IReadOnlyList<CarConnectivitySample>? connectivityHistory,
        IReadOnlyList<CarAirQualitySample>? airHistory)
    {
        var culture = CultureInfo.CurrentCulture;
        var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var rows = new List<CarInfoReading>();
        void Row(string key, string label, string? value, DateTimeOffset? at = null, bool warning = false)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                rows.Add(new CarInfoReading(
                    Localized(key, label), value, source, at ?? fetchedAt, isWarning: warning));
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
        double? FilterLifeEstimate(IReadOnlyList<CarAirQualitySample>? history)
        {
            var points = (history ?? [])
                .Where(sample => sample.FilterPercent is >= 0 and <= 100)
                .OrderBy(sample => sample.At)
                .ToArray();
            if (points.Length < 2 || points[0].FilterPercent is not { } first ||
                points[^1].FilterPercent is not { } last)
            {
                return null;
            }

            var span = (points[^1].At - points[0].At).TotalDays;
            var drop = first - last;
            if (span < 1 || drop <= 0)
            {
                return null;
            }

            var perDay = drop / span;
            return perDay > 0 ? last / perDay : null;
        }

        var cards = new List<CarInfoCard?>();
        if (data.Equipment is { } equipment)
        {
            Row("Car.Data.Motor", "Motor / fuel", equipment.Motor);
            Row("Car.Data.BatteryCapacity", "Battery capacity (factory record)",
                equipment.BatteryCapacityKwh is { } capacity ? string.Format(culture, "{0:0.#} kWh", capacity) : null);
            Row("Car.Data.ChargePort", "Charge port reference", equipment.ChargePort);
            Row("Car.Data.ContentCodes", "Factory content codes",
                equipment.ContentCodes is { Count: > 0 } codes ? string.Join(" · ", codes) : null);
            Row("Car.Data.DailyTarget", "Daily charge target",
                equipment.DailyChargeTarget is { } daily ? string.Format(culture, "{0} %", daily) : null);
            Row("Car.Data.PlugAndCharge", "Plug and charge", equipment.PlugAndCharge is { } plug
                ? Localized(plug ? "Car.Data.Yes" : "Car.Data.No", plug ? "Supported" : "Not supported") : null);
            cards.Add(Take("powertrain", "Car.Data.Powertrain", "Powertrain & Specs", "Specifications"));

            Row("Car.Data.Doors", "Doors", equipment.Doors?.ToString(culture));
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
            var installed = software.InstalledVersion
                ?? (software.RawState is null or 0 or 9 ? software.Version : null);
            var available = software.LatestAvailableVersion
                ?? (software.RawState is null or 0 or 9 ? null : software.Version);
            var failed = software.State.Contains("fail", StringComparison.OrdinalIgnoreCase)
                || software.State.Contains("abort", StringComparison.OrdinalIgnoreCase);
            Row("Car.Data.InstalledVersion", "Installed version", installed);
            Row("Car.Data.AvailableVersion", "Available version", available, warning: true);
            Row("Car.Data.UpdateAvailable", "Newer version available",
                available is not null
                && !string.Equals(available, installed, StringComparison.OrdinalIgnoreCase)
                    ? Localized("Car.Data.Yes", "Yes")
                    : null,
                warning: true);
            Row("Car.Data.Update", "Update state", software.State, warning: failed);
            Row("Car.Data.UpdateTitle", "Update name",
                software.Title == software.Version ? null : software.Title);
            if (software.ScheduledAt is { } scheduled)
            {
                var by = software.ScheduleSetBy switch
                {
                    1 => Localized("Car.Data.SetByApp", "App"),
                    2 => Localized("Car.Data.SetByCar", "Car display"),
                    3 => Localized("Car.Data.SetByCloud", "Cloud"),
                    _ => null
                };
                Row("Car.Data.Scheduled", "Install scheduled",
                    by is null ? When(scheduled) : $"{When(scheduled)} ({by})", scheduled);
            }

            Row("Car.Data.ScheduleMinutes", "Installs in",
                software.ScheduleRelativeMinutes is > 0 and { } minutes
                    ? string.Format(culture, Localized("Car.Info.Minutes", "{0:0} min"), minutes) : null);
            Row("Car.Data.InstallDuration", "Estimated install time",
                software.EstimatedInstallDurationSeconds is > 0 and { } seconds
                    ? string.Format(culture, Localized("Car.Data.Minutes", "{0:0} min"), seconds / 60d) : null);
            Row("Car.Data.BuildCode", "Build code", software.QbCode);
            Row("Car.Data.Originator", "Originator", software.Originator);
            Row("Car.Data.SoftwareSummary", "Summary", software.ShortDescription);
            Row("Car.Info.LastChecked", "Status reported", When(software.UpdatedAt), software.UpdatedAt);
            // Raw software fields are appended once by CarInfoBuilder.SoftwareRawFields; copying
            // them into the card as well would render every raw row twice on Car.

            cards.Add(Take("software", "Car.Data.Software", "Software", "Service"));
        }

        if (data.Trips is { } trips)
        {
            var at = trips.ReportedAt;
            var odometer = Number(reading, VolvoProvider.OdometerKey, "odometer") ?? trips.OdometerKm ?? fallbackOdometerKm;
            var manualSpeed = trips.ManualSpeedKmH
                ?? (Number(reading, "averageSpeedKmh") is { } manualAverage ? (int)manualAverage : null);
            var automaticSpeed = trips.AutomaticSpeedKmH
                ?? (Number(reading, "averageSpeedAutomaticKmh") is { } automaticAverage
                    ? (int)automaticAverage : null);
            Row("Car.Info.Odometer", "Total distance",
                odometer is { } km
                    ? format.FormatDistance(km, decimals: Math.Abs(km - Math.Round(km)) > 0.05 ? 1 : 0)
                    : null,
                trips.OdometerKm is null ? fallbackOdometerAt : at);
            Row("Car.Data.TripManual", "Trip meter (TM)", Distance(trips.ManualKm), at);
            Row("Car.Data.TripManualSpeed", "Average speed (TM)", Speed(manualSpeed), at);
            Row("Car.Data.TripAutomatic", "Automatic trip (AT)", Distance(trips.AutomaticKm), at);
            Row("Car.Data.TripAutomaticSpeed", "Average speed (AT)", Speed(automaticSpeed), at);
            Row("Car.Data.TripSinceCharge", "Since last charge", Distance(trips.SinceChargeKm), at);
            Row("Car.Data.TripSinceChargeSpeed", "Average speed (charge)",
                Speed(trips.SinceChargeSpeedKmH), at);
            Row("Car.Data.TripElectric", "Electric driving", Distance(Number(reading, "electricDistanceKm")), at);
            Row("Car.Data.TripFuel", "Combustion driving", Distance(Number(reading, "fuelDistanceKm")), at);
            Row("Car.Data.TripRegenerated", "Regenerated energy",
                Number(reading, "regeneratedEnergyKwh") is { } regen
                    ? string.Format(culture, "{0:0.00} kWh", regen) : null, at);
            Row("Car.Data.TripAverage", "Average speed",
                Number(reading, "averageSpeedKmh") is { } overall
                    ? Speed((int)Math.Round(overall)) : null, at);
            cards.Add(Take("trip-computer", "Car.Info.TripComputer", "Trip Computer & Odometer", "Specifications", at));
        }

        if (data.Connectivity is { } link)
        {
            Row("Car.Data.UsageMode", "Vehicle mode",
                CarConnectivityText.UsageMode(link.UsageMode, Localized), link.UpdatedAt);
            Row("Car.Data.Availability", "Availability",
                Number(reading, NowTelemetry.VehicleAvailable) switch
                {
                    1d => Localized("Car.Data.ModeAvailable", "Available"),
                    0d => Localized("Car.Data.ModeUnavailable", "Unavailable / asleep"),
                    _ => null
                }, link.UpdatedAt);
            if (!string.IsNullOrWhiteSpace(link.State)
                && !string.Equals(link.State, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                Row("Car.Data.Connection", "Reported connection", link.State, link.UpdatedAt);
            }
            Row("Car.Data.Network", "Network", link.Network, link.UpdatedAt);
            Row("Car.Data.Signal", "Signal bars",
                link.SignalBars is >= 0 and <= 4 and { } bars ? $"{bars}/4" : null, link.UpdatedAt);
            Row("Car.Data.SignalStrength", "Signal strength",
                string.Equals(link.Signal, "Unknown", StringComparison.OrdinalIgnoreCase) ? null : link.Signal,
                link.UpdatedAt);
            Row("Car.Data.Wake", "Awake because", link.WakeReason, link.UpdatedAt);
            Row("Car.Data.ConnectivityHint", "Connection hint",
                link.State switch
                {
                    "Connected" => Localized("Car.Data.ConnectedHint",
                        "A reported connection does not guarantee that the car can accept a command immediately."),
                    "Disconnected" or "Unavailable" => Localized("Car.Data.OfflineHint",
                        "The car is not currently reachable; a command may wait until it wakes."),
                    _ => null
                }, link.UpdatedAt);
            if (connectivityHistory is { Count: >= 2 })
            {
                var recent = connectivityHistory
                    .Where(sample => sample.SignalBars is >= 0 and <= 4)
                    .Take(12)
                    .ToArray();
                if (recent.Length >= 2)
                {
                    Row("Car.Data.SignalHistory", "Recent signal history",
                        string.Join(" · ", recent.Select(sample => sample.SignalBars!.Value.ToString(culture))));
                }

                var wakes = connectivityHistory
                    .Select(sample => sample.WakeReason)
                    .Where(reason => !string.IsNullOrWhiteSpace(reason))
                    .GroupBy(reason => reason!, StringComparer.CurrentCulture)
                    .OrderBy(group => group.Key, StringComparer.CurrentCulture)
                    .Select(group => $"{group.Key} ×{group.Count()}")
                    .ToArray();
                if (wakes.Length > 0)
                {
                    Row("Car.Data.RecentWakes", "Recent wake reasons", string.Join(" · ", wakes));
                }
            }

            cards.Add(Take("connectivity", "Car.Data.Connectivity", "Connectivity & Wake", "Access", link.UpdatedAt));
        }

        if (data.AirQuality is { } air)
        {
            var at = air.MeasuredAt;
            var aqi = air.Index;
            var band = aqi switch
            {
                <= 50 => Localized("Car.Data.AqiGood", "Good"),
                <= 100 => Localized("Car.Data.AqiModerate", "Moderate"),
                > 100 => Localized("Car.Data.AqiUnhealthy", "Unhealthy"),
                _ => null
            };
            Row("Car.Data.AirIndex", "Air quality index",
                aqi is { } index ? $"{index} AQI" + (band is null ? string.Empty : $" ({band})") : null,
                at, warning: aqi > 100);
            Row("Car.Data.Pm25", "Cabin PM2.5", Particles(air.Pm25), at);
            Row("Car.Data.Pm10", "Cabin PM10", Particles(air.Pm10), at);
            Row("Car.Data.OutsidePm25", "Outside PM2.5", Particles(air.OutsidePm25), at);
            Row("Car.Data.PurifierDelta", "Purifier effect",
                air is { OutsidePm25: { } outside, Pm25: { } cabin } && outside > cabin
                    ? string.Format(culture,
                        Localized("Car.Data.PurifierDeltaValue", "{0} µg/m³ PM2.5 removed"), outside - cabin)
                    : air is { OutsidePm25: not null, Pm25: not null }
                        ? Localized("Car.Data.PurifierNoDelta", "No measurable reduction")
                        : null, at);
            Row("Car.Data.CleaningState", "Cleaning state", air.CleaningState, at,
                warning: string.Equals(air.CleaningState, "Pending", StringComparison.Ordinal));
            Row("Car.Data.CleaningRuntime", "Purification time left",
                air.RuntimeRemainingMinutes is > 0 and { } runtime
                    ? string.Format(culture, Localized("Car.Info.Minutes", "{0:0} min"), runtime) : null, at);
            Row("Car.Data.CleaningStarted", "Cycle started", When(air.StartedAt), air.StartedAt);
            Row("Car.Data.CleaningEnds", "Cycle ends", When(air.EndingAt), air.EndingAt);
            Row("Car.Data.CleaningReason", "Started by", air.StartReason switch
            {
                1 => Localized("Car.Data.StartedByCar", "Car"),
                2 => Localized("Car.Data.StartedByApp", "App"),
                3 => Localized("Car.Data.StartedByTimer", "Timer"),
                4 => Localized("Car.Data.StartedByKeep", "Keep climate"),
                _ => null
            }, at);
            Row("Car.Data.LastCycle", "Last cycle", air.LastCycleValid switch
            {
                true => Localized("Car.Data.CycleComplete", "Completed normally"),
                false => Localized("Car.Data.CycleIncomplete", "Did not complete"),
                _ => null
            }, at, warning: air.LastCycleValid == false);
            Row("Car.Data.CleaningError", "Purifier status", air.ErrorKind switch
            {
                1 => Localized("Car.Data.CleaningErrorGeneric", "Error reported"),
                2 => Localized("Car.Data.CleaningErrorInterrupted", "Cycle interrupted"),
                _ => null
            }, at, warning: air.ErrorKind is > 0);
            Row("Car.Data.Filter", "HEPA filter remaining",
                air.FilterPercent is { } left ? string.Format(culture, "{0} %", left) : null, at,
                warning: air.FilterPercent is < 20);
            if (FilterLifeEstimate(airHistory) is { } life)
            {
                Row("Car.Data.FilterLife", "Filter replacement (estimate)",
                    string.Format(culture,
                        Localized("Car.Data.FilterLifeValue", "≈ {0} days"), (int)Math.Round(life)));
            }

            // Raw fields are appended once by CarInfoBuilder.AirQualityRawFields, not copied
            // into the decoded card as well.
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
