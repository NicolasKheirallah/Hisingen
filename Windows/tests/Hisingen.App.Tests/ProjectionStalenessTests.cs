using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Pins the host projection's report-age rules: staleness is measured from the car's report
/// time (not the fetch that carried a copy), the compact panel receives that verdict, the
/// compact finish reads each provider's own minutes-to-target key anchored to the report
/// instant, only service weather opens the weather UI, and Volvo gains the pre-cleaning and
/// windows capabilities from discovered commands or reported readings.
/// </summary>
[TestClass]
public sealed class ProjectionStalenessTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static ReadingSnapshot Reading(DateTimeOffset fetchedAt,
        params (string Key, double Value)[] values) =>
        new(fetchedAt,
            values.ToDictionary(value => value.Key, value => (double?)value.Value, StringComparer.Ordinal),
            Array.Empty<string>());

    private static double Seconds(DateTimeOffset at) => at.ToUnixTimeSeconds();

    [TestMethod]
    public void OldReportJustFetchedIsStale()
    {
        var reading = Reading(Now, ("reportedAtUnixSeconds", Seconds(Now.AddHours(-6))));

        Assert.IsTrue(App.ReportStale(reading, Now));
        Assert.AreEqual(Now.AddHours(-6), App.NewestReportTime(reading));
    }

    [TestMethod]
    public void FreshReportIsNotStale()
    {
        var reading = Reading(Now.AddMinutes(-1), ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-2))));

        Assert.IsFalse(App.ReportStale(reading, Now));
    }

    [TestMethod]
    public void MissingReportTimeIsStale()
    {
        var undated = Reading(Now, ("batteryChargeLevelPercent", 55d));

        Assert.IsTrue(App.ReportStale(undated, Now));
        Assert.IsTrue(App.ReportStale(null, Now));
        Assert.IsNull(App.NewestReportTime(undated));
    }

    [TestMethod]
    public void NewestReportTimeWinsOverOlderBatteryReport()
    {
        var reading = Reading(Now,
            ("reportedAtUnixSeconds", Seconds(Now.AddHours(-6))),
            (NowTelemetry.ChargingReportedAt, Seconds(Now.AddMinutes(-3))));

        Assert.AreEqual(Now.AddMinutes(-3), App.NewestReportTime(reading));
        Assert.IsFalse(App.ReportStale(reading, Now));
    }

    [TestMethod]
    public void ReportBeyondFutureGraceIsStale()
    {
        var reading = Reading(Now, ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(5))));

        Assert.IsTrue(App.ReportStale(reading, Now));
    }

    [TestMethod]
    public void CompactReceivesStaleFromOldReportAndStaysClosed()
    {
        var staleReading = Reading(Now, ("reportedAtUnixSeconds", Seconds(Now.AddHours(-6))));
        var freshReading = Reading(Now, ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-1))));

        CompactReadouts CompactFor(ReadingSnapshot reading) => CompactReadoutProjection.Project(
            new CompactVehicleReading(
                50d, DomainChargingState.Charging, 80d, 11_000d,
                CheckedAt: reading.FetchedAt,
                IsLocked: true, ClimateActive: false,
                MinutesToTarget: 30d,
                IsStale: App.ReportStale(reading, Now)));

        var stale = CompactFor(staleReading);
        Assert.IsTrue(stale.IsStale);
        Assert.IsTrue(stale.IsLastKnown);
        Assert.IsFalse(stale.IsLiveCharging);
        Assert.IsFalse(stale.Finish.HasValue);
        Assert.AreEqual(CompactControlVerb.None, stale.LockVerb);
        Assert.AreEqual(CompactControlVerb.None, stale.ClimateVerb);
        Assert.AreEqual(CompactControlVerb.None, stale.ChargingVerb);

        var fresh = CompactFor(freshReading);
        Assert.IsFalse(fresh.IsStale);
        Assert.IsFalse(fresh.IsLastKnown);
        Assert.IsTrue(fresh.IsLiveCharging);
    }

    [TestMethod]
    public void PolestarCompactMinutesUseToTargetKeyNotMinutesToFull()
    {
        // The shared estimated-time key holds Polestar's minutes-to-full (90) after the
        // adapter rename; the genuine time-to-target is under minutesToTarget (45).
        var reading = Reading(Now,
            (VolvoProvider.EstimatedChargingTimeKey, 90d),
            ("minutesToTarget", 45d),
            ("reportedAtUnixSeconds", Seconds(Now)));

        Assert.AreEqual(45d, App.CompactMinutesToTarget(reading, isPolestar: true));
    }

    [TestMethod]
    public void PolestarCompactMinutesWithoutToTargetIsNull()
    {
        var reading = Reading(Now,
            (VolvoProvider.EstimatedChargingTimeKey, 90d),
            ("reportedAtUnixSeconds", Seconds(Now)));

        Assert.IsNull(App.CompactMinutesToTarget(reading, isPolestar: true));
    }

    [TestMethod]
    public void VolvoCompactMinutesUseEstimatedKey()
    {
        var reading = Reading(Now,
            (VolvoProvider.EstimatedChargingTimeKey, 60d),
            ("minutesToTarget", 45d),
            ("reportedAtUnixSeconds", Seconds(Now)));

        Assert.AreEqual(60d, App.CompactMinutesToTarget(reading, isPolestar: false));
    }

    [TestMethod]
    public void CompactMinutesAreAnchoredToReportTimeNotFetchTime()
    {
        // Reported eight minutes before it was fetched: of a 60-minute estimate made at the
        // report instant, 52 minutes remain at fetch time.
        var volvo = Reading(Now,
            (VolvoProvider.EstimatedChargingTimeKey, 60d),
            ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-8))));
        var polestar = Reading(Now,
            ("minutesToTarget", 60d),
            (NowTelemetry.ChargingReportedAt, Seconds(Now.AddMinutes(-8))));

        Assert.AreEqual(52d, App.CompactMinutesToTarget(volvo, isPolestar: false));
        Assert.AreEqual(52d, App.CompactMinutesToTarget(polestar, isPolestar: true));
    }

    [TestMethod]
    public void CompactMinutesAlreadyElapsedAtReportAnchorAreNull()
    {
        var reading = Reading(Now,
            (VolvoProvider.EstimatedChargingTimeKey, 5d),
            ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-8))));

        Assert.IsNull(App.CompactMinutesToTarget(reading, isPolestar: false));
    }

    [TestMethod]
    public void TrayFinishAnchorsToReportTimeNotFetchTime()
    {
        // Reported eight minutes before it was fetched: a 60-minute estimate made at the
        // report instant finishes 52 minutes after the fetch, matching the compact panel.
        var byBatteryReport = Reading(Now,
            ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-8))));
        var byChargingReport = Reading(Now,
            (NowTelemetry.ChargingReportedAt, Seconds(Now.AddMinutes(-8))));

        Assert.AreEqual(Now.AddMinutes(52), App.ChargeFinishAtOf(byBatteryReport, 60d, Now));
        Assert.AreEqual(Now.AddMinutes(52), App.ChargeFinishAtOf(byChargingReport, 60d, Now));
    }

    [TestMethod]
    public void TrayFinishAlreadyElapsedAtReportAnchorIsNull()
    {
        var reading = Reading(Now,
            ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-8))));

        Assert.IsNull(App.ChargeFinishAtOf(reading, 5d, Now));
        Assert.IsNull(App.ChargeFinishAtOf(reading, 8d, Now));
    }

    [TestMethod]
    public void TrayFinishWithoutReportTimeAnchorsToFetchAndGuardsHold()
    {
        var reading = Reading(Now);

        Assert.AreEqual(Now.AddMinutes(60), App.ChargeFinishAtOf(reading, 60d, Now));
        Assert.IsNull(App.ChargeFinishAtOf(reading, 60d, Now.AddMinutes(61)));
        Assert.IsNull(App.ChargeFinishAtOf(reading, null, Now));
        Assert.IsNull(App.ChargeFinishAtOf(reading, -1d, Now));
        Assert.IsNull(App.ChargeFinishAtOf(reading, 10081d, Now));
        Assert.IsNull(App.ChargeFinishAtOf(null, 60d, Now));
    }

    [TestMethod]
    public void AmbientOnlyDoesNotOpenWeatherUi()
    {
        var reading = Reading(Now, ("ambientTemperatureCelsius", 21d));
        Assert.AreEqual(21d, reading.Values["ambientTemperatureCelsius"]);
        double? ambient = 21d;

        // No service reading (consent off): the weather gate stays closed even though the
        // car reported its ambient sensor, while the forecast input still sees ambient.
        Assert.IsFalse(App.HasServiceWeather(serviceTemperatureCelsius: null));
        Assert.AreEqual(21d, App.OutsideTemperature(ambient, serviceTemperatureCelsius: null));

        var features = new HashSet<NowFeatureFlag> { NowFeatureFlag.VehicleWeather };
        var context = new NowPlacementContext(
            new NowVehicleContext(true, VehiclePowertrain.BatteryElectric,
                SupportsWeather: App.HasServiceWeather(null)),
            new NowCardTelemetry(HasWeather: App.HasServiceWeather(null)));
        Assert.AreEqual(NowCardAvailability.NotSupported,
            NowCardKind.Weather.PlacementAvailability(features, context));
    }

    [TestMethod]
    public void ServiceWeatherOpensWeatherUi()
    {
        Assert.IsTrue(App.HasServiceWeather(12.5d));
        Assert.AreEqual(12.5d, App.OutsideTemperature(null, 12.5d));
        Assert.AreEqual(21d, App.OutsideTemperature(21d, 12.5d));

        var features = new HashSet<NowFeatureFlag> { NowFeatureFlag.VehicleWeather };
        var context = new NowPlacementContext(
            new NowVehicleContext(true, VehiclePowertrain.BatteryElectric, SupportsWeather: true),
            new NowCardTelemetry(HasWeather: true));
        Assert.AreEqual(NowCardAvailability.Drawable,
            NowCardKind.Weather.PlacementAvailability(features, context));
    }

    [TestMethod]
    public void VolvoCapabilitiesComeFromDiscoveredCommands()
    {
        var supported = new HashSet<CommandCase>
        {
            CommandCase.StartPreCleaning, CommandCase.OpenWindows, CommandCase.HonkAndFlash
        };
        var empty = Reading(Now);

        var capabilities = App.VolvoCapabilitiesOf(empty, supported);

        Assert.IsTrue(capabilities.Contains(NowCapability.PreCleaning));
        Assert.IsTrue(capabilities.Contains(NowCapability.Windows));
        Assert.IsTrue(capabilities.Contains(NowCapability.HonkAndFlash));
        Assert.IsFalse(capabilities.Contains(NowCapability.ChargeTarget));
    }

    [TestMethod]
    public void VolvoCapabilitiesComeFromReportedReadings()
    {
        var reading = Reading(Now,
            (NowTelemetry.Cleaning, 0d),
            ("frontLeftWindow", 2d),
            (VolvoProvider.TargetChargeLevelKey, 80d),
            (VolvoProvider.ChargingCurrentLimitKey, 16d));

        var capabilities = App.VolvoCapabilitiesOf(reading, NoCommands);

        Assert.IsTrue(capabilities.Contains(NowCapability.PreCleaning));
        Assert.IsTrue(capabilities.Contains(NowCapability.Windows));
        Assert.IsTrue(capabilities.Contains(NowCapability.ChargeTarget));
        Assert.IsTrue(capabilities.Contains(NowCapability.ChargingCurrentLimit));
        Assert.IsFalse(capabilities.Contains(NowCapability.HonkAndFlash));
    }

    [TestMethod]
    public void VolvoCapabilitiesStayEmptyWhenNothingIsReported()
    {
        var capabilities = App.VolvoCapabilitiesOf(Reading(Now), NoCommands);

        Assert.AreEqual(0, capabilities.Count);
    }

    // F2 addendum (agent 19): FiguresOf and Target() read the charge target from both the
    // shared Volvo key and Polestar's unaliased "targetSoc" key, Volvo key first as in
    // VehicleReadouts. Neither key stays the unreported (dash) path.
    [TestMethod]
    public void PolestarKeyedChargeTargetReachesProjection()
    {
        var polestar = Reading(Now, ("targetSoc", 80d));
        var volvo = Reading(Now, (VolvoProvider.TargetChargeLevelKey, 75d));
        var neither = Reading(Now, ("batteryChargeLevelPercent", 50d));
        var both = Reading(Now,
            (VolvoProvider.TargetChargeLevelKey, 75d), ("targetSoc", 80d));

        Assert.AreEqual(80, App.Target(polestar));
        Assert.AreEqual(75, App.Target(volvo));
        Assert.IsNull(App.Target(neither));
        Assert.AreEqual(75, App.Target(both));
    }

    // Agent-29 add-on: tyre support comes from reported tyre readings plus the tyre feature,
    // and an unsupported Tyres card never drags the Now status to Partial.
    [TestMethod]
    public void TyreSupportRequiresReadingsAndFeature()
    {
        var noTyres = Reading(Now, ("batteryChargeLevelPercent", 50d));
        var pressure = Reading(Now, (NowTelemetry.TyrePressure("frontLeft"), 210d));
        var warningOnly = Reading(Now, (NowTelemetry.TyreWarning("rearRight"), 1d));

        Assert.IsFalse(App.TyresSupported(noTyres, tyreFeatureEnabled: true));
        Assert.IsFalse(App.TyresSupported(pressure, tyreFeatureEnabled: false));
        Assert.IsFalse(App.TyresSupported(null, tyreFeatureEnabled: true));
        Assert.IsTrue(App.TyresSupported(pressure, tyreFeatureEnabled: true));
        Assert.IsTrue(App.TyresSupported(warningOnly, tyreFeatureEnabled: true));
    }

    [TestMethod]
    public void UnsupportedTyresCardDoesNotPinStatusToPartial()
    {
        var features = new HashSet<NowFeatureFlag> { NowFeatureFlag.TyreAndWarnings };

        string Reason(bool supportsTyres, bool tyreHasReading)
        {
            var placement = new NowPlacementContext(
                new NowVehicleContext(true, VehiclePowertrain.BatteryElectric,
                    SupportsTyres: supportsTyres),
                new NowCardTelemetry());
            var snapshot = new NowVehicleSnapshot(
                placement,
                BatteryText: "50%",
                RangeText: "200 km",
                ChargingStateText: "Charging",
                DetailCards: new Dictionary<NowCardKind, NowDetailCard>
                {
                    [NowCardKind.Tyres] = new("Tyres", Array.Empty<string>(), HasReading: tyreHasReading)
                },
                IsSignedIn: true);
            return NowStatusPresentation.ComputeReason(snapshot, placement, features);
        }

        // No tyre readings reported: the always-drawn unavailable card is excluded, so the
        // reported hero readings keep the status at Reported instead of Partial.
        Assert.AreEqual("reported", Reason(supportsTyres: false, tyreHasReading: false));
        // Supported and reporting: normal counting resumes in both directions.
        Assert.AreEqual("partial", Reason(supportsTyres: true, tyreHasReading: false));
        Assert.AreEqual("reported", Reason(supportsTyres: true, tyreHasReading: true));
    }

    // Agent-58 add-on (R2-A P1-1): openings support is reading-based like tyres, never
    // derived from the always-drawn unavailable card, and an unsupported Openings card
    // never drags the Now status to Partial.
    [TestMethod]
    public void OpeningSupportRequiresReadingsAndFeature()
    {
        var noOpenings = Reading(Now, ("batteryChargeLevelPercent", 50d));
        var closed = Reading(Now, ("frontLeftDoor", 2d));
        var open = Reading(Now, ("tailgate", 1d));
        var unknownOnly = Reading(Now, ("hood", 0d));

        Assert.IsFalse(App.OpeningsSupported(noOpenings, exteriorFeatureEnabled: true));
        Assert.IsFalse(App.OpeningsSupported(closed, exteriorFeatureEnabled: false));
        Assert.IsFalse(App.OpeningsSupported(null, exteriorFeatureEnabled: true));
        Assert.IsFalse(App.OpeningsSupported(unknownOnly, exteriorFeatureEnabled: true));
        Assert.IsTrue(App.OpeningsSupported(closed, exteriorFeatureEnabled: true));
        Assert.IsTrue(App.OpeningsSupported(open, exteriorFeatureEnabled: true));
    }

    [TestMethod]
    public void OpeningsPlacementFollowsReadingBasedSupport()
    {
        var features = new HashSet<NowFeatureFlag> { NowFeatureFlag.ExteriorStatus };

        NowPlacementContext Context(bool supportsOpenings, bool hasOpenings) => new(
            new NowVehicleContext(true, VehiclePowertrain.BatteryElectric,
                SupportsOpenings: supportsOpenings),
            new NowCardTelemetry(HasOpenings: hasOpenings));

        // No openings reported: support is false, so the card is NotSupported even if a
        // telemetry flag were set; reported support draws only with a reading present.
        Assert.AreEqual(NowCardAvailability.NotSupported,
            NowCardKind.Openings.PlacementAvailability(features, Context(supportsOpenings: false, hasOpenings: false)));
        Assert.AreEqual(NowCardAvailability.NotSupported,
            NowCardKind.Openings.PlacementAvailability(features, Context(supportsOpenings: false, hasOpenings: true)));
        Assert.AreEqual(NowCardAvailability.Drawable,
            NowCardKind.Openings.PlacementAvailability(features, Context(supportsOpenings: true, hasOpenings: true)));
        Assert.AreEqual(NowCardAvailability.NotReported,
            NowCardKind.Openings.PlacementAvailability(features, Context(supportsOpenings: true, hasOpenings: false)));
        // Feature off is its own availability, checked before vehicle support.
        Assert.AreEqual(NowCardAvailability.SwitchedOff,
            NowCardKind.Openings.PlacementAvailability(
                new HashSet<NowFeatureFlag>(), Context(supportsOpenings: true, hasOpenings: true)));
    }

    [TestMethod]
    public void UnsupportedOpeningsCardDoesNotPinStatusToPartial()
    {
        string Reason(bool supportsOpenings, bool openingsHasReading,
            IReadOnlySet<NowFeatureFlag> features)
        {
            var placement = new NowPlacementContext(
                new NowVehicleContext(true, VehiclePowertrain.BatteryElectric,
                    SupportsOpenings: supportsOpenings),
                new NowCardTelemetry());
            var snapshot = new NowVehicleSnapshot(
                placement,
                BatteryText: "50%",
                RangeText: "200 km",
                ChargingStateText: "Charging",
                ReadinessText: "Ready",
                DetailCards: new Dictionary<NowCardKind, NowDetailCard>
                {
                    [NowCardKind.Openings] = new("Doors & openings", Array.Empty<string>(), HasReading: openingsHasReading)
                },
                IsSignedIn: true);
            return NowStatusPresentation.ComputeReason(snapshot, placement, features);
        }

        var exteriorOn = new HashSet<NowFeatureFlag> { NowFeatureFlag.ExteriorStatus };
        // No openings reported: the always-drawn unavailable card is excluded, so the
        // reported hero readings keep the status at Reported instead of Partial.
        Assert.AreEqual("reported", Reason(supportsOpenings: false, openingsHasReading: false, exteriorOn));
        // Supported and reporting: normal counting resumes in both directions.
        Assert.AreEqual("partial", Reason(supportsOpenings: true, openingsHasReading: false, exteriorOn));
        Assert.AreEqual("reported", Reason(supportsOpenings: true, openingsHasReading: true, exteriorOn));
        // Feature off (another feature keeps the status gate open): still excluded.
        Assert.AreEqual("reported", Reason(
            supportsOpenings: true, openingsHasReading: false,
            new HashSet<NowFeatureFlag> { NowFeatureFlag.VehicleWeather }));
    }

    // Agent-58 add-on (R2-A P2-4): one staleness verdict everywhere. A just-fetched copy
    // with no report times is stale in the projection, the readiness attention check and
    // the instant the freshness line names; a fresh charging report behind an old battery
    // report is fresh in all of them.
    [TestMethod]
    public void FetchFreshWithoutReportTimesIsStaleEverywhere()
    {
        var undated = Reading(Now, ("batteryChargeLevelPercent", 55d));
        var fresh = Reading(Now, ("reportedAtUnixSeconds", Seconds(Now.AddMinutes(-1))));

        Assert.IsTrue(App.ReportStale(undated, Now));
        Assert.IsTrue(App.FreshnessIsStale(undated, isCached: false, Now));
        Assert.IsNull(App.FreshnessReportedAt(undated));
        // An absent, uncached snapshot still says nothing in the readiness list.
        Assert.IsFalse(App.FreshnessIsStale(null, isCached: false, Now));
        // A cached copy is stale even when its report time is fresh.
        Assert.IsTrue(App.FreshnessIsStale(fresh, isCached: true, Now));
        Assert.IsFalse(App.FreshnessIsStale(fresh, isCached: false, Now));
    }

    [TestMethod]
    public void BatteryOldChargingFreshAgreesWithFreshText()
    {
        var reading = Reading(Now,
            ("reportedAtUnixSeconds", Seconds(Now.AddHours(-6))),
            (NowTelemetry.ChargingReportedAt, Seconds(Now.AddMinutes(-3))));

        Assert.IsFalse(App.ReportStale(reading, Now));
        Assert.IsFalse(App.FreshnessIsStale(reading, isCached: false, Now));
        // FreshnessOf names this instant as "Reported", so the text agrees with IsStale.
        Assert.AreEqual(Now.AddMinutes(-3), App.FreshnessReportedAt(reading));
    }

    // Agent-58 add-on (R2-A P2-1): "Moving now" needs both speed and freshness.
    [TestMethod]
    public void LocationMovingRequiresFreshReport()
    {
        Assert.IsTrue(NowPage.LocationIsMoving(50d, fresh: true));
        Assert.IsFalse(NowPage.LocationIsMoving(50d, fresh: false));
        Assert.IsFalse(NowPage.LocationIsMoving(3d, fresh: true));
        Assert.IsFalse(NowPage.LocationIsMoving(0d, fresh: true));
        Assert.IsFalse(NowPage.LocationIsMoving(null, fresh: true));
    }

    // Agent-58 add-on (R2-A P2-9 + wiring): absent limits and a charging override with
    // no intent emit a specific BlockReason at the producer, the readiness verdicts run
    // through the projection helper, and openings support is no longer card-derived.
    [TestMethod]
    public void ProducerWiringMatchesUnifiedVerdicts()
    {
        var now = ReadSource("Windows", "src", "Hisingen.App", "App.Now.cs");
        StringAssert.Contains(now, "else if (!charging.IsActivelyCharging())");
        StringAssert.Contains(now, "Block(NowQuickControl.Charging,");
        StringAssert.Contains(now, "Block(NowQuickControl.ChargeLimit,");
        StringAssert.Contains(now, "Block(NowQuickControl.CurrentLimit,");

        var readiness = ReadSource("Windows", "src", "Hisingen.App", "App.Readiness.cs");
        StringAssert.Contains(readiness, "ReportStale(reading, at)");
        StringAssert.Contains(readiness, "FreshnessReportedAt(current)");

        var projection = ReadSource("Windows", "src", "Hisingen.App", "App.Projection.cs");
        // Agent 77: support is still reading-based (never card-derived) but latches per
        // scope, so a snapshot dropping opening readings cannot unmount a drawn card.
        StringAssert.Contains(projection,
            "SupportsOpenings: StickyOpeningsSupport(openingsSupportedNow,");
        Assert.IsFalse(projection.Contains("cards.ContainsKey(NowCardKind.Openings)",
            StringComparison.Ordinal));

        var page = ReadSource("Windows", "src", "Hisingen.App", "Views", "NowPage.xaml.cs");
        StringAssert.Contains(page, "LocationIsMoving(detail.SpeedKmh, fresh)");
        Assert.IsFalse(page.Contains("var moving = detail.SpeedKmh is > 3;",
            StringComparison.Ordinal));
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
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

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }

    private static readonly IReadOnlySet<CommandCase> NoCommands = new HashSet<CommandCase>();
}
