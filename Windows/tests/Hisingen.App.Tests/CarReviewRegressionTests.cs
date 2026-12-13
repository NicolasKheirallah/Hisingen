using System.Linq;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class CarReviewRegressionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FormatPolicy Format = new(LocaleCatalog.Fallback);

    private static string Text(string key, string fallback) => fallback;

    private static IReadOnlySet<AppFeature> Features(params AppFeature[] features) =>
        new HashSet<AppFeature>(features);

    private static IReadOnlyList<CarInfoSection> Build(
        CarInfoDetails details,
        IReadOnlySet<AppFeature> features,
        FactoryBuild? build = null) =>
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
            redact: false,
            now: Now,
            format: Format,
            age: (_, _) => "just now",
            text: Text);

    private static CarInfoSection Section(string anchor) =>
        new(anchor, anchor, "Service", Array.Empty<CarInfoReading>());

    private static CarCommandCard Command(string id) =>
        new(id, id, "Reported", null, Array.Empty<CarCommandAction>());

    [TestMethod]
    public void HeaderVInAndFiguresFollowTheOverviewCardAndFilter()
    {
        Assert.IsTrue(CarChromeRules.ShowsHeader(true, true, CarInfoSegment.All));
        Assert.IsTrue(CarChromeRules.ShowsHeader(true, true, CarInfoSegment.Specs));
        Assert.IsFalse(CarChromeRules.ShowsHeader(true, true, CarInfoSegment.Battery));
        Assert.IsFalse(CarChromeRules.ShowsHeader(true, true, CarInfoSegment.Access));
        Assert.IsFalse(CarChromeRules.ShowsHeader(true, true, CarInfoSegment.Service));
        Assert.IsFalse(CarChromeRules.ShowsHeader(true, false, CarInfoSegment.All));
        Assert.IsFalse(CarChromeRules.ShowsHeader(false, true, CarInfoSegment.All));
    }

    [TestMethod]
    public void JumpMenuIncludesCommandCardsInTheSavedOrder()
    {
        var overview = Section("overview");
        var tyres = Section("tyres");
        var locks = Command("controls-locks");
        var windows = Command("controls-windows");
        var ranks = new Dictionary<string, int>
        {
            ["controls-locks"] = 1,
            ["overview"] = 2,
            ["controls-windows"] = 3,
            ["tyres"] = 4
        };

        var entries = CarJumpMenu.Build(
            new[] { overview, tyres },
            new[] { locks, windows },
            id => ranks.GetValueOrDefault(id, 99));

        CollectionAssert.AreEqual(
            new[] { "controls-locks", "overview", "controls-windows", "tyres" },
            entries.Select(entry => entry.Id).ToArray());
        CollectionAssert.AreEqual(
            new[] { true, false, true, false },
            entries.Select(entry => entry.IsCommand).ToArray());
    }

    [TestMethod]
    public void StudioImagesKeepEveryViewTheHostSuppliedAndStayNullWhenNoneDid()
    {
        var cached = new Uri("file:///C:/cache/render.png");
        var provider = new Uri("https://images.example.invalid/exterior.jpg");
        var interior = new Uri("https://images.example.invalid/interior.jpg");

        var images = CarStudioImages.Compose(cached, provider, interior)!;

        Assert.AreEqual(cached, images["exterior"]);
        Assert.AreEqual(interior, images["interior"]);
        Assert.IsNull(CarStudioImages.Compose(null, null, null));
        Assert.AreEqual(provider, CarStudioImages.Compose(null, provider, null)!["exterior"]);
    }

    [TestMethod]
    public void UsageModeIsNotAvailability()
    {
        Assert.AreEqual("Driving", CarConnectivityText.UsageMode("USAGE_MODE_DRIVING", Text));
        Assert.AreEqual("Inactive", CarConnectivityText.UsageMode("INACTIVE", Text));
        Assert.IsNull(CarConnectivityText.UsageMode("UNSPECIFIED", Text));
        Assert.IsNull(CarConnectivityText.UsageMode(null, Text));
    }

    [TestMethod]
    public void WarrantyMergeKeepsEveryProviderFieldAndLeavesUnsuppliedOnesAbsent()
    {
        var supplied = new Warranty(
            PlanName: "Factory plan",
            Status: "Active",
            FactoryValidUntil: Now.AddYears(3),
            BatteryValidUntil: Now.AddYears(8),
            BatteryLimitKm: 160_000,
            RoadsideValidUntil: Now.AddYears(3),
            IncludedMaintenance: true,
            CorrosionValidUntil: Now.AddYears(12),
            DigitalServicesValidUntil: Now.AddYears(4),
            AssistanceContact: "Roadside desk");

        var merged = CarWarranty.Merge(supplied, Now.AddYears(-1), 12_345)!;

        Assert.AreEqual("Factory plan", merged.PlanName);
        Assert.AreEqual("Active", merged.Status);
        Assert.AreEqual(Now.AddYears(3), merged.FactoryValidUntil!.Value);
        Assert.AreEqual(Now.AddYears(8), merged.BatteryValidUntil!.Value);
        Assert.AreEqual(160_000, merged.BatteryLimitKm);
        Assert.AreEqual(Now.AddYears(3), merged.RoadsideValidUntil!.Value);
        Assert.IsTrue(merged.IncludedMaintenance == true);
        Assert.AreEqual(Now.AddYears(12), merged.CorrosionValidUntil!.Value);
        Assert.AreEqual(Now.AddYears(4), merged.DigitalServicesValidUntil!.Value);
        Assert.AreEqual("Roadside desk", merged.AssistanceContact);
        Assert.AreEqual(Now.AddYears(-1), merged.InServiceDate!.Value);
        Assert.AreEqual(12_345d, merged.OdometerKm);
        Assert.IsNull(CarWarranty.Merge(null, null, null));
    }

    [TestMethod]
    public void WarrantyMapsEverySuppliedFieldAndOmitsTheRest()
    {
        var details = new CarInfoDetails
        {
            Warranty = new Warranty(
                PlanName: "Factory plan",
                Status: "Active",
                FactoryValidUntil: Now.AddYears(3),
                BatteryValidUntil: Now.AddYears(8),
                BatteryLimitKm: 160_000,
                RoadsideValidUntil: Now.AddYears(3),
                IncludedMaintenance: true,
                CorrosionValidUntil: Now.AddYears(12),
                DigitalServicesValidUntil: Now.AddYears(4),
                AssistanceContact: "Roadside desk",
                OdometerKm: 12_345)
        };

        var section = Build(details, Features())
            .Single(candidate => candidate.AnchorId == "warranty");
        var labels = section.Rows.Select(row => row.Label).ToArray();

        CollectionAssert.Contains(labels, "Plan");
        CollectionAssert.Contains(labels, "Status");
        CollectionAssert.Contains(labels, "Manufacturer warranty");
        CollectionAssert.Contains(labels, "EV battery cover (date)");
        CollectionAssert.Contains(labels, "EV battery cover (distance)");
        CollectionAssert.Contains(labels, "Roadside assistance");
        CollectionAssert.Contains(labels, "Corrosion protection");
        CollectionAssert.Contains(labels, "Digital services");
        CollectionAssert.Contains(labels, "Scheduled maintenance");
        CollectionAssert.Contains(labels, "Assistance contact");

        var onlyUndated = Build(
                new CarInfoDetails { Warranty = new Warranty(PlanName: "Plan only") },
                Features())
            .Single(candidate => candidate.AnchorId == "warranty");
        var onlyLabels = onlyUndated.Rows.Select(row => row.Label).ToArray();
        CollectionAssert.Contains(onlyLabels, "Plan");
        CollectionAssert.DoesNotContain(onlyLabels, "Manufacturer warranty");
        CollectionAssert.DoesNotContain(onlyLabels, "EV battery cover (date)");
        CollectionAssert.DoesNotContain(onlyLabels, "Status");
    }

    [TestMethod]
    public void BatteryDiagnosticsOmitEveryKeyTheCarDidNotReport()
    {
        var reading = new ReadingSnapshot(
            Now,
            new Dictionary<string, double?>
            {
                ["battery"] = 55,
                ["minutesToTargetDistance"] = 20
            },
            []);

        var card = CarBatteryDiagnostics.Build(reading, "Polestar", Format, Text)!;

        var labels = card.Rows.Select(row => row.Label).ToArray();
        CollectionAssert.Contains(labels, "Time to target distance");
        CollectionAssert.DoesNotContain(labels, "Power module");
        CollectionAssert.DoesNotContain(labels, "Average consumption");
        CollectionAssert.DoesNotContain(labels, "Power limit");
        CollectionAssert.DoesNotContain(labels, "Cold battery");
        Assert.AreEqual(2, card.Rows.Count);
    }

    [TestMethod]
    public void BatteryDiagnosticsCardIsAbsentWhenNoKeyIsReported()
    {
        var reading = new ReadingSnapshot(Now, new Dictionary<string, double?>(), []);

        Assert.IsNull(CarBatteryDiagnostics.Build(reading, "Polestar", Format, Text));
    }

    [TestMethod]
    public void PowertrainCarriesFuelAndTransmissionAndInteriorCarriesSteering()
    {
        var build = new FactoryBuild(
            "VIN", ModelName: "XC60", Gearbox: "AUTOMATIC", FuelType: "PETROL/ELECTRIC",
            SteeringOrientation: "LEFT");
        var details = new CarInfoDetails
        {
            HealthState = new VehicleHealthState(
                VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoXC60,
                50, 40, 18.8, Now, "2023")
        };

        var sections = Build(details, Features(AppFeature.VehicleIdentity), build);
        var powertrain = sections.Single(section => section.AnchorId == "powertrain");
        var interior = sections.Single(section => section.AnchorId == "interior");

        CollectionAssert.Contains(
            powertrain.Rows.Select(row => row.Label).ToArray(), "Fuel type");
        CollectionAssert.Contains(
            powertrain.Rows.Select(row => row.Label).ToArray(), "Transmission");
        CollectionAssert.Contains(
            interior.Rows.Select(row => row.Label).ToArray(), "Steering orientation");
        Assert.AreEqual(
            "Left-hand drive",
            interior.Rows.Single(row => row.Label == "Steering orientation").ValueText);
    }

    [TestMethod]
    public void AnUnknownYearPhevOmitsTheZeroBatteryPackRow()
    {
        var details = new CarInfoDetails
        {
            HealthState = new VehicleHealthState(
                VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoXC60,
                50, 40, 18.8, Now, ModelYear: null)
        };

        var section = Build(details, Features(AppFeature.BatteryDiagnostics))
            .Single(candidate => candidate.AnchorId == "battery-health");
        var labels = section.Rows.Select(row => row.Label).ToArray();

        CollectionAssert.DoesNotContain(labels, "Battery pack");
        Assert.IsFalse(section.Rows.Any(row => row.ValueText.Contains("0 kWh usable", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void AnUnknownYearPhevNeverPrintsAZeroNominalPack()
    {
        var details = new CarInfoDetails
        {
            HealthState = new VehicleHealthState(
                VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoXC60,
                100, 40, 18.8, Now, ModelYear: null),
            BatteryHealth = new BatteryHealthEstimate(
                95, 95, 5, 17.9, 18.8, null, null, Now, false,
                BatteryHealthEstimator.FullChargeRangeMethod)
        };

        var section = Build(details, Features(AppFeature.BatteryDiagnostics))
            .Single(candidate => candidate.AnchorId == "battery-health");

        Assert.IsFalse(section.Rows.Any(row => row.ValueText.Contains("0 kWh nominal", StringComparison.Ordinal)));
        Assert.IsTrue(section.Rows.Any(row =>
            row.ValueText.Contains(" of ", StringComparison.Ordinal)
            && row.ValueText.Contains("kWh reference", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void AirQualityAndBatteryRawFieldsReachTheirSections()
    {
        var details = new CarInfoDetails
        {
            HealthState = new VehicleHealthState(
                VehiclePowertrain.BatteryElectric, VehicleHealthModel.Polestar2,
                50, 300, 75, Now, "2024"),
            AirQualityRawFields = new[] { "Field 12: 99" },
            BatteryRawFields = new[] { "Field 31: 7" },
            Cards = new[]
            {
                new CarInfoCard("air-quality", "Air quality", "Access",
                    new[] { new CarInfoReading("Air quality index", "25 AQI") }),
                new CarInfoCard("battery-diagnostics", "Battery diagnostics", "Battery",
                    new[] { new CarInfoReading("State of charge", "55 %") })
            }
        };

        var sections = Build(
            details, Features(AppFeature.AirQuality, AppFeature.BatteryDiagnostics));

        var air = sections.Single(section => section.AnchorId == "air-quality");
        var battery = sections.Single(section => section.AnchorId == "battery-diagnostics");
        CollectionAssert.Contains(air.Rows.Select(row => row.ValueText).ToArray(), "Field 12: 99");
        CollectionAssert.Contains(battery.Rows.Select(row => row.ValueText).ToArray(), "Field 31: 7");
    }

    [TestMethod]
    public void AProviderShapedAirCardDoesNotDuplicateRawFields()
    {
        var details = new CarInfoDetails
        {
            AirQualityRawFields = new[] { "Field 12: 99", "Field 13: 4" },
            Cards = new[]
            {
                new CarInfoCard("air-quality", "CleanZone Air Quality", "Access",
                    new[]
                    {
                        new CarInfoReading("Air quality index", "25 AQI"),
                        new CarInfoReading("Raw field", "Field 12: 99")
                    })
            }
        };

        var air = Build(details, Features(AppFeature.AirQuality))
            .Single(section => section.AnchorId == "air-quality");
        var values = air.Rows.Select(row => row.Value).ToArray();

        Assert.AreEqual(1, values.Count(value => value == "Field 12: 99"));
        Assert.AreEqual(1, values.Count(value => value == "Field 13: 4"));
    }

    [TestMethod]
    public void SoftwareRawFieldsRenderOnce()
    {
        var details = new CarInfoDetails
        {
            SoftwareRawFields = new[] { "Field 40: 1" },
            Cards = new[]
            {
                new CarInfoCard("software", "Software", "Service",
                    new[] { new CarInfoReading("Installed version", "3.1.1") })
            }
        };

        var software = Build(details, Features(AppFeature.SoftwareUpdates))
            .Single(section => section.AnchorId == "ota");
        var values = software.Rows.Select(row => row.Value).ToArray();

        Assert.AreEqual(1, values.Count(value => value == "Field 40: 1"));
    }

    [TestMethod]
    public void OverviewJoinsTheJumpMenuAtItsCompositionRank()
    {
        var overview = CarChromeRules.OverviewSection(canExposeIdentity: true, overviewComposed: true);

        Assert.IsNotNull(overview);
        Assert.AreEqual("Overview", overview!.HeadingText);

        var tyres = Section("tyres");
        var locks = Command("controls-locks");
        var ranks = new Dictionary<string, int>
        {
            ["controls-locks"] = 1,
            ["overview"] = 2,
            ["tyres"] = 3
        };

        var entries = CarJumpMenu.Build(
            new[] { overview, tyres }, new[] { locks },
            id => ranks.GetValueOrDefault(id, 99));

        CollectionAssert.AreEqual(
            new[] { "controls-locks", "overview", "tyres" },
            entries.Select(entry => entry.Id).ToArray());
    }

    [TestMethod]
    public void OverviewLeavesTheJumpMenuWhenCompositionOrIdentityHidesIt()
    {
        Assert.IsNull(CarChromeRules.OverviewSection(canExposeIdentity: true, overviewComposed: false));
        Assert.IsNull(CarChromeRules.OverviewSection(canExposeIdentity: false, overviewComposed: true));
    }

    [TestMethod]
    public async Task HttpsHeroImageDownloadsOnceToATempFile()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "hisingen-hero-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = new byte[] { 1, 2, 3, 4 };
            var downloads = 0;
            var cache = new CarHeroImageCache(
                _ =>
                {
                    downloads++;
                    return Task.FromResult(bytes);
                },
                directory);
            var uri = new Uri("https://images.example.invalid/exterior.jpg");

            var first = await cache.ResolveAsync(uri);
            var second = await cache.ResolveAsync(uri);

            Assert.IsNotNull(first);
            Assert.AreEqual(first, second);
            Assert.AreEqual(1, downloads);
            StringAssert.EndsWith(first!, ".jpg");
            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(first!));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task AnOversizedHttpsHeroImageIsRejectedWithoutWritingAFile()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "hisingen-hero-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new CarHeroImageCache(
                _ => Task.FromResult(new byte[CarHeroImageCache.MaxBytes + 1]), directory);

            var path = await cache.ResolveAsync(
                new Uri("https://images.example.invalid/oversized.png"));

            Assert.IsNull(path);
            Assert.IsFalse(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task HeroImageCacheEvictsOldestFilesPastTheCountCap()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "hisingen-hero-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new CarHeroImageCache(
                _ => Task.FromResult(new byte[] { 1, 2, 3 }),
                directory,
                maxCachedFiles: 2,
                maxCachedBytes: CarHeroImageCache.MaxCachedBytes);
            var first = await cache.ResolveAsync(new Uri("https://images.example.invalid/first.jpg"));
            var second = await cache.ResolveAsync(new Uri("https://images.example.invalid/second.jpg"));
            var third = await cache.ResolveAsync(new Uri("https://images.example.invalid/third.jpg"));

            Assert.IsNotNull(first);
            Assert.IsFalse(File.Exists(first), "The oldest hero file must be evicted.");
            Assert.IsTrue(File.Exists(second));
            Assert.IsTrue(File.Exists(third));
            Assert.AreEqual(2, Directory.GetFiles(directory, "hero-*").Length);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task HeroImageCacheEvictsOldestFilesPastTheByteCap()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "hisingen-hero-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new CarHeroImageCache(
                _ => Task.FromResult(new byte[10]),
                directory,
                maxCachedFiles: CarHeroImageCache.MaxCachedFiles,
                maxCachedBytes: 25);
            var first = await cache.ResolveAsync(new Uri("https://images.example.invalid/first.png"));
            var second = await cache.ResolveAsync(new Uri("https://images.example.invalid/second.png"));
            var third = await cache.ResolveAsync(new Uri("https://images.example.invalid/third.png"));

            Assert.IsNotNull(first);
            Assert.IsFalse(File.Exists(first), "The oldest hero file must be evicted to fit the byte cap.");
            Assert.IsTrue(File.Exists(second));
            Assert.IsTrue(File.Exists(third));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task AFileHeroImageStaysLocalAndSkipsTheDownloader()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "hisingen-hero-test-" + Guid.NewGuid().ToString("N") + ".png");
        await File.WriteAllBytesAsync(path, new byte[] { 1 });
        try
        {
            var downloads = 0;
            var cache = new CarHeroImageCache(
                _ =>
                {
                    downloads++;
                    return Task.FromResult(Array.Empty<byte>());
                });

            Assert.AreEqual(path, await cache.ResolveAsync(new Uri(path)));
            Assert.AreEqual(0, downloads);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
