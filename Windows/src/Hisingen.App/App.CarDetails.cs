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
    /// What Car shows beyond the factory build: the render, the odometer and the service interval,
    /// each only when the car or provider supplied it.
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
        var odometer = Number(reading, VolvoProvider.OdometerKey);
        if (carData is not null)
        {
            cards.AddRange(CarDataCards(carData, source, reading?.FetchedAt, odometer, reportedAt));
        }

        if (carData?.Trips is null && odometer is { } distance)
        {
            var label = Localized("Car.Info.Odometer", "Odometer");
            var display = AppDisplayPreferences.CreateFormatPolicy(preferences);
            cards.Add(new Views.Car.CarInfoCard(
                "trip-computer", label, "Specifications",
                new[]
                {
                    new Views.Car.CarInfoReading(
                        label, display.FormatDistance(distance, decimals: 0),
                        source, reportedAt)
                },
                provenance));
        }

        var image = CarImageOf(scope);
        var enabled = EnabledFeaturesOf();
        if (enabled.Contains(AppFeatures.Id(AppFeature.ExteriorStatus)))
        {
            var openingsAt = ReadingTime(reading, "openingsReportedAtUnixSeconds");
            var openings = NowTelemetry.Openings.Select(key => (Key: key, State: OpeningText(NowTelemetry.Opening(reading, key))))
                .Where(item => item.State is not null)
                .Select(item => new Views.Car.CarInfoReading(PositionText(item.Key), item.State, source, openingsAt))
                .ToArray();
            if (openings.Length > 0)
            {
                cards.Add(new Views.Car.CarInfoCard("openings", Localized("NowOpeningsHeading", "Doors & openings"),
                    "Access", openings));
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.TyreAndWarnings)))
        {
            var tyresAt = ReadingTime(reading, "healthReportedAtUnixSeconds");
            var tyres = NowTelemetry.Wheels.Select(wheel => (Wheel: wheel, Value: TyreValue(reading, wheel)))
                .Where(item => item.Value is not null)
                .Select(item => new Views.Car.CarInfoReading(PositionText(item.Wheel), item.Value, source, tyresAt))
                .ToArray();
            if (tyres.Length > 0)
            {
                cards.Add(new Views.Car.CarInfoCard("tyres", Localized("NowTyresHeading", "Tyre status"), "Access", tyres));
            }
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleLocation)) && !PrivacyRedactionEnabled
            && Number(reading, "latitude") is >= -90 and <= 90 and { } latitude
            && Number(reading, "longitude") is >= -180 and <= 180 and { } longitude)
        {
            var label = Localized("NowLocationHeading", "Parking location");
            var rows = new[] { new Views.Car.CarInfoReading(label, $"{latitude:0.00000}, {longitude:0.00000}",
                source, ReadingTime(reading, NowTelemetry.LocationReportedAt), isPrivate: true) };
            cards.Add(new Views.Car.CarInfoCard("parking", label, "Access", rows,
                link: VehicleMapUri(latitude, longitude)));
        }

        if (enabled.Contains(AppFeatures.Id(AppFeature.VehicleHealth)) && FluidsCardOf(reading, source) is { } fluids)
        {
            cards.Add(fluids);
        }

        return new Views.Car.CarInfoDetails
        {
            RatedBatteryCapacityKwh = carData?.Equipment?.BatteryCapacityKwh,
            ConfiguredUsableBatteryCapacityKwh = preferences is { } specificationStore && scope is not null
                ? VehiclePreferenceStore.Specification(specificationStore, scope.Vin).Capacity : null,
            Service = ServiceOf(reading, carData),
            HealthState = providers?.Fleet.Selected is { } picked && picked.Scope == scope
                ? HealthStateOf(picked, reading) : null,
            Cards = cards,
            Provenance = provenance,
            StudioImages = image is null ? null : new Dictionary<string, Uri> { ["exterior"] = image }
        };
    }

    /// <summary>Service intervals exactly as the car reported them, or null when it reported none.</summary>
    private static Service? ServiceOf(ReadingSnapshot? reading, PolestarCarData? data)
    {
        var days = Number(reading, "daysToService");
        var distance = Number(reading, "distanceToServiceKm");
        var hours = data?.Health?.EngineHoursToService;
        return days is null && distance is null && hours is null
            ? null
            : new Service(
                DaysToService: days is { } d ? (int)d : null,
                DistanceToServiceKm: distance is { } km ? (int)km : null,
                EngineHoursToService: hours);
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

        void Observe(SpecificationCategory category) => observed.TryAdd(category,
            new SpecificationObservation(reading.FetchedAt,
                Source: providerSource, IsCached: result.IsCached));

        if (Number(reading, VolvoProvider.BatteryChargeLevelKey) is not null
            || Number(reading, VolvoProvider.ElectricRangeKey) is not null)
        {
            Observe(SpecificationCategory.Powertrain);
        }

        if (Number(reading, VolvoProvider.FuelLevelKey) is not null)
        {
            Observe(SpecificationCategory.Fluids);
        }

        if (Number(reading, VolvoProvider.OdometerKey) is not null)
        {
            Observe(SpecificationCategory.Identity);
        }

        if (NowTelemetry.Openings.Any(key => NowTelemetry.Opening(reading, key) != DomainOpeningState.Unknown))
        {
            Observe(SpecificationCategory.Openings);
        }

        if (NowTelemetry.Wheels.Any(wheel => TyreValue(reading, wheel) is not null))
        {
            Observe(SpecificationCategory.Tyres);
        }

        if (Number(reading, "latitude") is not null && Number(reading, "longitude") is not null)
        {
            Observe(SpecificationCategory.Parking);
        }

        if (Number(reading, "daysToService") is not null
            || Number(reading, "distanceToServiceKm") is not null)
        {
            Observe(SpecificationCategory.Service);
        }

        var carData = CarDataOf(scope);
        foreach (var category in CategoriesWith(carData, reading))
        {
            Observe(category);
        }

        // The fetch instant is always reported by a reading that exists.
        Observe(SpecificationCategory.TimestampDetails);

        var specifications = new VehicleSpecifications(
            scope.Vin, reading.FetchedAt, observed,
            VehicleReportedAt: reading.FetchedAt, IsCached: result.IsCached);
        // The discovered car carries what the provider says about it as built.
        var build = providers?.Fleet.Selected is { } selected && selected.Scope == scope
            ? selected.Build ?? new FactoryBuild(scope.Vin, ModelName: selected.Label)
            : new FactoryBuild(scope.Vin);
        return (specifications, WithEquipment(build, carData),
            new HashSet<SpecificationCategory>(observed.Keys));
    }
}
