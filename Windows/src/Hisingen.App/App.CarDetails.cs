using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>
    /// What Car shows beyond the factory build: the render, the odometer, stored history, the
    /// provider's advertised capabilities and the service, warranty and battery records. Every
    /// member is supplied only when a store or provider actually answered.
    /// </summary>
    private Views.Car.CarInfoDetails? CarDetailsOf(
        TripHistoryScope? scope, ReadingSnapshot? reading, string source)
    {
        if (scope is null)
        {
            return null;
        }

        DateTimeOffset? reportedAt = Number(reading, "reportedAtUnixSeconds") is { } seconds
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
            : reading?.FetchedAt;
        var provenance = new Views.Car.CarInfoProvenance(source, reportedAt);
        var cards = new List<Views.Car.CarInfoCard>();
        var carData = CarDataOf(scope);
        var format = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var odometer = Number(reading, VolvoProvider.OdometerKey) ?? carData?.Trips?.OdometerKm;
        if (carData is not null)
        {
            cards.AddRange(CarDataCards(carData, source, reading?.FetchedAt, odometer, reportedAt));
        }

        if (carData?.Trips is null && odometer is { } distance)
        {
            var label = Localized("Car.Info.Odometer", "Odometer");
            cards.Add(new Views.Car.CarInfoCard(
                "trip-computer", label, "Specifications",
                new[]
                {
                    new Views.Car.CarInfoReading(
                        label, format.FormatDistance(distance, decimals: 0),
                        source, reportedAt)
                },
                provenance));
        }

        var image = CarImageOf(scope);
        var enabled = EnabledFeaturesOf();
        if (enabled.Contains(AppFeatures.Id(AppFeature.ExteriorStatus)))
        {
            var openings = OpeningsCardOf(reading, source);
            if (openings is not null)
            {
                cards.Add(openings);
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.TyreAndWarnings)))
        {
            var tyresAt = ReadingTime(reading, "healthReportedAtUnixSeconds");
            var tyres = NowTelemetry.Wheels.Select(wheel => (Wheel: wheel, Value: TyreValue(reading, wheel)))
                .Where(item => item.Value is not null)
                .Select(item => new Views.Car.CarInfoReading(PositionText(item.Wheel), item.Value, source,
                    tyresAt, key: item.Wheel))
                .ToArray();
            if (tyres.Length > 0)
            {
                cards.Add(new Views.Car.CarInfoCard("tyres", Localized("NowTyresHeading", "Tyre status"),
                    "Access", tyres));
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleLocation))
            && Number(reading, "latitude") is >= -90 and <= 90
            && Number(reading, "longitude") is >= -180 and <= 180)
        {
            var label = Localized("NowLocationHeading", "Parking location");
            if (PrivacyRedactionEnabled)
            {
                // The reader asked for privacy. The car may well have a position, but this page
                // says it is withheld rather than claiming the provider did not report it.
                cards.Add(new Views.Car.CarInfoCard("parking", label, "Access",
                    new[]
                    {
                        new Views.Car.CarInfoReading(
                            Localized("Car.Info.GpsCoordinates", "GPS coordinates"),
                            Localized("Car.Info.Withheld", "Withheld"),
                            reason: Localized(
                                "Car.Info.RedactionWithheld", "Withheld — privacy redaction is on"))
                    },
                    provenance));
            }
            else if (Number(reading, "latitude") is { } latitude
                     && Number(reading, "longitude") is { } longitude)
            {
                var at = ReadingTime(reading, NowTelemetry.LocationReportedAt);
                var rows = new List<Views.Car.CarInfoReading>();
                if (ParkingAddressFor(scope, reading) is { } address)
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized("Car.Info.Address", "Address"), address,
                        Localized("Car.Info.OpenStreetMap", "OpenStreetMap"), at, isPrivate: true));
                }

                rows.Add(new Views.Car.CarInfoReading(
                    Localized("Car.Info.GpsCoordinates", "GPS coordinates"),
                    $"{latitude:0.00000}, {longitude:0.00000}", source, at, isPrivate: true));
                if (at is not null)
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized("Car.Info.Observed", "Observed"), WhenOf(at), source, at));
                }

                var parking = CarTelemetry.Parking(reading?.Values);
                if (parking.SpeedKmh is > 0 and { } speed)
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized("Car.Info.Speed", "Speed"), SpeedText(speed, format), source, at));
                }

                if (parking.AltitudeMeters is { } altitude)
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized("Car.Info.Altitude", "Altitude"),
                        string.Format(CultureInfo.CurrentCulture,
                            Localized("Car.Info.Meters", "{0:0} m"), altitude), source, at));
                }

                if (parking.AccuracyMeters is { } accuracy)
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized("Car.Info.GpsAccuracy", "GPS accuracy"),
                        string.Format(CultureInfo.CurrentCulture,
                            Localized("Car.Info.AccuracyMeters", "±{0:0} m"), accuracy), source, at));
                }

                if (parking.HeadingDegrees is { } heading)
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized("Car.Info.VehicleHeading", "Vehicle heading"),
                        string.Format(CultureInfo.CurrentCulture,
                            Localized("Car.Info.Heading", "{0} ({1:0}°)"),
                            CarTelemetry.Cardinal(heading), heading), source, at));
                }

                cards.Add(new Views.Car.CarInfoCard("parking", label, "Access", rows,
                    link: VehicleMapUri(latitude, longitude))
                {
                    Latitude = latitude,
                    Longitude = longitude
                });
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleHealth)) && FluidsCardOf(reading, source) is { } fluids)
        {
            cards.Add(fluids);
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleWeather))
            && WeatherCardOf(reading, source, format) is { } weather)
        {
            cards.Add(weather);
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.ClimateStatus))
            && ClimateCardOf(reading, source, format) is { } climate)
        {
            cards.Add(climate);
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.BatteryDiagnostics))
            && BatteryDiagnosticsCardOf(reading, source) is { } diagnostics)
        {
            cards.Add(diagnostics);
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleHealth))
            && BrakesCardOf(reading, source) is { } brakes)
        {
            cards.Add(brakes);
        }

        var sessions = CarSessionsOf(scope);
        var trips = CarTripsOf(scope);
        var batteryHistory = CarBatteryHistoryOf(scope);
        var batteryHealth = CarBatteryHealthOf(scope, reading, carData, batteryHistory);
        if (CarActivityCardOf(sessions, trips, source, format) is { } activity)
        {
            cards.Add(activity);
        }

        if (ProviderScopeCardOf(scope, carData, source, reading) is { } providerScope)
        {
            cards.Add(providerScope);
        }

        var advertised = carData?.Equipment?.AdvertisedCapabilities;
        if (advertised is null && providers?.Fleet.Selected is { } selectedCar
            && selectedCar.Scope == scope)
        {
            advertised = VolvoAdvertisedCapabilities(selectedCar.VolvoCapabilities);
        }

        return new Views.Car.CarInfoDetails
        {
            RatedBatteryCapacityKwh = carData?.Equipment?.BatteryCapacityKwh,
            ConfiguredUsableBatteryCapacityKwh = preferences is { } specificationStore
                ? VehiclePreferenceStore.Specification(specificationStore, scope.Vin).Capacity : null,
            Service = ServiceOf(reading, carData,
                scope.Provider == ProviderRegistry.VolvoProviderName ? volvoProvider?.Details(scope.Vin) : null),
            ServiceSamples = CarServiceSamplesOf(scope, reading, odometer),
            Warranty = WarrantyOf(scope, odometer),
            BatteryHealth = batteryHealth,
            BatteryHistory = batteryHistory,
            HealthState = providers?.Fleet.Selected is { } picked && picked.Scope == scope
                ? HealthStateOf(picked, reading) : null,
            ActivityState = cards.Any(card => string.Equals(card.Id, "activity", StringComparison.Ordinal))
                ? Views.Car.CarInfoState.Ready
                : Views.Car.CarInfoState.Empty,
            AdvertisedCapabilities = advertised,
            ReleaseNotes = carData?.Software?.ReleaseNotes,
            Cards = cards,
            Commands = CarCommandContextOf(scope, reading, carData, enabled),
            Provenance = provenance,
            LocationConsent = preferences?.Get(PreferenceKeys.PersistLocationHistory) ?? false,
            IsCharging = VehicleReadouts.ChargingStateOf(reading).IsActivelyCharging(),
            StudioImages = image is null ? null : new Dictionary<string, Uri> { ["exterior"] = image },
            HandoverSessions = sessions,
            HandoverTrips = trips,
            OdometerKm = odometer,
            LastReadingAt = reportedAt
        };
    }

    /// <summary>
    /// Projects the shared command authority for the three Car control cards. Capability answers
    /// and block reasons come from the authority; the reported lock, window and software state
    /// comes from this reading. No command is assumed because a reading happens to exist.
    /// </summary>
    private Views.Car.CarCommandContext? CarCommandContextOf(
        TripHistoryScope scope, ReadingSnapshot? reading, PolestarCarData? carData,
        IReadOnlySet<string> enabled)
    {
        if (commands is not { } authority)
        {
            return null;
        }

        var availability = new Dictionary<CommandCase, Views.Car.CarCommandAvailability>();
        var descriptions = commandRouter?.DescribeAll() ?? authority.DescribeAll();
        foreach (var item in descriptions)
        {
            // The authority clears its capability set when the global remote opt-in is off, so a
            // DeniedOptIn answer still describes a real entry point and must stay visible,
            // disabled, with its reason. A genuine capability refusal is not offered.
            var supported = item.CapabilityEnabled
                || item.BlockingStatus == CommandStatus.DeniedOptIn;
            availability[item.Case] = new Views.Car.CarCommandAvailability(
                item.Case, supported, !item.Blocked, item.Blocked ? item.Reason : null);
        }

        var features = new HashSet<AppFeature>();
        foreach (var id in enabled)
        {
            if (AppFeatures.Resolve(id) is { } feature)
            {
                features.Add(feature);
            }
        }

        var windows = NowTelemetry.Openings
            .Where(key => key.EndsWith("Window", StringComparison.Ordinal))
            .Select(key => NowTelemetry.Opening(reading, key))
            .ToArray();
        bool? windowsOpen = windows.Length == 0
            ? null
            : windows.Any(IsOpenState) ? true
            : windows.All(state => state == DomainOpeningState.Closed) ? false
            : null;
        var tailgate = NowTelemetry.Opening(reading, "tailgate");
        return new Views.Car.CarCommandContext
        {
            SignedIn = IsSignedIn(),
            HostAvailable = false,
            RemoteControlsOptedIn = authority.IsOptedIn(),
            VehicleIsVolvo = scope.Provider == ProviderRegistry.VolvoProviderName,
            EnabledFeatures = features,
            Commands = availability,
            IsLocked = NowTelemetry.Flag(reading, NowTelemetry.Locked),
            TailgateOpen = tailgate switch
            {
                DomainOpeningState.Open or DomainOpeningState.Ajar => true,
                DomainOpeningState.Closed => false,
                _ => null
            },
            WindowsOpen = windowsOpen,
            SoftwareState = carData?.Software?.State,
            SoftwareVersion = carData?.Software?.Version,
            SoftwareScheduledAt = carData?.Software?.ScheduledAt
        };
    }

    private static bool IsOpenState(DomainOpeningState state) =>
        state is DomainOpeningState.Open or DomainOpeningState.Ajar;

    /// <summary>The side-profile card: one keyed row per reported opening, with the central lock on the doors.</summary>
    private Views.Car.CarInfoCard? OpeningsCardOf(ReadingSnapshot? reading, string source)
    {
        var at = ReadingTime(reading, "openingsReportedAtUnixSeconds");
        var locked = NowTelemetry.Flag(reading, NowTelemetry.Locked);
        var rows = new List<Views.Car.CarInfoReading>();
        foreach (var key in NowTelemetry.Openings)
        {
            var state = OpeningText(NowTelemetry.Opening(reading, key));
            if (state is null)
            {
                continue;
            }

            var value = state;
            if (locked is { } centralLock
                && (key.EndsWith("Door", StringComparison.Ordinal) || key == "tailgate"))
            {
                value += " · " + (centralLock
                    ? Localized("Car.Info.Locked", "Locked")
                    : Localized("Car.Info.Unlocked", "Unlocked"));
            }

            rows.Add(new Views.Car.CarInfoReading(PositionText(key), value, source, at, key: key));
        }

        return rows.Count == 0
            ? null
            : new Views.Car.CarInfoCard("openings", Localized("NowOpeningsHeading", "Doors & openings"),
                "Access", rows, new Views.Car.CarInfoProvenance(source, at));
    }

    private Views.Car.CarInfoCard? WeatherCardOf(
        ReadingSnapshot? reading, string source, FormatPolicy format)
    {
        var at = ReadingTime(reading, "weatherReportedAtUnixSeconds");
        var temperature = Number(reading, NowTelemetry.AmbientTemperature,
            "ambientTemperature", "ambientTempC");
        if (temperature is null)
        {
            return null;
        }

        var rows = new List<Views.Car.CarInfoReading>
        {
            new(Localized("Car.Info.OutsideTemperature", "Outside temperature"),
                format.FormatTemperature(temperature.Value), source, at),
            new(Localized("Car.Info.Observed", "Observed"), WhenOf(at), source, at)
        };
        return new Views.Car.CarInfoCard("weather",
            Localized("Car.Info.AmbientConditions", "Ambient conditions"), "Access", rows,
            new Views.Car.CarInfoProvenance(source, at));
    }

    private Views.Car.CarInfoCard? ClimateCardOf(
        ReadingSnapshot? reading, string source, FormatPolicy format)
    {
        var at = ReadingTime(reading, NowTelemetry.ClimateReportedAt);
        var rows = new List<Views.Car.CarInfoReading>();
        if (NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey) is { } active)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.CabinClimate", "Cabin climate"),
                active ? Localized("Car.Info.ClimateRunning", "Running")
                    : Localized("Car.Info.ClimateOff", "Off"), source, at));
        }

        if (NowTelemetry.Number(reading, NowTelemetry.ClimateMinutes) is { } minutes)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.ClimateRemaining", "Climate time remaining"),
                string.Format(CultureInfo.CurrentCulture,
                    Localized("Car.Info.Minutes", "{0:0} min"), minutes), source, at));
        }

        if (NowTelemetry.Number(reading, NowTelemetry.ClimateRequestedTemperature) is { } requested)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.RequestedTemperature", "Requested temperature"),
                format.FormatTemperature(requested), source, at));
        }

        foreach (var (key, label) in new[]
        {
            (NowTelemetry.DriverSeatHeating, Localized("Car.Info.DriverSeatHeating", "Driver seat heating")),
            (NowTelemetry.SteeringWheelHeating, Localized("Car.Info.SteeringWheelHeating", "Steering wheel heating"))
        })
        {
            if (NowTelemetry.Number(reading, key) is { } level)
            {
                rows.Add(new Views.Car.CarInfoReading(label,
                    string.Format(CultureInfo.CurrentCulture,
                        Localized("Car.Info.Level", "Level {0:0}"), level), source, at));
            }
        }

        return rows.Count == 0
            ? null
            : new Views.Car.CarInfoCard("climate",
                Localized("Car.Info.CabinClimate", "Cabin climate"), "Access", rows,
                new Views.Car.CarInfoProvenance(source, at));
    }

    private Views.Car.CarInfoCard? BatteryDiagnosticsCardOf(ReadingSnapshot? reading, string source)
    {
        var at = ReadingTime(reading, "chargingReportedAtUnixSeconds")
            ?? ReadingTime(reading, "reportedAtUnixSeconds");
        var rows = new List<Views.Car.CarInfoReading>();
        if (Number(reading, VolvoProvider.BatteryChargeLevelKey, "battery") is { } battery)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.StateOfCharge", "State of charge"),
                string.Format(CultureInfo.CurrentCulture, "{0:0} %", battery), source, at));
        }

        if (Number(reading, "targetSoc", VolvoProvider.TargetChargeLevelKey) is { } target)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.ChargeTarget", "Charge target"),
                string.Format(CultureInfo.CurrentCulture, "{0:0} %", target), source, at));
        }

        if (Number(reading, "chargingPowerWatts") is { } watts)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.ChargingPower", "Charging power"),
                string.Format(CultureInfo.CurrentCulture, "{0:0.#} kW", watts / 1000), source, at));
        }

        AddReading(rows, reading, NowTelemetry.ChargingCurrent, Localized("Car.Info.ChargingCurrent", "Charging current"), "A", source, at);
        AddReading(rows, reading, NowTelemetry.ChargingVoltage, Localized("Car.Info.ChargingVoltage", "Charging voltage"), "V", source, at);
        if (Number(reading, "minutesToFull") is { } minutes)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.TimeToFull", "Time to full"),
                string.Format(CultureInfo.CurrentCulture,
                    Localized("Car.Info.Minutes", "{0:0} min"), minutes), source, at));
        }

        return rows.Count == 0
            ? null
            : new Views.Car.CarInfoCard("battery-diagnostics",
                Localized("Car.Info.BatteryDiagnostics", "Battery diagnostics"), "Battery", rows,
                new Views.Car.CarInfoProvenance(source, at));
    }

    private static void AddReading(
        ICollection<Views.Car.CarInfoReading> rows, ReadingSnapshot? reading, string key,
        string label, string unit, string source, DateTimeOffset? at)
    {
        if (NowTelemetry.Number(reading, key) is { } value)
        {
            rows.Add(new Views.Car.CarInfoReading(label,
                string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", value, unit), source, at));
        }
    }

    /// <summary>
    /// Brake-pad rows from the values the providers decode: a wear percentage when one exists, or
    /// the Volvo OK/LOW status the brake read returns. No threshold is invented for a missing state.
    /// </summary>
    private Views.Car.CarInfoCard? BrakesCardOf(ReadingSnapshot? reading, string source)
    {
        var at = ReadingTime(reading, "healthReportedAtUnixSeconds");
        var rows = new List<Views.Car.CarInfoReading>();
        void AddPad(string percentKey, string statusKey, string label)
        {
            string? value = NowTelemetry.Number(reading, percentKey) is { } percent
                ? string.Format(CultureInfo.CurrentCulture,
                    Localized("Car.Info.BrakePadRemaining", "{0:0} % remaining"), percent)
                : CarTelemetry.BrakePad(NowTelemetry.Number(reading, statusKey)) switch
                {
                    CarBrakePadState.Normal => Localized("Car.Info.BrakePadNormal", "Normal"),
                    CarBrakePadState.Low => Localized("Car.Info.BrakePadLow", "Low"),
                    _ => null
                };
            if (value is not null)
            {
                rows.Add(new Views.Car.CarInfoReading(label, value, source, at));
            }
        }

        AddPad("frontBrakePadPercent", CarTelemetry.FrontBrakePadStatusKey,
            Localized("Car.Info.FrontBrakePads", "Front brake pads"));
        AddPad("rearBrakePadPercent", CarTelemetry.RearBrakePadStatusKey,
            Localized("Car.Info.RearBrakePads", "Rear brake pads"));

        return rows.Count == 0
            ? null
            : new Views.Car.CarInfoCard("brakes",
                Localized("Car.Info.BrakePads", "Brake pads"), "Specifications", rows,
                new Views.Car.CarInfoProvenance(source, at));
    }

    private string WhenOf(DateTimeOffset? at) => at is { } value
        ? value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : Localized("Car.Info.NotReported", "Not reported");

    /// <summary>The location speed follows the saved distance unit; the row is only drawn above zero.</summary>
    private static string SpeedText(double kilometresPerHour, FormatPolicy format) =>
        format.DistanceUnit == DistanceUnit.Miles
            ? string.Format(CultureInfo.CurrentCulture,
                "{0:0} mph", kilometresPerHour / 1.609344)
            : string.Format(CultureInfo.CurrentCulture,
                "{0:0} km/h", kilometresPerHour);

    /// <summary>The Volvo energy-capability answers as the same domain flags the Car card draws.</summary>
    private static IReadOnlyDictionary<VehicleCapability, bool>? VolvoAdvertisedCapabilities(
        IReadOnlyDictionary<string, VolvoCapabilityFlag>? flags)
    {
        if (flags is not { Count: > 0 })
        {
            return null;
        }

        var map = new Dictionary<string, VehicleCapability>(StringComparer.Ordinal)
        {
            ["batteryChargeLevel"] = VehicleCapability.BatteryChargeLevel,
            ["electricRange"] = VehicleCapability.ElectricRange,
            ["chargerConnectionStatus"] = VehicleCapability.ChargerConnectionStatus,
            ["chargingStatus"] = VehicleCapability.ChargingSystemStatus,
            ["chargingType"] = VehicleCapability.ChargingType,
            ["chargerPowerStatus"] = VehicleCapability.ChargerPowerStatus,
            ["chargingPower"] = VehicleCapability.ChargingPower,
            ["chargingCurrentLimit"] = VehicleCapability.ChargingCurrentLimit,
            ["estimatedChargingTimeToTargetBatteryChargeLevel"] =
                VehicleCapability.EstimatedChargingTimeToTarget,
            ["targetBatteryChargeLevel"] = VehicleCapability.ChargeTarget
        };
        var advertised = new Dictionary<VehicleCapability, bool>();
        foreach (var (key, flag) in flags)
        {
            if (flag.IsSupported is { } supported && map.TryGetValue(key, out var capability))
            {
                advertised[capability] = supported;
            }
        }

        return advertised.Count > 0 ? advertised : null;
    }

    /// <summary>The provider's own advertised capability flags, plus its three-state Volvo answers.</summary>
    private Views.Car.CarInfoCard? ProviderScopeCardOf(
        TripHistoryScope scope, PolestarCarData? carData, string source, ReadingSnapshot? reading)
    {
        var rows = new List<Views.Car.CarInfoReading>
        {
            new(Localized("Car.Info.Provider", "Provider"), source, source, reading?.FetchedAt),
            new(Localized("Car.Info.DataSource", "Data source"), source, source, reading?.FetchedAt)
        };
        if (carData?.Equipment?.AdvertisedCapabilities is { Count: > 0 } advertised)
        {
            var supported = advertised.Count(entry => entry.Value);
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.AdvertisedCapabilities", "Advertised capabilities"),
                string.Format(CultureInfo.CurrentCulture,
                    Localized("Car.Info.CapabilityCount", "{0} supported · {1} not reported"),
                    supported, advertised.Count - supported),
                source, reading?.FetchedAt));
        }

        if (providers?.Fleet.Selected is { } selected && selected.Scope == scope
            && selected.VolvoCapabilities is { Count: > 0 } volvo)
        {
            var supported = volvo.Values.Count(flag => flag.Status == VolvoCapabilityStatus.Supported);
            var unavailable = volvo.Values.Count(flag => flag.Status == VolvoCapabilityStatus.Unavailable);
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.VolvoCapabilities", "Volvo capability flags"),
                string.Format(CultureInfo.CurrentCulture,
                    Localized("Car.Info.CapabilityCount", "{0} supported · {1} not reported"),
                    supported, unavailable),
                source, reading?.FetchedAt));
        }

        return new Views.Car.CarInfoCard("provider-scope",
            Localized("Car.Info.ProviderScope", "Provider Access & Scope"), "Access", rows,
            new Views.Car.CarInfoProvenance(source, reading?.FetchedAt));
    }

    /// <summary>Stored charging sessions for the handover folder; location names are ignored.</summary>
    private IReadOnlyList<CarHandoverSession> CarSessionsOf(TripHistoryScope scope)
    {
        if (history is null)
        {
            return [];
        }

        try
        {
            return history.Read(scope, HistoryKind.ChargingSession, limit: 100)
                .Select(record =>
                {
                    using var document = JsonDocument.Parse(record.Payload);
                    var root = document.RootElement;
                    var started = Instant(root, "startedAt") ?? record.RecordedAt;
                    var ended = Instant(root, "endedAt");
                    return new CarHandoverSession(
                        String(root, "id") ?? record.Id.ToString(CultureInfo.InvariantCulture),
                        started,
                        ended > started ? ended : null,
                        Number(root, "energyKwh", "energyKWh", "energy") ?? 0,
                        Number(root, "peakPowerKw"),
                        Number(root, "startSoc", "startBatteryPercent"),
                        Number(root, "endSoc", "endBatteryPercent"),
                        Number(root, "storedCost", "cost"),
                        String(root, "currencySymbol") ?? String(root, "currency"));
                })
                .ToArray();
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return [];
        }
    }

    private IReadOnlyList<DetectedTrip> CarTripsOf(TripHistoryScope scope)
    {
        try
        {
            return trips?.ReadTrips(scope, limit: 100) ?? [];
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return [];
        }
    }

    private IReadOnlyList<ServiceOdometerSample> CarServiceSamplesOf(
        TripHistoryScope scope, ReadingSnapshot? reading, double? currentOdometer)
    {
        var samples = new List<ServiceOdometerSample>();
        if (history is not null)
        {
            try
            {
                foreach (var record in history.Read(scope, HistoryKind.ConsumptionUnit, limit: 500))
                {
                    using var document = JsonDocument.Parse(record.Payload);
                    var root = document.RootElement;
                    if (Instant(root, "fetchedAt") is { } at
                        && root.TryGetProperty("values", out var values)
                        && Number(values, "odometerKm") is { } odometer)
                    {
                        samples.Add(new ServiceOdometerSample(at, odometer));
                    }
                }
            }
            catch (Exception exception) when (exception is JsonException or IOException)
            {
                // An unreadable sample row simply contributes no forecast.
            }
        }

        if (currentOdometer is { } current && reading is not null)
        {
            samples.Add(new ServiceOdometerSample(reading.Value.FetchedAt, current));
        }

        return samples.OrderBy(sample => sample.Timestamp).ToArray();
    }

    private IReadOnlyList<BatteryHealthRecord> CarBatteryHistoryOf(TripHistoryScope scope)
    {
        if (history is null)
        {
            return [];
        }

        try
        {
            return history.Read(scope, HistoryKind.Health, limit: 200)
                .Select(record =>
                {
                    using var document = JsonDocument.Parse(record.Payload);
                    var root = document.RootElement;
                    var soh = Number(root, "stateOfHealthPct", "soh", "stateOfHealthPercent");
                    return soh is { } value
                        ? new BatteryHealthRecord(record.Id, record.RecordedAt, value, scope.Vin,
                            Number(root, "odometerKm") ?? 0,
                            Number(root, "degradationPct", "degradation"),
                            Number(root, "effectiveUsableKwh", "usableBatteryCapacityKwh"),
                            String(root, "measurementSource") ?? String(root, "source"))
                        : null;
                })
                .OfType<BatteryHealthRecord>()
                .OrderByDescending(record => record.Timestamp)
                .ToArray();
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return [];
        }
    }

    private BatteryHealthEstimate? CarBatteryHealthOf(
        TripHistoryScope scope, ReadingSnapshot? reading, PolestarCarData? carData,
        IReadOnlyList<BatteryHealthRecord> historyRecords)
    {
        if (providers?.Fleet.Selected is not { } vehicle || vehicle.Scope != scope)
        {
            return null;
        }

        var state = HealthStateOf(vehicle, reading);
        if (state is null)
        {
            return null;
        }

        var specification = preferences is { } store
            ? VehiclePreferenceStore.Specification(store, scope.Vin)
            : (Capacity: (double?)null, Range: (double?)null);
        var overrides = new VehicleSpecificationOverride(specification.Capacity, specification.Range);
        if (BatteryHealthEstimator.Estimate(state, overrides) is { } current)
        {
            return current;
        }

        if (historyRecords.Count == 0)
        {
            return null;
        }

        var latest = historyRecords[0];
        var reference = state.MeasuredCapacityReference(overrides)?.Kwh
            ?? state.FactoryUsableBatteryCapacityKwh;
        if (!(reference > 0))
        {
            return null;
        }

        var usable = latest.EffectiveUsableKwh ?? reference * latest.StateOfHealthPct / 100;
        return BatteryHealthEstimator.Remembered(
            latest.StateOfHealthPct,
            latest.DegradationPct ?? Math.Max(0, 100 - latest.StateOfHealthPct),
            usable,
            latest.Timestamp,
            reference,
            latest.MeasurementSource ?? BatteryHealthEstimator.FullChargeRangeMethod);
    }

    private Views.Car.CarInfoCard? CarActivityCardOf(
        IReadOnlyList<CarHandoverSession> sessions, IReadOnlyList<DetectedTrip> trips,
        string source, FormatPolicy format)
    {
        var rows = new List<(DateTimeOffset At, Views.Car.CarInfoReading Row)>();
        if (sessions.MaxBy(session => session.StartedAt) is { } session)
        {
            rows.Add((session.StartedAt, new Views.Car.CarInfoReading(
                Localized("Car.Info.ActivityCharging", "Charging session"),
                string.Format(CultureInfo.CurrentCulture, "{0:0.0} kWh", session.EnergyKwh),
                source, session.StartedAt)));
        }

        if (trips.MaxBy(trip => trip.EndedAt) is { } trip)
        {
            rows.Add((trip.EndedAt, new Views.Car.CarInfoReading(
                Localized("Car.Info.ActivityTrip", "Trip"),
                format.FormatDistance(trip.DistanceKm), source, trip.EndedAt)));
        }

        return rows.Count == 0
            ? null
            : new Views.Car.CarInfoCard("activity",
                Localized("Car.Info.Activity", "Activity History"), "Service",
                rows.OrderByDescending(entry => entry.At).Take(3).Select(entry => entry.Row).ToArray(),
                new Views.Car.CarInfoProvenance(source, rows.Max(entry => entry.At)));
    }

    /// <summary>The in-service date the reader entered; the provider does not report warranty terms.</summary>
    private Warranty? WarrantyOf(TripHistoryScope scope, double? odometer)
    {
        if (preferences is null)
        {
            return null;
        }

        var seconds = VehiclePreferenceStore.InServiceSeconds(preferences, scope.Vin);
        if (seconds is null)
        {
            return null;
        }

        return new Warranty(
            InServiceDate: DateTimeOffset.FromUnixTimeSeconds((long)seconds.Value),
            OdometerKm: odometer);
    }

    /// <summary>The window the shell pages are drawn in; file pickers need its HWND.</summary>
    internal nint CarWindowHandle => window is null ? 0 : WindowNative.GetWindowHandle(window);

    /// <summary>Service intervals exactly as the car reported them, or null when it reported none.
    /// Volvo's diagnostics strings (the preferred workshop) arrive beside the numeric reading.</summary>
    private static Service? ServiceOf(
        ReadingSnapshot? reading, PolestarCarData? data, VolvoVehicleDetails? details = null)
    {
        var days = Number(reading, "daysToService");
        var distance = Number(reading, "distanceToServiceKm");
        var hours = data?.Health?.EngineHoursToService;
        return days is null && distance is null && hours is null
                && details?.HasWorkshop != true
            ? null
            : new Service(
                DaysToService: days is { } d ? (int)d : null,
                DistanceToServiceKm: distance is { } km ? (int)km : null,
                EngineHoursToService: hours,
                PreferredWorkshopName: details?.PreferredWorkshopName,
                PreferredWorkshopId: details?.PreferredWorkshopId);
    }

    private (VehicleSpecifications? Specifications, FactoryBuild? Build,
        IReadOnlySet<SpecificationCategory> Supported) SpecificationsOf(
        SessionRefreshResult result, string source)
    {
        if (result.Scope is not { } scope || result.Reading?.Snapshot is not { } reading)
        {
            return (null, null, new HashSet<SpecificationCategory>());
        }

        var observed = new Dictionary<SpecificationCategory, SpecificationObservation>();
        var providerSource = source == "Polestar" ? SpecificationSource.PolestarGraphQL
            : source == "Volvo" ? SpecificationSource.VolvoCloud : SpecificationSource.Unknown;

        void Observe(SpecificationCategory category, DateTimeOffset reportedAt) =>
            observed.TryAdd(category, new SpecificationObservation(
                reportedAt, ReceivedAt: reading.FetchedAt,
                Source: providerSource, IsCached: result.IsCached));

        DateTimeOffset At(string key) => ReadingTime(reading, key) ?? reading.FetchedAt;

        if (Number(reading, VolvoProvider.BatteryChargeLevelKey) is not null
            || Number(reading, VolvoProvider.ElectricRangeKey) is not null)
        {
            Observe(SpecificationCategory.Powertrain,
                At("reportedAtUnixSeconds"));
        }

        if (Number(reading, VolvoProvider.FuelLevelKey) is not null)
        {
            Observe(SpecificationCategory.Fluids, At("healthReportedAtUnixSeconds"));
        }

        if (Number(reading, VolvoProvider.OdometerKey) is not null)
        {
            Observe(SpecificationCategory.Identity, At("reportedAtUnixSeconds"));
        }

        if (NowTelemetry.Openings.Any(key => NowTelemetry.Opening(reading, key) != DomainOpeningState.Unknown))
        {
            Observe(SpecificationCategory.Openings, At("openingsReportedAtUnixSeconds"));
        }

        if (NowTelemetry.Wheels.Any(wheel => TyreValue(reading, wheel) is not null))
        {
            Observe(SpecificationCategory.Tyres, At("healthReportedAtUnixSeconds"));
        }

        if (Number(reading, "latitude") is not null && Number(reading, "longitude") is not null)
        {
            Observe(SpecificationCategory.Parking, At(NowTelemetry.LocationReportedAt));
        }

        if (Number(reading, "daysToService") is not null
            || Number(reading, "distanceToServiceKm") is not null)
        {
            Observe(SpecificationCategory.Service, At("healthReportedAtUnixSeconds"));
        }

        var carData = CarDataOf(scope);
        foreach (var category in CategoriesWith(carData, reading))
        {
            Observe(category, reading.FetchedAt);
        }

        if (carData?.Connectivity?.UpdatedAt is { } connectivityAt)
        {
            Observe(SpecificationCategory.Connectivity, connectivityAt);
        }

        if (carData?.Software?.UpdatedAt is { } softwareAt)
        {
            Observe(SpecificationCategory.Ota, softwareAt);
        }

        Observe(SpecificationCategory.TimestampDetails, reading.FetchedAt);

        var reportedAt = observed
            .Where(entry => entry.Key != SpecificationCategory.TimestampDetails)
            .Select(entry => entry.Value.ReportedAt)
            .DefaultIfEmpty(reading.FetchedAt)
            .Max();
        var specifications = new VehicleSpecifications(
            scope.Vin, reading.FetchedAt, observed,
            VehicleReportedAt: reportedAt, IsCached: result.IsCached);
        // The discovered car carries what the provider says about it as built.
        var build = providers?.Fleet.Selected is { } selected && selected.Scope == scope
            ? selected.Build ?? new FactoryBuild(scope.Vin, ModelName: selected.Label)
            : new FactoryBuild(scope.Vin);
        // A selected car can draw every catalog section; capabilities are advertised on their
        // own card and no observed category is promoted into a capability claim.
        return (specifications, WithEquipment(build, carData),
            new HashSet<SpecificationCategory>(SpecificationCategories.InDisplayOrder));
    }
}
