using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class CarInfoBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FormatPolicy Format = new(LocaleCatalog.Fallback);

    private static IReadOnlySet<AppFeature> Features(params AppFeature[] features) =>
        new HashSet<AppFeature>(features);

    private static string Age(DateTimeOffset reported, DateTimeOffset now) => "just now";

    private static string Text(string key, string fallback) => fallback;

    private static IReadOnlyList<CarInfoSection> Build(
        CarInfoDetails details, IReadOnlySet<AppFeature> features) =>
        CarInfoBuilder.Build(
            specifications: null,
            build: null,
            details: details,
            signedIn: true,
            enabledFeatures: features,
            capabilitySupported: true,
            supportedCategories: null,
            vehicleSleeping: false,
            locationConsent: true,
            redact: false,
            now: Now,
            format: Format,
            age: Age,
            text: Text);

    [TestMethod]
    public void DegradedVolvoReadingsBecomeReasonRowsOnlyWhereTheValueIsMissing()
    {
        var reading = new ReadingSnapshot(Now,
            new Dictionary<string, double?>
            {
                [VolvoProvider.BatteryChargeLevelKey] = null,
                [VolvoProvider.ChargingPowerKey] = null,
                [VolvoProvider.OdometerKey] = 42317d,
                [NowTelemetry.VehicleAvailable] = 0d
            },
            new[] { "batteryChargeLevelPercent" })
        {
            Reasons = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["batteryChargeLevel"] = "PROPERTY_NOT_FOUND",
                ["chargingPower"] = "<script>alert(1)</script>",
                ["odometer"] = "PROPERTY_NOT_SUPPORTED",
                ["availabilityStatus"] = "POWER_SAVING_MODE"
            }
        };

        var rows = VolvoDegradedReadings.Rows(reading, "Volvo cloud", Text);

        Assert.AreEqual("Battery charge level|Availability",
            string.Join("|", rows.Select(row => row.Label)));
        Assert.IsTrue(rows.All(row => !row.HasValue));
        Assert.AreEqual("PROPERTY_NOT_FOUND", rows[0].Reason);
        StringAssert.Contains(rows[0].DetailTextValue, "PROPERTY_NOT_FOUND");
        Assert.AreEqual("POWER_SAVING_MODE", rows[1].Reason);
    }

    [TestMethod]
    public void NoDegradedVolvoReadingLeavesNoRows()
    {
        Assert.AreEqual(0, VolvoDegradedReadings.Rows(null, "Volvo cloud", Text).Count);
        var healthy = new ReadingSnapshot(Now,
            new Dictionary<string, double?> { [VolvoProvider.BatteryChargeLevelKey] = 68d },
            Array.Empty<string>());
        Assert.AreEqual(0, VolvoDegradedReadings.Rows(healthy, "Volvo cloud", Text).Count);
    }

    [TestMethod]
    public void IdentityOffHidesIdentityButNotWeather()
    {
        var details = new CarInfoDetails
        {
            Cards = new CarInfoCard[]
            {
                new("weather", "Weather", "Status",
                    new CarInfoReading[] { new("Temperature", "12 °C") })
            }
        };

        var weatherOn = Build(details, Features(AppFeature.VehicleWeather));
        Assert.IsTrue(weatherOn.Any(section => section.AnchorId == "weather"),
            "Weather has its own feature switch.");

        var weatherOff = Build(details, Features(AppFeature.VehicleIdentity));
        Assert.IsFalse(weatherOff.Any(section => section.AnchorId == "weather"),
            "Switching identity on must not bypass the weather switch.");
    }

    [TestMethod]
    public void AFeatureOffProducesAnExplicitGateInsteadOfInventedRows()
    {
        var sections = Build(new CarInfoDetails(), Features());

        Assert.IsFalse(sections.SelectMany(section => section.Rows)
                .Any(row => row.Value is "12 °C" or "Not reported by this vehicle"
                    && row.Label.Contains("Temperature", StringComparison.Ordinal)),
            "No reading is invented for a switched-off feature.");
    }

    [TestMethod]
    public void ACommandWithNoHostIsDisabledWithAReadableReason()
    {
        var context = new CarCommandContext
        {
            SignedIn = true,
            HostAvailable = false,
            RemoteControlsOptedIn = true,
            EnabledFeatures = Features(AppFeature.RemoteLocks),
            Commands = new Dictionary<CommandCase, CarCommandAvailability>
            {
                [CommandCase.Lock] = new(CommandCase.Lock, true, true, null)
            }
        };

        var cards = CarInfoBuilder.BuildCommands(context, Text);
        var lockAction = cards.SelectMany(card => card.Actions)
            .Single(action => action.Command == CommandCase.Lock);

        Assert.IsFalse(lockAction.IsEnabled);
        StringAssert.Contains(lockAction.Reason!, "aren't connected");
    }

    [TestMethod]
    public void ACommandWithNoCapabilityIsNeverOffered()
    {
        var context = new CarCommandContext
        {
            SignedIn = true,
            HostAvailable = true,
            RemoteControlsOptedIn = true,
            EnabledFeatures = Features(AppFeature.RemoteLocks),
            Commands = new Dictionary<CommandCase, CarCommandAvailability>
            {
                [CommandCase.Lock] = new(CommandCase.Lock, false, false, "Unsupported")
            }
        };

        var cards = CarInfoBuilder.BuildCommands(context, Text);
        Assert.IsFalse(cards.SelectMany(card => card.Actions)
            .Any(action => action.Command == CommandCase.Lock));
    }
}
