using System.Globalization;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Pure presentation vectors for the rebuilt Now cards. The UI mounts these strings and rows;
/// keeping the decisions here lets the warning matrix and charging vocabulary stay testable.
/// </summary>
[TestClass]
public sealed class NowCardPresentationTests
{
    [TestMethod]
    public void ExceptionRowsCoverEveryReportedCategoryAndRouteToItsAnchor()
    {
        var rows = NowExceptionPresentation.Rows(new NowExceptionInputs(
            AlarmTriggered: true,
            VehicleAvailable: false,
            ConnectivityReason: "Asleep",
            ServiceWarning: true,
            FluidWarnings: new[] { "Brake fluid warning" },
            Openings: new[]
            {
                new NowOpeningAttention("Front left door", true),
                new NowOpeningAttention("Hood", false)
            },
            TyresNeedingAttention: 2,
            HealthWarnings: new[]
            {
                new NowHealthWarning("Low-voltage battery warning", "battery-health")
            },
            ClimateError: "Reported by the car",
            ClimateWarning: "Reported by the car",
            TimerSync: "Climate timer change not confirmed",
            SoftwareFailed: true));

        CollectionAssert.AreEqual(
            new[]
            {
                "openings", "connectivity", "service", "fluids", "openings", "tyres",
                "battery-health", "climate", "climate", "controls-ota", "ota"
            },
            rows.Select(row => row.AnchorId!).ToArray());
        Assert.HasCount(11, rows);
        StringAssert.Contains(rows[4].Text, "Front left door");
        Assert.IsFalse(rows.Any(row => row.Text.Contains("Hood", StringComparison.Ordinal)));
        Assert.AreEqual(ViewSurface.Plan, rows[9].Destination);
    }

    [TestMethod]
    public void VolvoAvailabilityKnownCodesMapToTheMacOsSentences()
    {
        Assert.AreEqual("Vehicle has no internet connection",
            VolvoAvailabilityReasonText.ForCode("NO_INTERNET"));
        Assert.AreEqual("Vehicle is in power-saving mode",
            VolvoAvailabilityReasonText.ForCode("power_saving_mode"));
        Assert.AreEqual("Vehicle is currently in use",
            VolvoAvailabilityReasonText.ForCode("CAR_IN_USE"));
        Assert.AreEqual("Software update in progress",
            VolvoAvailabilityReasonText.ForCode("OTA_INSTALLATION_IN_PROGRESS"));
    }

    [TestMethod]
    public void VolvoAvailabilityUnknownCodesStayGeneric()
    {
        Assert.IsNull(VolvoAvailabilityReasonText.ForCode("SOME_FUTURE_REASON"));
        Assert.IsNull(VolvoAvailabilityReasonText.ForCode("UNSPECIFIED"));
        Assert.IsNull(VolvoAvailabilityReasonText.ForCode(null));
        Assert.IsNull(VolvoAvailabilityReasonText.ForCode("  "));
        Assert.IsNull(VolvoAvailabilityReasonText.ForCode("<b>later</b>"));

        var unknown = NowExceptionPresentation.Rows(new NowExceptionInputs(
            VehicleAvailable: false,
            ConnectivityReason: VolvoAvailabilityReasonText.ForCode("SOME_FUTURE_REASON")));
        Assert.HasCount(1, unknown);
        StringAssert.Contains(unknown[0].Text, "Unavailable");
        Assert.IsFalse(unknown[0].Text.Contains("SOME_FUTURE_REASON", StringComparison.Ordinal));

        var known = NowExceptionPresentation.Rows(new NowExceptionInputs(
            VehicleAvailable: false,
            ConnectivityReason: VolvoAvailabilityReasonText.ForCode("POWER_SAVING_MODE")));
        Assert.HasCount(1, known);
        StringAssert.Contains(known[0].Text, "power-saving");
    }

    [TestMethod]
    public void NoReportedExceptionLeavesTheCardEmpty()
    {
        Assert.AreEqual(0, NowExceptionPresentation.Rows(new NowExceptionInputs()).Count);
    }

    private static NowExceptionInputs DuplicationInputs() => new(
        AlarmTriggered: true,
        ServiceWarning: true,
        Openings: new[] { new NowOpeningAttention("Front left door", true) },
        TyresNeedingAttention: 2,
        HealthWarnings: new[]
        {
            new NowHealthWarning("Low-voltage battery warning", "battery-health")
        },
        ClimateError: "Reported by the car",
        SoftwareFailed: true);

