using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Owner greeting (NOW-12) and per-card freshness (NOW-13 render half). The greeting gate is
/// tested at the producer seam in App.Garage and again at the page seam; freshness is tested
/// through the extraction the structured renderers draw from. No name is ever invented: a
/// missing name (Volvo reports none) yields no greeting on either seam.
/// </summary>
[TestClass]
public sealed class NowGreetingFreshnessTests
{
    private const string Vin = "YV1XD8251JA123456";

    [TestMethod]
    public void GreetingShowsOnlyWhenFeatureOnNotRedactedAndNamePresent()
    {
        Assert.AreEqual("Anna", App.GatedOwnerFirstName("Anna", greetingEnabled: true, redacted: false));
        Assert.AreEqual("Anna", App.GatedOwnerFirstName("  Anna  ", greetingEnabled: true, redacted: false));
    }

    [TestMethod]
    public void GreetingHiddenWhenFeatureOff()
    {
        Assert.IsNull(App.GatedOwnerFirstName("Anna", greetingEnabled: false, redacted: false));
    }

    [TestMethod]
    public void GreetingHiddenWhenRedacted()
    {
        Assert.IsNull(App.GatedOwnerFirstName("Anna", greetingEnabled: true, redacted: true));
    }

    [TestMethod]
    public void GreetingHiddenWithoutAReportedName()
    {
        Assert.IsNull(App.GatedOwnerFirstName(null, greetingEnabled: true, redacted: false));
        Assert.IsNull(App.GatedOwnerFirstName(string.Empty, greetingEnabled: true, redacted: false));
        Assert.IsNull(App.GatedOwnerFirstName("   ", greetingEnabled: true, redacted: false));
    }

    [TestMethod]
    public void VolvoVehicleCarriesNoGreetingName()
    {
        // Volvo has no given-name source: its adapter never sets OwnerFirstName, so the gate
        // stays closed for a Volvo car exactly as for an unnamed Polestar car.
        var volvo = new FleetVehicle(ProviderRegistry.VolvoProviderName, "acct", Vin);
        Assert.IsNull(volvo.OwnerFirstName);
        Assert.IsNull(App.GatedOwnerFirstName(volvo.OwnerFirstName, greetingEnabled: true, redacted: false));

        var adapter = ReadSource("Windows", "src", "Hisingen.Persistence", "Refresh", "VolvoProviderAdapter.cs");
        StringAssert.Contains(adapter, "class VolvoProviderAdapter");
        Assert.IsFalse(adapter.Contains("OwnerFirstName", StringComparison.Ordinal),
            "Volvo must never supply a greeting name.");
    }

    [TestMethod]
    public void FleetNormalizesOwnerFirstNamePerScope()
    {
        var fleet = new Fleet();
        fleet.Add(new[]
        {
            new FleetVehicle("polestar", "acct", Vin) { OwnerFirstName = "  Anna " },
            new FleetVehicle("polestar", "acct", "YV1XD8251JA654321") { OwnerFirstName = "   " }
        });

        var cars = fleet.For("polestar", "acct");
        Assert.AreEqual("Anna", cars.Single(car => car.Vin == Vin).OwnerFirstName);
        Assert.IsNull(cars.Single(car => car.Vin != Vin).OwnerFirstName);
    }

    [TestMethod]
    public void PageGateSuppressesGreetingWhenRedactedEvenIfProducerSuppliedIt()
    {
        Assert.AreEqual("Hi, Anna", NowPage.VisibleGreeting("Hi, Anna", privacyRedaction: false));
        Assert.IsNull(NowPage.VisibleGreeting("Hi, Anna", privacyRedaction: true));
        Assert.IsNull(NowPage.VisibleGreeting(null, privacyRedaction: false));
        Assert.IsNull(NowPage.VisibleGreeting("  ", privacyRedaction: false));
    }

    [TestMethod]
    public void ProducerUsesOwnerGreetingFeatureAndFormatsGreeting()
    {
        var garage = ReadSource("Windows", "src", "Hisingen.App", "App.Garage.cs");
        StringAssert.Contains(garage, "AppFeatures.Id(AppFeature.OwnerGreeting)");
        StringAssert.Contains(garage, "Localized(\"NowGreeting\", \"Hi, {0}\"");
        StringAssert.Contains(garage, "Greeting = OwnerGreetingOf(vehicle, redacted)");

        // The exact feature id the Settings toggle at SettingsPage.xaml.cs persists.
        Assert.AreEqual("owner-greeting", AppFeatures.Id(AppFeature.OwnerGreeting));
        Assert.IsTrue(AppFeatures.DefaultEnabled.Contains(AppFeature.OwnerGreeting));
    }

    [TestMethod]
    public void HeroHasOneGreetingLineOnly()
    {
        var xaml = ReadSource("Windows", "src", "Hisingen.App", "Views", "NowPage.xaml");
        Assert.AreEqual(1, xaml.Split("x:Name=\"GreetingLine\"").Length - 1);
        StringAssert.Contains(xaml, "Tag=\"Pii\"");

        var page = ReadSource("Windows", "src", "Hisingen.App", "Views", "NowPage.xaml.cs");
        StringAssert.Contains(page, "RenderGreeting();");
        StringAssert.Contains(page, "VisibleGreeting(");
    }

