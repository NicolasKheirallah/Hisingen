using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Car;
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
        var odometer = Number(reading, VolvoProvider.OdometerKey, "odometer") ?? carData?.Trips?.OdometerKm;
        var connectivityHistory = CarConnectivityHistoryOf(scope);
        var airQualityHistory = CarAirQualityHistoryOf(scope);
        if (carData is not null)
        {
            cards.AddRange(CarDataCards(
                carData, reading, source, reading?.FetchedAt, odometer, reportedAt,
                connectivityHistory, airQualityHistory));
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
        var studioCar = providers?.Fleet.Selected is { } carForImage && carForImage.Scope == scope
            ? carForImage : (FleetVehicle?)null;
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
                    tyresAt, key: item.Wheel,
                    tyrePosition: TyrePositionOf(item.Wheel),
                    tyreWarning: TyreWarningOf(reading, item.Wheel),
                    tyreSensor: NowTelemetry.Number(reading, NowTelemetry.TyrePressure(item.Wheel)) is null
                        ? Views.Car.CarTyreSensor.Inferred
                        : Views.Car.CarTyreSensor.Measured))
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
            && Views.Car.CarBatteryDiagnostics.Build(reading, source, format, Localized) is { } diagnostics)
        {
            cards.Add(diagnostics);
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleHealth))
            && BrakesCardOf(reading, source) is { } brakes)
        {
            cards.Add(brakes);
        }

        var sessions = CarSessionsOf(scope, out var sessionsUnreadable);
        var trips = CarTripsOf(scope, out var tripsUnreadable);
        var commandAudits = CarCommandAuditsOf(scope, out var commandsUnreadable);
        var activityUnreadable = sessionsUnreadable || tripsUnreadable || commandsUnreadable;
        var batteryHistory = CarBatteryHistoryOf(scope);
        var batteryHealth = CarBatteryHealthOf(scope, reading, carData, batteryHistory);
        if (CarActivityCardOf(sessions, trips, commandAudits, source, format) is { } activity)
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

        var parkingAddress = cards
            .FirstOrDefault(card => string.Equals(card.Id, "parking", StringComparison.Ordinal))
            ?.Rows.FirstOrDefault(row => row.Label.Equals(
                Localized("Car.Info.Address", "Address"), StringComparison.CurrentCultureIgnoreCase))
            ?.Value;
        var chargingState = VehicleReadouts.ChargingStateOf(reading);
        var chargingName = chargingState switch
        {
            DomainChargingState.Charging or DomainChargingState.SmartCharging
                => Localized("Car.Data.Charging", "Charging"),
            DomainChargingState.Idle => Localized("Car.Data.NotCharging", "Not charging"),
            DomainChargingState.Paused => Localized("Car.Data.ChargingPaused", "Charging paused"),
            DomainChargingState.Scheduled => Localized("Car.Data.ChargingScheduled", "Charging scheduled"),
            DomainChargingState.Complete => Localized("Car.Data.ChargeComplete", "Charge complete"),
            DomainChargingState.Discharging => Localized("Car.Data.Discharging", "Discharging"),
            DomainChargingState.Fault => Localized("Car.Data.ChargeError", "Charging fault"),
            _ => null
        };
        var backend = polestarCommandCapabilities is { } capabilityCache
            && capabilityCache.Scope == scope
                ? capabilityCache.Profile.Backend
                : null;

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
                ? BatteryHealthStateOf(picked, reading) : null,
            BatteryOverride = preferences is { } batteryStore
                ? new VehicleSpecificationOverride(
                    VehiclePreferenceStore.Specification(batteryStore, scope.Vin).Capacity,
                    VehiclePreferenceStore.Specification(batteryStore, scope.Vin).Range)
                : null,
            ChargePort = carData?.Equipment?.ChargePort,
            ContentCodes = carData?.Equipment?.ContentCodes,
            FuelType = carData?.Equipment?.Motor,
            FuelLevelPercent = Number(reading, VolvoProvider.FuelLevelKey),
            AverageFuelConsumptionLPer100Km = Number(reading, "averageFuelConsumptionLPer100Km"),
            AutomaticFuelConsumptionLPer100Km = Number(reading, "averageFuelConsumptionAutomaticLPer100Km"),
            ConnectivityHistory = connectivityHistory,
            AirQualityHistory = airQualityHistory,
            BatteryRawFields = carData?.BatteryRawFields,
            AirQualityRawFields = carData?.AirQuality?.RawFields,
            SoftwareRawFields = carData?.Software?.RawFields,
            ActivityState = activityUnreadable
                ? Views.Car.CarInfoState.Unreadable
                : cards.Any(card => string.Equals(card.Id, "activity", StringComparison.Ordinal))
                    ? Views.Car.CarInfoState.Ready
                    : Views.Car.CarInfoState.Empty,
            AdvertisedCapabilities = advertised,
            ReleaseNotes = carData?.Software?.ReleaseNotes,
            Cards = cards,
            Commands = CarCommandContextOf(scope, reading, carData, enabled),
            Provenance = provenance,
            LocationConsent = preferences?.Get(PreferenceKeys.PersistLocationHistory) ?? false,
            IsCharging = VehicleReadouts.ChargingStateOf(reading).IsActivelyCharging(),
            StudioImages = Views.Car.CarStudioImages.Compose(
                image, studioCar?.ExteriorImageUri, studioCar?.InteriorImageUri),
            HandoverSessions = sessions,
            HandoverTrips = trips,
            OdometerKm = odometer,
            LastReadingAt = reportedAt,
            // Shared telemetry under either provider's key: the Volvo names above are the
            // normalized snapshot keys, while a raw Polestar snapshot carries "battery",
            // "range" and "targetSoc" (PolestarNowClient). Reading only the Volvo target
            // key left the Polestar charge-target row unknown despite a reported value.
            BatteryPercent = Number(reading, VolvoProvider.BatteryChargeLevelKey, "battery"),
            RangeKm = Number(reading, VolvoProvider.ElectricRangeKey, "range"),
            ChargeTargetPercent = Number(reading, VolvoProvider.TargetChargeLevelKey, "targetSoc") is { } target
                ? (int)Math.Round(target) : null,
            ChargingStateName = chargingName,
            ParkingAddress = parkingAddress,
            EquipmentDetails = backend?.Equipment,
            BatterySerial = backend?.BatterySerial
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
            var openingState = NowTelemetry.Opening(reading, key);
            var state = OpeningText(openingState);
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

            rows.Add(new Views.Car.CarInfoReading(PositionText(key), value, source, at,
                key: key, openingState: openingState,
                locked: key.EndsWith("Door", StringComparison.Ordinal) || key == "tailgate"
                    ? locked
                    : null));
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

        if (NowTelemetry.Flag(reading, NowTelemetry.MainClimateState) is { } mainClimate)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.MainClimate", "Main climate"),
                mainClimate
                    ? Localized("Car.Info.MainClimateOn", "On")
                    : Localized("Car.Info.MainClimateOff", "Off"), source, at));
        }

        if (NowTelemetry.Number(reading, NowTelemetry.ClimateRequestedTemperature) is { } requested)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.RequestedTemperature", "Requested temperature"),
                format.FormatTemperature(requested), source, at));
        }

        if (NowTelemetry.Number(reading, "interiorTemperatureCelsius") is { } interior)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.CabinTemperature", "Cabin temperature"),
                format.FormatTemperature(interior), source, at));
        }

        if (NowTelemetry.Number(reading, "climateVentilation") is { } ventilation)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.Ventilation", "Ventilation"),
                ventilation switch
                {
                    1d => Localized("Car.Info.VentilationCooling", "Cooling"),
                    2d => Localized("Car.Info.VentilationHeating", "Heating"),
                    3d => Localized("Car.Info.VentilationNeutral", "Neutral"),
                    _ => Localized("Car.Info.Unavailable", "Unavailable")
                }, source, at));
        }

        foreach (var (key, label) in new[]
        {
            (NowTelemetry.DriverSeatHeating, Localized("Car.Info.DriverSeatHeating", "Driver seat heating")),
            ("passengerSeatHeatingLevel", Localized("Car.Info.PassengerSeatHeating", "Passenger seat heating")),
            ("rearLeftSeatHeatingLevel", Localized("Car.Info.RearLeftSeatHeating", "Rear left seat heating")),
            ("rearRightSeatHeatingLevel", Localized("Car.Info.RearRightSeatHeating", "Rear right seat heating")),
            (NowTelemetry.SteeringWheelHeating, Localized("Car.Info.SteeringWheelHeating", "Steering wheel heating"))
        })
        {
            if (NowTelemetry.Number(reading, key) is { } level)
            {
                rows.Add(new Views.Car.CarInfoReading(label,
                    level <= 0
                        ? Localized("Car.Info.Off", "Off")
                        : string.Format(CultureInfo.CurrentCulture,
                            Localized("Car.Info.Level", "Level {0:0}"), level), source, at));
            }
        }

        if (NowTelemetry.Number(reading, "climateStartReason") is { } reason)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.StartedBy", "Started by"),
                reason switch
                {
                    1d => Localized("Car.Info.StartedByCar", "Car"),
                    2d => Localized("Car.Info.StartedByRemote", "Remote"),
                    3d => Localized("Car.Info.StartedByTimer", "Timer"),
                    4d => Localized("Car.Info.StartedByKeep", "Keep climate"),
                    _ => Localized("Car.Info.Unavailable", "Unavailable")
                }, source, at));
        }

        foreach (var (key, label) in new[]
        {
            ("climateSessionStartedAtUnixSeconds", Localized("Car.Info.SessionStarted", "Session started")),
            ("climateSessionEndsAtUnixSeconds", Localized("Car.Info.CycleEnds", "Cycle ends"))
        })
        {
            if (NowTelemetry.Number(reading, key) is >= 1 and <= 253402300799 and { } seconds)
            {
                rows.Add(new Views.Car.CarInfoReading(label,
                    DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime()
                        .ToString("g", CultureInfo.CurrentCulture), source, at));
            }
        }

        var matrix = new[]
        {
            (NowTelemetry.DriverSeatHeating, Localized("Car.Info.DriverShort", "Driver")),
            ("passengerSeatHeatingLevel", Localized("Car.Info.PassengerShort", "Passenger")),
            ("rearLeftSeatHeatingLevel", Localized("Car.Info.RearLeftShort", "Rear left")),
            ("rearRightSeatHeatingLevel", Localized("Car.Info.RearRightShort", "Rear right")),
            (NowTelemetry.SteeringWheelHeating, Localized("Car.Info.SteeringShort", "Steering"))
        }
            .Select(item => (item.Item2, Level: NowTelemetry.Number(reading, item.Item1)))
            .Where(item => item.Level is not null)
            .Select(item => $"{item.Item2} {item.Level:0}")
            .ToArray();
        if (matrix.Length > 0)
        {
            rows.Add(new Views.Car.CarInfoReading(
                Localized("Car.Info.ThermalMatrix", "Thermal matrix"),
                string.Join(" · ", matrix), source, at));
        }

        return rows.Count == 0
            ? null
            : new Views.Car.CarInfoCard("climate",
                Localized("Car.Info.CabinClimate", "Cabin climate"), "Access", rows,
                new Views.Car.CarInfoProvenance(source, at));
    }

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

    private static TyrePosition TyrePositionOf(string wheel) => wheel switch
    {
        "frontLeft" => TyrePosition.FrontLeft,
        "frontRight" => TyrePosition.FrontRight,
        "rearLeft" => TyrePosition.RearLeft,
        _ => TyrePosition.RearRight
    };

    private static Views.Car.CarTyreWarning TyreWarningOf(
        ReadingSnapshot? reading, string wheel) => NowTelemetry.Number(
            reading, NowTelemetry.TyreWarning(wheel)) switch
        {
            (int)NowTyreWarning.None => Views.Car.CarTyreWarning.None,
            (int)NowTyreWarning.Low => Views.Car.CarTyreWarning.Low,
            (int)NowTyreWarning.VeryLow => Views.Car.CarTyreWarning.VeryLow,
            (int)NowTyreWarning.High => Views.Car.CarTyreWarning.High,
            (int)NowTyreWarning.SensorFault => Views.Car.CarTyreWarning.SensorFault,
            _ => Views.Car.CarTyreWarning.Unknown
        };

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

        // Degraded readings ride the same card: the provider's own status answer for a field
        // that produced no value, shown through each row's reason channel.
        rows.AddRange(Views.Car.VolvoDegradedReadings.Rows(reading, source, Localized));

        if (polestarCommandCapabilities is { } cached && cached.Scope == scope
            && cached.Profile.Backend is { } backend)
        {
            void Add(string key, string fallback, string? value, bool info = false)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    rows.Add(new Views.Car.CarInfoReading(
                        Localized(key, fallback), value, source, reading?.FetchedAt, isInfo: info));
                }
            }

            Add("Car.Info.AccountLinked", "Account linked to vehicle",
                backend.AccountLinked switch
                {
                    true => Localized("Car.Data.Yes", "Yes"),
                    false => Localized("Car.Data.No", "No"),
                    _ => null
                });
            Add("Car.Info.AccountOwner", "Account owns vehicle",
                backend.AccountOwner switch
                {
                    true => Localized("Car.Data.Yes", "Yes"),
                    false => Localized("Car.Data.No", "No"),
                    _ => null
                });
            Add("Car.Info.BackendRegistration", "Backend registration plate", backend.RegistrationPlate);
            Add("Car.Info.BackendSoftware", "Backend-reported software",
                backend.InstalledSoftwareVersion, info: true);
            Add("Car.Info.BatterySerial", "Battery pack serial", backend.BatterySerial);
            Add("Car.Info.PerformanceUpgrade", "Performance software upgrade",
                backend.PerformanceSoftwareUpgrade == true ? Localized("Car.Data.Available", "Available") : null);
            Add("Car.Info.SunroofControl", "Sunroof control",
                backend.SunroofControl switch
                {
                    true => Localized("Car.Info.ReportedSupported", "Reported supported"),
                    false => Localized("Car.Info.NotReportedByBackend", "Not reported"),
                    _ => null
                });
            Add("Car.Info.PlugAndCharge", "Plug & charge",
                backend.PlugAndCharge switch
                {
                    true => Localized("Car.Info.ReportedSupported", "Reported supported"),
                    false => Localized("Car.Info.NotReportedByBackend", "Not reported"),
                    _ => null
                });
            Add("Car.Info.EffectiveCommands", "Effective remote commands",
                cached.Profile.Supported.Count > 0
                    ? string.Format(CultureInfo.CurrentCulture,
                        Localized("Car.Info.CommandCount", "{0} commands available in this profile"),
                        cached.Profile.Supported.Count)
                    : Localized("Car.Info.NoCommands", "No command was confirmed by the profile"),
                info: true);

            foreach (var detail in backend.Equipment ?? [])
            {
                rows.Add(new Views.Car.CarInfoReading(detail.Title, detail.Value, source, reading?.FetchedAt));
            }

            if (backend.ControlSettings is { } settings)
            {
                void Limit(string key, string fallback, int? value) => Add(key, fallback,
                    value?.ToString(CultureInfo.CurrentCulture));
                void Flag(string key, string fallback, bool? value) => Add(key, fallback, value switch
                {
                    true => Localized("Car.Info.Supported", "Supported"),
                    false => Localized("Car.Info.NotReportedByBackend", "Not reported"),
                    _ => null
                });

                Limit("Car.Info.ChargeLocationLimit", "Charging locations", settings.ChargeLocationMaximum);
                Limit("Car.Info.TimersPerLocation", "Timers per location", settings.TimersPerLocationMaximum);
                Limit("Car.Info.DeparturePerLocation", "Departure times per location",
                    settings.DepartureTimesPerLocationMaximum);
                Limit("Car.Info.ClimateTimerLimit", "Climate timers", settings.ClimateTimerMaximum);
                Flag("Car.Info.LocationDeparture", "Location departure times",
                    settings.LocationDepartureTimes);
                Flag("Car.Info.LocationAmperage", "Location current limits", settings.LocationAmperage);
                Flag("Car.Info.LocationOptimisation", "Location optimised charging",
                    settings.LocationOptimisation);
                if (settings.TemperatureMinimum is { } minimum && settings.TemperatureMaximum is { } maximum)
                {
                    Add("Car.Info.TemperatureRange", "Climate temperature range",
                        AppDisplayPreferences.CreateFormatPolicy(preferences)
                            .FormatTemperatureRange(minimum, maximum));
                }
            }

            foreach (var raw in backend.RawFields ?? [])
            {
                rows.Add(new Views.Car.CarInfoReading(
                    Localized("Car.Info.RawField", "Raw field"), raw, source, reading?.FetchedAt, isRaw: true));
            }
        }

        return new Views.Car.CarInfoCard("provider-scope",
            Localized("Car.Info.ProviderScope", "Provider Access & Scope"), "Access", rows,
            new Views.Car.CarInfoProvenance(source, reading?.FetchedAt));
    }

    /// <summary>Stored charging sessions for the handover folder; location names are ignored.</summary>
    private IReadOnlyList<CarHandoverSession> CarSessionsOf(TripHistoryScope scope, out bool unreadable)
    {
        unreadable = false;
        if (history is null)
        {
            return [];
        }

        try
        {
            return history.Read(scope, HistoryKind.ChargingSession, limit: int.MaxValue)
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
                        String(root, "currencySymbol") ?? String(root, "currency"),
                        String(root, "energySource") ?? String(root, "source")
                            ?? String(root, "energySourceName"),
                        String(root, "energyConfidence") ?? String(root, "confidence"),
                        String(root, "wallboxName") ?? String(root, "chargerName")
                            ?? String(root, "wallbox"),
                        Number(root, "wallboxEnergyKwh") ?? Number(root, "wallboxEnergy"));
                })
                .ToArray();
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            unreadable = true;
            return [];
        }
    }

    private IReadOnlyList<DetectedTrip> CarTripsOf(TripHistoryScope scope, out bool unreadable)
    {
        unreadable = false;
        try
        {
            return trips?.ReadTrips(scope, limit: int.MaxValue) ?? [];
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            unreadable = true;
            return [];
        }
    }

    /// <summary>The latest remote command receipts, read-only, for the Car activity card.</summary>
    private IReadOnlyList<CarActivityCommand> CarCommandAuditsOf(
        TripHistoryScope scope, out bool unreadable)
    {
        unreadable = false;
        if (receipts is not { } store)
        {
            return [];
        }

        try
        {
            return store.ReadAll(scope)
                .Select(receipt => new CarActivityCommand(
                    receipt.Command,
                    receipt.IssuedAt,
                    CommandObservation.AuditOutcome(receipt),
                    receipt.OutcomeUncertain))
                .ToArray();
        }
        catch (Exception exception)
        {
            StartupLog.Write("car-command-history", exception);
            unreadable = true;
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

    private IReadOnlyList<Views.Car.CarConnectivitySample> CarConnectivityHistoryOf(
        TripHistoryScope scope)
    {
        if (history is null)
        {
            return [];
        }

        try
        {
            return history.Read(scope, HistoryKind.Connectivity, limit: 50)
                .Select(record =>
                {
                    using var document = JsonDocument.Parse(record.Payload);
                    var root = document.RootElement;
                    var note = String(root, "note") ?? string.Empty;
                    var parts = note.Split(" · ", StringSplitOptions.RemoveEmptyEntries);
                    // The note joins network, signal and wake reason in that order, and the
                    // network label can itself be "Unknown": a real signal word later in the
                    // note must win over that earlier placeholder, or every sample reads as
                    // no signal.
                    var signal = parts.FirstOrDefault(part =>
                            part is "Poor" or "Good" or "Strong")
                        ?? parts.FirstOrDefault(part => part is "Unknown");
                    var bars = signal switch
                    {
                        "Poor" => 1,
                        "Good" => 3,
                        "Strong" => 4,
                        _ => (int?)null
                    };
                    var wake = parts.FirstOrDefault(part =>
                        part.Contains("climate", StringComparison.OrdinalIgnoreCase)
                        || part.Contains("charging", StringComparison.OrdinalIgnoreCase)
                        || part.Contains("telemetry", StringComparison.OrdinalIgnoreCase));
                    return new Views.Car.CarConnectivitySample(
                        Instant(root, "reportedAt") ?? record.RecordedAt,
                        bars,
                        wake,
                        String(root, "title"));
                })
                .OrderByDescending(sample => sample.At)
                .ToArray();
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return [];
        }
    }

    private IReadOnlyList<Views.Car.CarAirQualitySample> CarAirQualityHistoryOf(
        TripHistoryScope scope)
    {
        if (history is null)
        {
            return [];
        }

        try
        {
            return history.Read(scope, HistoryKind.AirQuality, limit: 200)
                .Select(record =>
                {
                    using var document = JsonDocument.Parse(record.Payload);
                    var root = document.RootElement;
                    return new Views.Car.CarAirQualitySample(
                        Instant(root, "reportedAt") ?? record.RecordedAt,
                        Number(root, "filterRemainingPercent") is { } filter ? (int)filter : null,
                        Number(root, "airQualityIndex") is { } aqi ? (int)aqi : null);
                })
                .OrderByDescending(sample => sample.At)
                .ToArray();
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return [];
        }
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

    /// <summary>
    /// Battery-health inputs. A provider capacity is used when reported, but its absence no
    /// longer suppresses the estimate: <see cref="VehicleHealthState"/> can fall back to the
    /// model-family reference. Combustion cars keep a state for reference only; the builder
    /// never draws a battery-health card for them.
    /// </summary>
    private static VehicleHealthState? BatteryHealthStateOf(
        FleetVehicle? vehicle, ReadingSnapshot? reading)
    {
        if (vehicle is not { } car || reading is not { } current)
        {
            return null;
        }

        var capacity = Number(reading, "usableBatteryCapacityKwh")
            ?? (car.ReportedBatteryCapacityKwh is > 0 ? car.ReportedBatteryCapacityKwh : null);
        return new VehicleHealthState(
            car.Powertrain,
            HealthModelOf(car.Label),
            Number(reading, VolvoProvider.BatteryChargeLevelKey, "battery"),
            Number(reading, VolvoProvider.ElectricRangeKey, "range"),
            capacity,
            current.FetchedAt,
            car.Build?.ModelYear);
    }

    private BatteryHealthEstimate? CarBatteryHealthOf(
        TripHistoryScope scope, ReadingSnapshot? reading, PolestarCarData? carData,
        IReadOnlyList<BatteryHealthRecord> historyRecords)
    {
        if (providers?.Fleet.Selected is not { } vehicle || vehicle.Scope != scope)
        {
            return null;
        }

        var state = BatteryHealthStateOf(vehicle, reading);
        if (state is null
            || state.Powertrain is not (VehiclePowertrain.BatteryElectric
                or VehiclePowertrain.PlugInHybrid))
        {
            return null;
        }

        var specification = preferences is { } store
            ? VehiclePreferenceStore.Specification(store, scope.Vin)
            : (Capacity: (double?)null, Range: (double?)null);
        var overrides = new VehicleSpecificationOverride(specification.Capacity, specification.Range);
        var live = BatteryHealthEstimator.Estimate(state, overrides);
        var reference = state.MeasuredCapacityReference(overrides)?.Kwh
            ?? state.FactoryUsableBatteryCapacityKwh;
        if (!(reference > 0))
        {
            reference = state.FactoryUsableBatteryCapacityKwh;
        }

        static bool RangeSource(string? source) => source is null
            or "full-charge-range" or "calculated" or "legacy-estimate";
        static bool SessionSource(string? source) => string.Equals(
            source, BatteryHealthEstimator.SessionEnergyMethod, StringComparison.Ordinal);

        var latestRange = historyRecords.FirstOrDefault(record => RangeSource(record.MeasurementSource));
        var latestSession = historyRecords.FirstOrDefault(record => SessionSource(record.MeasurementSource));
        var fused = BatteryHealthEstimator.FusedSoH(
            live?.StateOfHealthPercent ?? latestRange?.StateOfHealthPct,
            live is not null || latestRange is not null ? latestSession?.StateOfHealthPct : null);
        if (fused is { } value && reference > 0
            && (live is not null || latestRange is not null)
            && latestSession is not null)
        {
            var recordedAt = new[]
                {
                    live?.RecordedAt,
                    latestRange?.Timestamp,
                    latestSession.Timestamp
                }
                .Where(at => at is not null)
                .Select(at => at!.Value)
                .DefaultIfEmpty(DateTimeOffset.UtcNow)
                .Max();
            var raw = live?.RawStateOfHealthPercent
                ?? latestRange?.StateOfHealthPct
                ?? value;
            return new BatteryHealthEstimate(
                value,
                raw,
                RoundTenths(100 - value),
                RoundTenths(reference * value / 100),
                reference,
                live?.FullChargeRangeKm,
                overrides.WltpRangeKm is > 0
                    ? overrides.WltpRangeKm
                    : live?.WltpReferenceRangeKm ?? state.ReferenceElectricWltpRangeKm,
                recordedAt,
                false,
                BatteryHealthEstimator.FusedMethod);
        }

        if (live is not null)
        {
            return live;
        }

        var saved = new[] { latestRange, latestSession }
            .Where(record => record is not null)
            .Select(record => record!)
            .MaxBy(record => record.Timestamp);
        if (saved is null || !(reference > 0))
        {
            return null;
        }

        var savedUsable = saved.EffectiveUsableKwh ?? reference * saved.StateOfHealthPct / 100;
        return BatteryHealthEstimator.Remembered(
            saved.StateOfHealthPct,
            saved.DegradationPct ?? Math.Max(0, 100 - saved.StateOfHealthPct),
            savedUsable,
            saved.Timestamp,
            reference,
            SessionSource(saved.MeasurementSource)
                ? BatteryHealthEstimator.SessionEnergyMethod
                : BatteryHealthEstimator.FullChargeRangeMethod);
    }

    private static double RoundTenths(double value) =>
        Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;

    private Views.Car.CarInfoCard? CarActivityCardOf(
        IReadOnlyList<CarHandoverSession> sessions, IReadOnlyList<DetectedTrip> trips,
        IReadOnlyList<CarActivityCommand> commands, string source, FormatPolicy format)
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

        foreach (var command in commands.OrderByDescending(item => item.IssuedAt).Take(4))
        {
            var label = Localized("Command." + command.Command, command.Command.ToString());
            rows.Add((command.IssuedAt, new Views.Car.CarInfoReading(
                label,
                command.Outcome,
                Localized("Car.Info.CommandAuditSource", "Remote command receipt"),
                command.IssuedAt,
                isWarning: command.OutcomeUncertain,
                isInfo: !command.OutcomeUncertain)));
        }

        if (rows.Count == 0)
        {
            return null;
        }

        var latest = rows
            .OrderByDescending(entry => entry.At)
            .Take(6)
            .Select(entry => entry.Row)
            .ToArray();
        return new Views.Car.CarInfoCard("activity",
            Localized("Car.Info.Activity", "Activity History"), "Service",
            latest, new Views.Car.CarInfoProvenance(source, rows.Max(entry => entry.At)));
    }

    /// <summary>The in-service date the reader entered; the provider does not report warranty terms.</summary>
    private Warranty? WarrantyOf(TripHistoryScope scope, double? odometer)
    {
        if (preferences is null)
        {
            return null;
        }

        var seconds = VehiclePreferenceStore.InServiceSeconds(preferences, scope.Vin);
        var inService = seconds is { } value
            ? DateTimeOffset.FromUnixTimeSeconds((long)value)
            : (DateTimeOffset?)null;
        return Views.Car.CarWarranty.Merge(null, inService, odometer);
    }

    /// <summary>The window the shell pages are drawn in; file pickers need its HWND.</summary>
    internal nint CarWindowHandle => window is null ? 0 : WindowNative.GetWindowHandle(window);

    /// <summary>The reader's saved nickname for the selected car, never a model-name substitute.</summary>
    internal string? CarNickname
    {
        get
        {
            if (session?.SelectedScope() is not { } scope || preferences is not { } store)
            {
                return null;
            }

            var nickname = VehiclePreferenceStore.Nickname(store, scope.Vin);
            return string.IsNullOrWhiteSpace(nickname) ? null : nickname;
        }
    }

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

        if (Number(reading, VolvoProvider.BatteryChargeLevelKey, "battery") is not null
            || Number(reading, VolvoProvider.ElectricRangeKey, "range") is not null)
        {
            Observe(SpecificationCategory.Powertrain,
                At("reportedAtUnixSeconds"));
        }

        if (Number(reading, VolvoProvider.FuelLevelKey) is not null)
        {
            Observe(SpecificationCategory.Fluids, At("healthReportedAtUnixSeconds"));
        }

        if (Number(reading, VolvoProvider.OdometerKey, "odometer") is not null)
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