    private static readonly NowAttentionKind[] RepresentedKinds =
        [NowAttentionKind.Alarm, NowAttentionKind.Tyres, NowAttentionKind.Software];

    [TestMethod]
    public void BothCardsPlacedSuppressTyreAndSoftwareDuplicatesButKeepDistinctFacts()
    {
        var rows = NowExceptionPresentation.Rows(
            DuplicationInputs(), RepresentedKinds, attentionPlaced: true, exceptionsPlaced: true);

        // Open-door and low-voltage rows share anchors with Alarm/LowBattery but are distinct
        // facts, so (kind, target) identity keeps them; tyres and software are represented.
        CollectionAssert.AreEqual(
            new[] { "service", "openings", "battery-health", "climate" },
            rows.Select(row => row.AnchorId!).ToArray());
        Assert.IsFalse(rows.Any(row => row.AnchorId == "tyres" || row.AnchorId == "ota"));
    }

    [TestMethod]
    public void AlarmStaysSingleAcrossBothCards()
    {
        var full = NowExceptionPresentation.Rows(DuplicationInputs());
        var deduped = NowExceptionPresentation.Rows(
            DuplicationInputs(), RepresentedKinds, attentionPlaced: true, exceptionsPlaced: true);

        Assert.AreEqual(1, full.Count(row => row.AnchorId == "openings"
            && row.Text.Contains(NowAttentionPresentation.Label(NowAttentionKind.Alarm))));
        Assert.AreEqual(0, deduped.Count(row => row.AnchorId == "openings"
            && row.Text.Contains(NowAttentionPresentation.Label(NowAttentionKind.Alarm))));
        // The one remaining alarm row is the Attention row, with the same "openings" target.
        Assert.AreEqual("openings", new NowAttentionFinding(NowAttentionKind.Alarm).CarAnchorId);
    }

    [TestMethod]
    public void SingleCardPlacementShowsExceptionsInFull()
    {
        var full = NowExceptionPresentation.Rows(DuplicationInputs());
        CollectionAssert.AreEqual(
            full.Select(row => row.AnchorId).ToArray(),
            NowExceptionPresentation.Rows(
                DuplicationInputs(), RepresentedKinds, attentionPlaced: true, exceptionsPlaced: false)
                .Select(row => row.AnchorId).ToArray());
        CollectionAssert.AreEqual(
            full.Select(row => row.AnchorId).ToArray(),
            NowExceptionPresentation.Rows(
                DuplicationInputs(), RepresentedKinds, attentionPlaced: false, exceptionsPlaced: true)
                .Select(row => row.AnchorId).ToArray());
    }

    [TestMethod]
    public void DedupeThatWouldEmptyExceptionsReturnsNoRowsSoTheCardCollapses()
    {
        var rows = NowExceptionPresentation.Rows(new NowExceptionInputs(
                AlarmTriggered: true, TyresNeedingAttention: 1, SoftwareFailed: true),
            RepresentedKinds, attentionPlaced: true, exceptionsPlaced: true);

        Assert.AreEqual(0, rows.Count);
    }

    [TestMethod]
    public void SoftwareWarningFlagRoutesToOtaWithoutDuplicatingASoftwareFailure()
    {
        var warningOnly = NowExceptionPresentation.Rows(new NowExceptionInputs(SoftwareWarning: true));
        Assert.AreEqual(1, warningOnly.Count(row => row.AnchorId == "ota"));

        var both = NowExceptionPresentation.Rows(new NowExceptionInputs(
            SoftwareFailed: true, SoftwareWarning: true));
        Assert.AreEqual(1, both.Count(row => row.AnchorId == "ota"));
    }

