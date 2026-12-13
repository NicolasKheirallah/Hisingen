using System.Globalization;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Exterior/power fallout from the live Car audit: decoded battery fields the diagnostics
/// card dropped, duplicated powertrain rows, and reason-free "not reported" rows for
/// optional fields the provider never sent.
/// </summary>
[TestClass]
public sealed class CarExteriorPowerRegressionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FormatPolicy Format = new(LocaleCatalog.Fallback);

    private static string Text(string key, string fallback) => fallback;

    private static IReadOnlyList<CarInfoSection> Build(
        CarInfoDetails details,
        IReadOnlySet<AppFeature> features,
        FactoryBuild? build = null,
        bool redact = false) =>
        CarInfoBuilder.Build(
            specifications: null,
            build: build,
            details: details,
            signedIn: true,
            enabledFeatures: features,
            capabilitySupported: true,
            supportedCategories: null,
            vehicleSleeping: false,
            locationConsent: true,
            redact: redact,
            now: Now,
            format: Format,
            age: (_, _) => "just now",
            text: Text);

    private static IReadOnlySet<AppFeature> Features(params AppFeature[] features) =>
        new HashSet<AppFeature>(features);

    [TestMethod]
    public void BatteryDiagnosticsDrawsEveryDecodedPowerField()
    {
        // The card formats numbers with the current culture, so pin one culture for the
        // whole arrange/act/assert and restore the previous one afterwards: the literal
        // expectations below must never depend on the ambient (or a leaked) culture.
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");

            // The portal golden battery payload decodes all of these keys; the card used to
            // drop the connection, type and discharge-energy rows entirely.
            var reading = new ReadingSnapshot(
                Now,
                new Dictionary<string, double?>
                {
                    ["battery"] = 78.5,
                    ["chargingPowerWatts"] = 48_500,
                    ["chargerConnection"] = 0,
                    ["chargingType"] = 3,
                    ["powerLimitKw"] = 240,
                    ["energyAvailableKwh"] = 62.4,
                    ["energyAvailableIncreaseKwh"] = 5.2
                },
                []);

            var card = CarBatteryDiagnostics.Build(reading, "Polestar", Format, Text)!;

            Assert.AreEqual("Connected",
                card.Rows.Single(row => row.Label == "Charger connection").Value);
            Assert.AreEqual("DC",
                card.Rows.Single(row => row.Label == "Charging type").Value);
            Assert.AreEqual("240 kW",
                card.Rows.Single(row => row.Label == "Power limit").Value);
            Assert.AreEqual("62.4 kWh",
                card.Rows.Single(row => row.Label == "Energy available").Value);
            Assert.AreEqual("5.2 kWh",
                card.Rows.Single(row => row.Label == "Energy available increase").Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [TestMethod]
    public void ChargeTargetRowReadsThePolestarTargetSocKey()
    {
        // A raw Polestar snapshot carries the target as "targetSoc", not the Volvo
        // "targetChargeLevelPercent" key the Car projection used to read alone.
        var reading = new ReadingSnapshot(
            Now,
            new Dictionary<string, double?>
            {
                ["battery"] = 55,
                ["targetSoc"] = 80
            },
            []);

        var card = CarBatteryDiagnostics.Build(reading, "Polestar", Format, Text)!;

        Assert.AreEqual("80 %",
            card.Rows.Single(row => row.Label == "Charge target").Value);
    }

    [TestMethod]
    public void PowertrainDoesNotDrawChargePortAndContentCodesTwice()
    {
        var details = new CarInfoDetails
        {
            ChargePort = "Left",
            ContentCodes = new[] { "EV05", "TP00" },
            FuelType = "Electric",
            Cards = new[]
            {
                new CarInfoCard("powertrain", "Powertrain & Specs", "Specifications",
                    new[]
                    {
                        new CarInfoReading("Motor / fuel", "Electric"),
                        new CarInfoReading("Charge port reference", "Left"),
                        new CarInfoReading("Factory content codes", "EV05 · TP00")
                    })
            }
        };

        var section = Build(details, Features(AppFeature.VehicleIdentity))
            .Single(candidate => candidate.AnchorId == "powertrain");

        Assert.AreEqual(1, section.Rows.Count(row => row.Label == "Charge port reference"));
        Assert.AreEqual(1, section.Rows.Count(row => row.Label == "Factory content codes"));
        Assert.IsFalse(section.Rows.Any(row => row.Label == "Fuel type"),
            "The equipment card's motor row already carries the fuel word.");
    }

    [TestMethod]
    public void FactoryPassportOmitsOptionalFieldsTheBuildDidNotReport()
    {
        var build = new FactoryBuild(
            "VIN", ModelName: "Polestar 2", ModelYear: "2023", Market: "SE");

        var sections = Build(new CarInfoDetails(), Features(AppFeature.VehicleIdentity), build);
        var passport = sections.Single(candidate => candidate.AnchorId == "factory-passport");
        var labels = passport.Rows.Select(row => row.Label).ToArray();

        CollectionAssert.Contains(labels, "Model");
        CollectionAssert.DoesNotContain(labels, "Exterior colour");
        CollectionAssert.DoesNotContain(labels, "Upholstery");
        CollectionAssert.DoesNotContain(labels, "Build date");
        Assert.IsFalse(passport.Rows.Any(row =>
            row.ValueText.Contains("Not reported", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void IdentitySectionOmitsAbsentOptionalRows()
    {
        var build = new FactoryBuild("VIN", Market: "SE");

        var sections = Build(new CarInfoDetails(), Features(AppFeature.VehicleIdentity), build);
        var identity = sections.Single(candidate => candidate.AnchorId == "identity");

        CollectionAssert.AreEqual(new[] { "Market" },
            identity.Rows.Select(row => row.Label).ToArray());
    }

    [TestMethod]
    public void ServiceOmitsWorkshopAndTriggerWhenUnreported()
    {
        var details = new CarInfoDetails
        {
            Service = new Service(DaysToService: 707, DistanceToServiceKm: 28_630)
        };

        var section = Build(details, Features(AppFeature.VehicleHealth))
            .Single(candidate => candidate.AnchorId == "service");
        var labels = section.Rows.Select(row => row.Label).ToArray();

        CollectionAssert.Contains(labels, "Days to service");
        CollectionAssert.DoesNotContain(labels, "Preferred workshop");
        CollectionAssert.DoesNotContain(labels, "Service trigger");
    }

    [TestMethod]
    public void SoftwareVersionIsDrawnOnceWhenBuildAndCardAgree()
    {
        var build = new FactoryBuild("VIN", SoftwareVersion: "5.0.10");
        var details = new CarInfoDetails
        {
            Cards = new[]
            {
                new CarInfoCard("software", "Software", "Service",
                    new[] { new CarInfoReading("Installed version", "5.0.10") })
            }
        };

        var section = Build(details, Features(AppFeature.SoftwareUpdates), build)
            .Single(candidate => candidate.AnchorId == "ota");

        Assert.AreEqual(1, section.Rows.Count(row => row.Value == "5.0.10"));
    }

    [TestMethod]
    public void RedactedFactoryPassportKeepsPublicRowsAndWithholdsPrivateOnes()
    {
        var build = new FactoryBuild(
            "VIN", ModelName: "Polestar 2", RegistrationNumber: "ABC 123");

        var sections = Build(
            new CarInfoDetails(), Features(AppFeature.VehicleIdentity), build, redact: true);
        var passport = sections.Single(candidate => candidate.AnchorId == "factory-passport");

        Assert.AreEqual("Polestar 2",
            passport.Rows.Single(row => row.Label == "Model").Value);
        Assert.IsFalse(passport.Rows.Any(row =>
            (row.Value ?? string.Empty).Contains("ABC 123", StringComparison.Ordinal)
            || string.Equals(row.Value, "VIN", StringComparison.Ordinal)),
            "Private identity values never reach a redacted passport.");
        Assert.IsFalse(passport.Rows.Any(row => row.Label == "Registration number"));
    }
}
