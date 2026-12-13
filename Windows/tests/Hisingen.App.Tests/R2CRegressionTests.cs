using System.Reflection;
using Hisingen.App.Views;
using Hisingen.App.Views.Car;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// R2-C regressions: Log custom-range bounds, washer duplication, derived-energy provenance,
/// notification feature-state visibility, parking cache thread-safety/staleness, and the
/// composed weather split. UI-adjacent seams are pinned pure or by source, as in
/// <see cref="PageConsumptionSmokeTests"/>.
/// </summary>
[TestClass]
public sealed class R2CRegressionTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;

    // ------------------------------------------------------------------ Log bounds

    [TestMethod]
    public void EmptyStampsLeaveCustomRangeUnbounded()
    {
        var (earliest, latest) = LogPage.CustomBoundsFor([], Zone);

        Assert.IsNull(earliest);
        Assert.IsNull(latest);
        Assert.IsTrue(LogPage.CustomDateWithinBounds(Start, earliest, latest, Zone));
    }

    [TestMethod]
    public void CustomBoundsSpanTheRecordedStamps()
    {
        var (earliest, latest) = LogPage.CustomBoundsFor(
            new[] { Start.AddDays(5), Start, Start.AddDays(-2) }, Zone);

        Assert.AreEqual(Start.AddDays(-2).Date, earliest);
        Assert.AreEqual(Start.AddDays(5).Date, latest);
    }

    [TestMethod]
    public void CustomDatesClampIntoTheRecordedSpan()
    {
        var earliest = Start.Date;
        var latest = Start.AddDays(7).Date;

        Assert.AreEqual(
            new DateTimeOffset(earliest, Zone.GetUtcOffset(earliest)),
            LogPage.ClampToCustomBounds(Start.AddDays(-30), earliest, latest, Zone));
        Assert.AreEqual(
            new DateTimeOffset(latest, Zone.GetUtcOffset(latest)),
            LogPage.ClampToCustomBounds(Start.AddDays(30), earliest, latest, Zone));
        // A picked date is a calendar date: the in-span value lands on its day.
        Assert.AreEqual(
            new DateTimeOffset(Start.AddDays(3).Date, Zone.GetUtcOffset(Start.AddDays(3).Date)),
            LogPage.ClampToCustomBounds(Start.AddDays(3), earliest, latest, Zone));
    }

    [TestMethod]
    public void CustomDateValidationRejectsOutsideTheSpanOnly()
    {
        var earliest = Start.Date;
        var latest = Start.AddDays(7).Date;

        Assert.IsFalse(LogPage.CustomDateWithinBounds(Start.AddDays(-1), earliest, latest, Zone));
        Assert.IsFalse(LogPage.CustomDateWithinBounds(Start.AddDays(8), earliest, latest, Zone));
        Assert.IsTrue(LogPage.CustomDateWithinBounds(Start, earliest, latest, Zone));
        Assert.IsTrue(LogPage.CustomDateWithinBounds(Start.AddDays(7), earliest, latest, Zone));
        Assert.IsTrue(LogPage.CustomDateWithinBounds(null, earliest, latest, Zone));
    }

    // ------------------------------------------------------------------ Washer

    private static IReadOnlyList<CarInfoSection> BuildCar(CarInfoDetails details) =>
        CarInfoBuilder.Build(
            specifications: null,
            build: null,
            details: details,
            signedIn: true,
            enabledFeatures: new HashSet<AppFeature> { AppFeature.VehicleHealth },
            capabilitySupported: true,
            supportedCategories: null,
            vehicleSleeping: false,
            locationConsent: true,
            redact: false,
            now: Start,
            format: new FormatPolicy(LocaleCatalog.Fallback),
            age: static (_, _) => "just now",
            text: static (_, fallback) => fallback);

    [TestMethod]
    public void WasherFluidDrawsOnceInFluidsAndNeverAloneInService()
    {
        var details = new CarInfoDetails
        {
            // A service record with no countdown at all: the washer value alone must not
            // make the Service section draw.
            Service = new Service(),
            Cards = new[]
            {
                new CarInfoCard("fluids", "Fluids", "Specifications",
                    new[] { new CarInfoReading("Washer fluid", "75 %") })
            }
        };

        var sections = BuildCar(details);

        Assert.IsFalse(sections.Any(section => section.AnchorId == "service"),
            "Washer fluid alone must not render the Service section.");
        Assert.IsTrue(sections.Any(section => section.AnchorId == "fluids"),
            "The washer reading belongs to Fluids.");
        Assert.AreEqual(1, sections.SelectMany(section => section.Rows)
                .Count(row => row.Label.Contains("washer", StringComparison.OrdinalIgnoreCase)),
            "The washer row must draw exactly once across every section.");
    }

    // ------------------------------------------------------------------ Provenance

    private static HistoryChargingSession Session(
        string source, double? wallboxKwh = null, double kwh = 12) => new(
        "session-1",
        Start,
        EnergyKwh: kwh,
        WallboxEnergyKwh: wallboxKwh,
        EndedAt: Start.AddHours(1),
        EnergyKnown: true,
        EnergySource: source);

    [TestMethod]
    public void SampleDerivedSessionIsEstimatedAndSuffixed()
    {
        var derived = Session("observedPowerIntegration");

        Assert.IsTrue(LogPage.IsSampleDerivedEnergy(derived));
        Assert.AreEqual("12 kWh · Estimated Energy",
            LogPage.EnergyFigureWithProvenance("12 kWh", new[] { Session("manual"), derived }));
        Assert.IsTrue(LogPage.IncludesSampleDerivedEnergy(new[] { Session("manual"), derived }));
    }

    [TestMethod]
    public void MeasuredAndManualSessionsCarryNoEstimatedSuffix()
    {
        var manual = Session("manual");
        var wallbox = Session("observedPowerIntegration", wallboxKwh: 12);

        Assert.IsFalse(LogPage.IsSampleDerivedEnergy(manual));
        Assert.IsFalse(LogPage.IsSampleDerivedEnergy(wallbox),
            "A wallbox total outranks derivation and stays measured.");
        Assert.AreEqual("12 kWh", LogPage.EnergyFigureWithProvenance("12 kWh", new[] { manual, wallbox }));
        Assert.IsFalse(LogPage.IncludesSampleDerivedEnergy(new[] { manual, wallbox }));
    }

    // ------------------------------------------------------------------ Notifications feature

    [TestMethod]
    public void NotificationsFeatureHelperReadsTheEnabledIdList()
    {
        var id = AppFeatures.Id(AppFeature.Notifications);

        Assert.IsTrue(NotificationSection.IsNotificationsFeatureEnabled(new[] { id }));
        Assert.IsTrue(NotificationSection.IsNotificationsFeatureEnabled(
            new[] { AppFeatures.Id(AppFeature.VehicleIdentity), id }));
        Assert.IsFalse(NotificationSection.IsNotificationsFeatureEnabled(
            new[] { AppFeatures.Id(AppFeature.VehicleIdentity) }));
        Assert.IsFalse(NotificationSection.IsNotificationsFeatureEnabled([]));
        Assert.IsFalse(NotificationSection.IsNotificationsFeatureEnabled(null));
    }

    [TestMethod]
    public void NotificationEventTogglesNeedFeatureAndMaster()
    {
        Assert.IsTrue(NotificationSection.EventTogglesEnabled(featureEnabled: true, masterOn: true));
        Assert.IsFalse(NotificationSection.EventTogglesEnabled(featureEnabled: false, masterOn: true));
        Assert.IsFalse(NotificationSection.EventTogglesEnabled(featureEnabled: true, masterOn: false));
        Assert.IsFalse(NotificationSection.EventTogglesEnabled(featureEnabled: false, masterOn: false));
    }

    // ------------------------------------------------------------------ Composed weather

    private static IReadOnlyList<string> ComposedWeatherLines(NowVehicleSnapshot snapshot)
    {
        var method = typeof(CarInfoBuilder).Assembly
            .GetType("Hisingen.App.Views.ComposedTabPage", throwOnError: true)!
            .GetMethod("WeatherLines", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.IsNotNull(method, "ComposedTabPage.WeatherLines must stay a static seam.");
        return (IReadOnlyList<string>)method!.Invoke(null, [snapshot])!;
    }

    private static NowVehicleSnapshot WeatherSnapshot(string? temperature, string? condition) =>
        new(new NowPlacementContext(
                new NowVehicleContext(true, VehiclePowertrain.BatteryElectric),
                new NowCardTelemetry()),
            WeatherTemperatureText: temperature,
            WeatherConditionText: condition);

    [TestMethod]
    public void ComposedWeatherSplitsThePackedBlockWithoutDuplicatingTemperature()
    {
        var lines = ComposedWeatherLines(WeatherSnapshot(
            "8 °C", "Condition: Clear\nOutside temperature: 8 °C\nFeels like: 6 °C"));

        CollectionAssert.AreEqual(
            new[] { "Condition: Clear", "Outside temperature: 8 °C", "Feels like: 6 °C" },
            lines.ToArray());
        Assert.AreEqual(1, lines.Count(line => line.Contains("8 °C", StringComparison.Ordinal)),
            "The temperature must appear exactly once, from the packed block.");
    }

    [TestMethod]
    public void ComposedWeatherKeepsTemperatureWhenTheBlockOmitsIt()
    {
        var lines = ComposedWeatherLines(WeatherSnapshot("8 °C", "Clear"));

        CollectionAssert.AreEqual(new[] { "8 °C", "Clear" }, lines.ToArray());
    }

    // ------------------------------------------------------------------ Parking (source seam)

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string RepositoryRoot()
    {
        foreach (var start in new[] { Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"), AppContext.BaseDirectory })
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    [TestMethod]
    public void ParkingCachesAreConcurrentAndStalenessUsesReportAge()
    {
        var source = AppSource("App.NowParkingAddress.cs");

        StringAssert.Contains(source,
            "ConcurrentDictionary<TripHistoryScope, NowParkingAddress> nowParkingAddresses");
        StringAssert.Contains(source,
            "ConcurrentDictionary<TripHistoryScope, NowParkingAddressFailure> nowParkingAddressFailures");
        StringAssert.Contains(source, "ReportStale(reading, DateTimeOffset.UtcNow)");
        Assert.IsFalse(source.Contains("reading?.FetchedAt", StringComparison.Ordinal),
            "Parking staleness must not measure the fetch that carried the copy.");
        // The bucket/backoff decisions survive untouched.
        StringAssert.Contains(source, "ParkingBucket(location)");
        StringAssert.Contains(source, "NowLocationPrivacy.FailureActive(failure.CheckedAt, now)");
    }
}