    [TestMethod]
    public void FallbackPlainLinesKeepTheirRoutingTargets()
    {
        // Lines are built through the same resource keys the producer writes, so the
        // vectors hold under any UI culture, not only English.
        string Text(string key, string fallback) => NowResources.Get(key, fallback);
        var rows = NowExceptionPresentation.FallbackRows(new[]
        {
            Text("NowWarning.serviceWarning", "Service due"),
            Text("NowWarning.lowVoltageBatteryWarning", "Low-voltage battery warning"),
            Text("NowWarning.softwareWarning", "Software warning"),
            Text("NowExceptionTyres", "Tyre pressure") + " · 1 tyre(s) need attention",
            string.Format(CultureInfo.CurrentCulture,
                Text("NowWarning.FailedLights", "Lamp failure: {0}"), "left lamp"),
            Text("NowExceptionTimerSync", "Timer sync"),
            "A future warning"
        });

        CollectionAssert.AreEqual(
            new string?[] { "service", "battery-health", "ota", "tyres", "lighting", "controls-ota", null },
            rows.Select(row => row.AnchorId).ToArray());
        Assert.AreEqual(ViewSurface.Plan, rows[5].Destination);
        Assert.IsTrue(rows.All(row => row.IsWarning));
    }

    [TestMethod]
    public void TyreTemperatureNoteOnlySpeaksBeyondTenDegreesFromReference()
    {
        Assert.IsNull(NowTyreTemperature.Note(new[] { 240d, 242d }, 20));
        Assert.IsNull(NowTyreTemperature.Note(new[] { 240d }, 12));
        Assert.IsNull(NowTyreTemperature.Note(Array.Empty<double>(), 5));

        var cold = NowTyreTemperature.Note(new[] { 240d, 240d }, 5);
        Assert.IsNotNull(cold);
        Assert.IsTrue(cold < 0);
        var hot = NowTyreTemperature.Note(new[] { 240d }, 35);
        Assert.IsNotNull(hot);
        Assert.IsTrue(hot > 0);
    }

    [TestMethod]
    public void ChargingVocabularyCoversEveryWireCodeItCanRender()
    {
        Assert.AreEqual("AC", NowChargingText.Type(2));
        Assert.AreEqual("DC", NowChargingText.Type(3));
        Assert.AreEqual("Providing power", NowChargingText.PowerState(4));
        Assert.AreEqual("Fault", NowChargingText.PowerState(5));
        Assert.AreEqual("Daily", NowChargingText.TargetMode(1));
        Assert.AreEqual("Long trip", NowChargingText.TargetMode(2));
        Assert.AreEqual("Custom", NowChargingText.TargetMode(3));
        Assert.AreEqual("42 min", NowChargingText.Duration(41.2));
        Assert.AreEqual("1 h 15 min", NowChargingText.Duration(75));
        Assert.AreEqual($"{12.3:0.#} kWh", NowChargingText.Energy(12_300));
    }

    [TestMethod]
    public void BottleneckNamesOnlyAProvedCause()
    {
        Assert.AreEqual("Charging is paused.",
            NowChargingText.Bottleneck(0, 16, 16, 4, charging: false, paused: true));
        Assert.AreEqual("The charging power module reported a fault.",
            NowChargingText.Bottleneck(0, 16, 16, 5, charging: true, paused: false));
        Assert.AreEqual("Charging is at the car's current limit.",
            NowChargingText.Bottleneck(11_000, 16, 16, 4, charging: true, paused: false));
        Assert.IsNull(NowChargingText.Bottleneck(11_000, 8, 16, 4, charging: true, paused: false));
    }

    [TestMethod]
    public void TyreReadingsDistinguishMeasuredPressureFromAnItpmsWarning()
    {
        var measured = new NowTyreReading("frontLeft", "Front left", 240, 250,
            NowTyreWarning.None, "No pressure warning")
        {
            PressureText = "240 kPa",
            ReferenceText = "250 kPa"
        };
        var itpms = new NowTyreReading("frontRight", "Front right", null, null,
            NowTyreWarning.Low, "Low pressure");
        var fault = new NowTyreReading("rearLeft", "Rear left", null, null,
            NowTyreWarning.SensorFault, "Sensor fault");

        Assert.IsFalse(measured.NeedsAttention);
        Assert.AreEqual("240 kPa", measured.PressureText);
        Assert.AreEqual("250 kPa", measured.ReferenceText);
        Assert.IsTrue(itpms.NeedsAttention);
        Assert.IsTrue(fault.NeedsAttention);
    }