    [TestMethod]
    public void ReportedLineIsTheProducersAppendedLastLine()
    {
        Assert.AreEqual("Reported 5 min ago",
            NowPage.CardReportedLine(new[] { "Front left · Closed", "Reported 5 min ago" }));
        Assert.AreEqual("Reported just now",
            NowPage.CardReportedLine(new[] { "Reported just now" }));
    }

    [TestMethod]
    public void ReportedLineRejectsGenuineRowsAndNonFinalLines()
    {
        // A climate row legitimately starts with the same word; it is not a freshness line.
        Assert.IsNull(NowPage.CardReportedLine(new[] { "Climate system · Reported by the car" }));
        Assert.IsNull(NowPage.CardReportedLine(new[] { "Service due", "Reported by the car" }));
        // Only the appended final line qualifies.
        Assert.IsNull(NowPage.CardReportedLine(new[] { "Reported 5 min ago", "later line" }));
        Assert.IsNull(NowPage.CardReportedLine(new[] { "Front left · Closed" }));
        Assert.IsNull(NowPage.CardReportedLine(Array.Empty<string>()));
    }

    private static NowDetailCard OpeningsCard() => new(
        "Doors & openings",
        new[] { "Front left door · Closed", "Reported 5 min ago" },
        Openings: new NowOpeningsDetail([], Locked: true, TailgateLocked: true));

    private static NowLocationDetail LocationWithAge() => new(
        57.7, 11.97, null, null, null, null, null, null, null, DateTimeOffset.UtcNow, Withheld: false)
    {
        ReportedText = "Observed 3 min ago"
    };

    [TestMethod]
    public void StructuredCardsSurfaceReportedAge()
    {
        Assert.AreEqual("Reported 5 min ago", NowPage.CardFreshnessText(OpeningsCard(), summary: false));
        // Summary structured cards still carry the card's own age.
        Assert.AreEqual("Reported 5 min ago", NowPage.CardFreshnessText(OpeningsCard(), summary: true));

        var tyres = new NowDetailCard(
            "Tyre status",
            new[] { "Front left · 240 kPa", "Reported 2 h ago" },
            Tyres: new NowTyresDetail([], Summary: "Everything looks good", TemperatureNote: null, WarningLevelOnly: false));
        Assert.AreEqual("Reported 2 h ago", NowPage.CardFreshnessText(tyres, summary: false));

        var exceptions = new NowDetailCard(
            "Needs attention",
            new[] { "Service due", "Reported 9 min ago" },
            Rows: new[] { new NowDetailRow("Service due", AnchorId: "service") });
        Assert.AreEqual("Reported 9 min ago", NowPage.CardFreshnessText(exceptions, summary: false));

        var charging = new NowDetailCard(
            "Charging",
            new[] { "Charging", "Reported 1 min ago" },
            Charging: new NowChargingDetail(
                "Charging", 78, "78%", 80, "Target 80%",
                [], LastSessionText: null));
        Assert.AreEqual("Reported 1 min ago", NowPage.CardFreshnessText(charging, summary: false));
    }

    [TestMethod]
    public void PlainLinesCardsDrawNoSecondFreshnessLine()
    {
        // Plain-lines cards (e.g. Fuel & engine) already render every line, Reported included.
        var plain = new NowDetailCard("Fuel & engine", new[] { "42%", "Reported 5 min ago" });
        Assert.IsNull(NowPage.CardFreshnessText(plain, summary: false));
        Assert.IsNull(NowPage.CardFreshnessText(plain, summary: true));
    }

    [TestMethod]
    public void LocationFreshnessFillsOnlyTheSummaryGap()
    {
        var location = new NowDetailCard(
            "Parking location", new[] { "Observed 3 min ago" }, Location: LocationWithAge());
        // The full location card already draws ReportedText; the summary card returns before it.
        Assert.AreEqual("Observed 3 min ago", NowPage.CardFreshnessText(location, summary: true));
        Assert.IsNull(NowPage.CardFreshnessText(location, summary: false));

        var noAge = new NowDetailCard(
            "Parking location", Array.Empty<string>(),
            Location: new NowLocationDetail(
                57.7, 11.97, null, null, null, null, null, null, null, null, Withheld: false));
        Assert.IsNull(NowPage.CardFreshnessText(noAge, summary: true));
    }

    [TestMethod]
    public void StructuredRenderersCallTheFreshnessFooter()
    {
        var page = ReadSource("Windows", "src", "Hisingen.App", "Views", "NowPage.xaml.cs");
        // Once under the charging card, once after the other structured cards.
        Assert.AreEqual(2, page.Split("AddCardFreshness(panel, card, summary);").Length - 1);
    }

    [TestMethod]
    public void ProducerReportTimesCoverBothProvidersChargingKeys()
    {
        var now = ReadSource("Windows", "src", "Hisingen.App", "App.Now.cs");
        StringAssert.Contains(now, "reportedAt: ReadingTime(reading, \"chargingReportedAtUnixSeconds\")");
        StringAssert.Contains(now, "reportedAt: ReadingTime(reading, \"openingsReportedAtUnixSeconds\")");
        StringAssert.Contains(now, "reportedAt: ReadingTime(reading, \"healthReportedAtUnixSeconds\")");
        StringAssert.Contains(now, "Localized(\"NowObserved\", \"Reported {0}\"");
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
}
