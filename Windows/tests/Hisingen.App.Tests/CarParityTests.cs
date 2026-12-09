using System.Linq;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class CarParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FormatPolicy Format = new(LocaleCatalog.Fallback);

    private static IReadOnlySet<AppFeature> Features(params AppFeature[] features) =>
        new HashSet<AppFeature>(features);

    private static string Age(DateTimeOffset reported, DateTimeOffset now) => "just now";

    private static string Text(string key, string fallback) => fallback;

    [TestMethod]
    public void AnElevenMinuteRestingCarIsNeitherOldNorStale()
    {
        var reported = Now.AddMinutes(-11);

        Assert.IsFalse(CarFreshness.HasOldData(reported, Now, isCharging: false),
            "A resting car keeps the one-hour window.");
        Assert.IsFalse(CarFreshness.IsStale(reported, reported, Now, isCharging: false),
            "An eleven-minute reading is not a stale check.");
    }

    [TestMethod]
    public void ChargingUsesTheFifteenMinuteWindow()
    {
        Assert.IsFalse(CarFreshness.HasOldData(Now.AddMinutes(-15), Now, isCharging: true));
        Assert.IsTrue(CarFreshness.HasOldData(Now.AddMinutes(-15).AddSeconds(-1), Now, isCharging: true));
        Assert.IsFalse(CarFreshness.HasOldData(Now.AddMinutes(-16), Now, isCharging: false),
            "Sixteen minutes is still current for a resting car.");
    }

    [TestMethod]
    public void StaleNeedsTwoMinutesSinceTheLastPoll()
    {
        var reported = Now.AddHours(-2);
        Assert.IsTrue(CarFreshness.HasOldData(reported, Now, isCharging: false));
        Assert.IsFalse(CarFreshness.IsStale(reported, Now.AddSeconds(-119), Now, isCharging: false),
            "The two-minute poll grace still applies.");
        Assert.IsTrue(CarFreshness.IsStale(reported, Now.AddSeconds(-120), Now, isCharging: false));
    }

    [TestMethod]
    public void AnUnavailableVehicleIsAsleepEvenWhenTheReadingIsRecent()
    {
        Assert.IsTrue(CarFreshness.IsSleeping(
            Now.AddMinutes(-11), Now.AddMinutes(-11), Now,
            isCharging: false, vehicleAvailable: false));
        Assert.IsFalse(CarFreshness.IsSleeping(
            Now.AddMinutes(-11), Now.AddMinutes(-11), Now,
            isCharging: false, vehicleAvailable: true));
        Assert.IsFalse(CarFreshness.IsSleeping(
            Now.AddMinutes(-11), Now.AddMinutes(-11), Now,
            isCharging: true, vehicleAvailable: false),
            "A charging car is not labelled asleep.");

        Assert.AreEqual(CarReadingProvenance.Sleeping, CarFreshness.Classify(
            isCached: false,
            reportedAt: Now.AddMinutes(-11),
            fetchedAt: Now.AddMinutes(-11),
            now: Now,
            isCharging: false,
            vehicleSleeping: true));
        Assert.AreEqual(CarReadingProvenance.Current, CarFreshness.Classify(
            isCached: false,
            reportedAt: Now.AddMinutes(-11),
            fetchedAt: Now.AddMinutes(-11),
            now: Now,
            isCharging: false,
            vehicleSleeping: false));
        Assert.AreEqual(CarReadingProvenance.Current, CarFreshness.Classify(
            isCached: false,
            reportedAt: Now.AddMinutes(-11),
            fetchedAt: Now.AddMinutes(-11),
            now: Now,
            isCharging: true,
            vehicleSleeping: true));
    }

    [TestMethod]
    public void CopyVinRefusesUnderPrivacyAndNeverReturnsTheNotice()
    {
        Assert.IsNull(CarIdentityRules.CopyableVin(
            canExposeIdentity: true, redact: true, vin: "YV1ABCDEFGH123456"));
        Assert.AreEqual("YV1ABCDEFGH123456",
            CarIdentityRules.CopyableVin(
                canExposeIdentity: true, redact: false, vin: " YV1ABCDEFGH123456 "));
        Assert.IsNull(CarIdentityRules.CopyableVin(
            canExposeIdentity: false, redact: false, vin: "YV1ABCDEFGH123456"));
        Assert.IsNull(CarIdentityRules.CopyableVin(
            canExposeIdentity: true, redact: false, vin: "   "));
    }

    [TestMethod]
    public void MissingSectionAnchorsMapToTheirCompositionCards()
    {
        Assert.AreEqual(TabItemId.InfoFactoryBuild, CarSectionComposition.ItemFor("identity"));
        Assert.AreEqual(TabItemId.InfoFactoryBuild, CarSectionComposition.ItemFor("award-passport"));
        Assert.AreEqual(TabItemId.InfoChargeLocations, CarSectionComposition.ItemFor("saved-charge-locations"));
        Assert.AreEqual(TabItemId.InfoActivity, CarSectionComposition.ItemFor("activity-history"));
    }

    [TestMethod]
    public void TheMacFiltersCoverSpecsBatteryAndStatusSections()
    {
        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Specs, "overview"));
        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Specs, "factory-passport"));
        Assert.IsFalse(CarSectionComposition.Matches(CarInfoSegment.Specs, "parking"));

        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Battery, "powertrain"));
        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Battery, "battery-health"));
        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Battery, "saved-charge-locations"));
        Assert.IsFalse(CarSectionComposition.Matches(CarInfoSegment.Battery, "service"));

        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Status, "parking"));
        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Status, "tyres"));
        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.Status, "timestamp-details"));
        Assert.IsFalse(CarSectionComposition.Matches(CarInfoSegment.Status, "battery-health"));

        Assert.IsTrue(CarSectionComposition.Matches(CarInfoSegment.All, "anything"));
    }

    [TestMethod]
    public void AWithheldParkingRowStaysWithheldInsteadOfNotReported()
    {
        var details = new CarInfoDetails
        {
            Cards = new[]
            {
                new CarInfoCard("parking", "Parking", "Access",
                    new[]
                    {
                        new CarInfoReading("GPS coordinates", "Withheld",
                            reason: "Withheld — privacy redaction is on")
                    })
            }
        };

        var sections = CarInfoBuilder.Build(
            specifications: null,
            build: null,
            details: details,
            signedIn: true,
            enabledFeatures: Features(AppFeature.VehicleLocation),
            capabilitySupported: true,
            supportedCategories: null,
            vehicleSleeping: false,
            locationConsent: true,
            redact: true,
            now: Now,
            format: Format,
            age: Age,
            text: Text);

        var parking = sections.Single(section => section.AnchorId == "parking");
        var row = parking.Rows.Single(row => row.Label == "GPS coordinates");
        Assert.AreEqual("Withheld", row.ValueText);
    }
}