    [TestMethod]
    public void ProducerRowsDedupeWhenBothCardsPlacedAndIgnorePlainLines()
    {
        var rows = App.ExceptionRowsOf(
            DuplicationInputs(), new[] { "A future warning" }, RepresentedKinds,
            attentionPlaced: true, exceptionsPlaced: true);

        CollectionAssert.AreEqual(
            new[] { "service", "openings", "battery-health", "climate" },
            rows.Select(row => row.AnchorId!).ToArray());
        Assert.IsFalse(rows.Any(row => row.Text.Contains("A future warning", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ProducerRowsStayEmptyWhenDedupeEmptiesThemDespitePlainWarnings()
    {
        var warnings = new[]
        {
            Text("NowExceptionTyres", "Tyre pressure") + " · 1 tyre(s) need attention",
            Text("NowWarning.softwareWarning", "Software warning")
        };
        var rows = App.ExceptionRowsOf(
            new NowExceptionInputs(
                AlarmTriggered: true, TyresNeedingAttention: 1, SoftwareFailed: true),
            warnings, RepresentedKinds, attentionPlaced: true, exceptionsPlaced: true);

        Assert.AreEqual(0, rows.Count);
    }

    [TestMethod]
    public void ProducerRowsShowInFullWhenEitherCardIsUnplaced()
    {
        var full = NowExceptionPresentation.Rows(DuplicationInputs());
        foreach (var (attentionPlaced, exceptionsPlaced) in new[]
        {
            (true, false), (false, true), (false, false)
        })
        {
            var rows = App.ExceptionRowsOf(
                DuplicationInputs(), Array.Empty<string>(), RepresentedKinds,
                attentionPlaced, exceptionsPlaced);
            CollectionAssert.AreEqual(
                full.Select(row => row.AnchorId).ToArray(),
                rows.Select(row => row.AnchorId).ToArray());
        }
    }

    [TestMethod]
    public void ProducerFallbackRowsRoutePlainLinesAndStillDedupe()
    {
        var warnings = new[]
        {
            Text("NowWarning.serviceWarning", "Service due"),
            Text("NowWarning.softwareWarning", "Software warning"),
            Text("NowExceptionTyres", "Tyre pressure") + " · 1 tyre(s) need attention"
        };

        var deduped = App.ExceptionRowsOf(
            new NowExceptionInputs(), warnings, RepresentedKinds,
            attentionPlaced: true, exceptionsPlaced: true);
        CollectionAssert.AreEqual(
            new[] { "service" }, deduped.Select(row => row.AnchorId!).ToArray());

        var unplaced = App.ExceptionRowsOf(
            new NowExceptionInputs(), warnings, RepresentedKinds,
            attentionPlaced: false, exceptionsPlaced: false);
        CollectionAssert.AreEqual(
            new[] { "service", "ota", "tyres" },
            unplaced.Select(row => row.AnchorId!).ToArray());
    }

    [TestMethod]
    public void ProducerGatesHealthRowsAndPlacesAttentionBeforeTheCards()
    {
        var now = ReadSource("Windows", "src", "Hisingen.App", "App.Now.cs");
        StringAssert.Contains(now, "ServiceWarning: healthWarningsEnabled");
        StringAssert.Contains(now, "FluidWarnings: healthWarningsEnabled");
        StringAssert.Contains(now, "HealthWarnings: healthWarningsEnabled");
        StringAssert.Contains(now,
            "SoftwareWarning: NowTelemetry.Flag(reading, \"softwareWarning\") == true");
        // The plain-lines fallback is gone from the card construction: an emptied
        // dedupe must collapse the card, not resurrect duplicates as bare text.
        Assert.IsFalse(now.Contains(
            "exceptionRows.Count > 0 ? exceptionRows.Select(row => row.Text) : warnings",
            StringComparison.Ordinal));

        var projection = ReadSource("Windows", "src", "Hisingen.App", "App.Projection.cs");
        var attentionAt = projection.IndexOf(
            "var attention = AttentionTextOf(signals, checks);", StringComparison.Ordinal);
        var cardsAt = projection.IndexOf("var cards = NowDetailCards(", StringComparison.Ordinal);
        Assert.IsTrue(attentionAt >= 0 && cardsAt > attentionAt,
            "Attention must be computed before the detail cards dedupe against it.");
        StringAssert.Contains(projection,
            "attentionPlaced: nowItems.Contains(TabItemId.VehicleAttention)");
        StringAssert.Contains(projection,
            "exceptionsPlaced: nowItems.Contains(TabItemId.VehicleExceptions)");
    }

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);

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
}
