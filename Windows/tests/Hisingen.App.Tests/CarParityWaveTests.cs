using System.Linq;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// CAR-16..CAR-25: activity states, capability disclosure, freshness, row metadata, diagrams,
/// report/handover/passport exports and their accessibility names.
/// </summary>
[TestClass]
public sealed class CarParityWaveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FormatPolicy Format = new(LocaleCatalog.Fallback);

    private static string Text(string key, string fallback) => fallback;

    private static string Age(DateTimeOffset reported, DateTimeOffset now) =>
        $"{Math.Max(0, (int)(now - reported).TotalMinutes)}m ago";

    private static IReadOnlySet<AppFeature> Features(params AppFeature[] features) =>
        new HashSet<AppFeature>(features);

    private static IReadOnlyList<CarInfoSection> Build(
        CarInfoDetails details,
        IReadOnlySet<AppFeature> features,
        VehicleSpecifications? specifications = null,
        FactoryBuild? build = null,
        bool redact = false) =>
        CarInfoBuilder.Build(
            specifications,
            build,
            details,
            signedIn: true,
            enabledFeatures: features,
            capabilitySupported: true,
            supportedCategories: null,
            vehicleSleeping: false,
            locationConsent: true,
            redact: redact,
            now: Now,
            format: Format,
            age: Age,
            text: Text);

    private static IReadOnlyList<CarInfoSection> Build(
        CarInfoDetails details,
        params AppFeature[] features) =>
        Build(details, Features(features));

    [TestMethod]
    public void ActivityEmptyAndUnreadableAreDifferentStates()
    {
        var empty = Build(new CarInfoDetails { ActivityState = CarInfoState.Empty })
            .Single(section => section.AnchorId == "activity-history");
        var unreadable = Build(new CarInfoDetails { ActivityState = CarInfoState.Unreadable })
            .Single(section => section.AnchorId == "activity-history");

        var emptyRow = empty.Rows.Single();
        var unreadableRow = unreadable.Rows.Single();

        StringAssert.Contains(emptyRow.DetailTextValue, "No entries");
        StringAssert.Contains(unreadableRow.DetailTextValue, "could not be read");
        Assert.IsFalse(emptyRow.IsWarning);
    }

    [TestMethod]
    public void ActivityRowsKeepCommandAuditStateAndWarningMetadata()
    {
        var details = new CarInfoDetails
        {
            ActivityState = CarInfoState.Ready,
            Cards = new[]
            {
                new CarInfoCard("activity", "Activity History", "Service",
                    new[]
                    {
                        new CarInfoReading("Lock", "Confirmed",
                            "Remote command receipt", Now.AddMinutes(-2), isInfo: true),
                        new CarInfoReading("Open windows", "No observation",
                            "Remote command receipt", Now.AddMinutes(-1), isWarning: true)
                    })
            }
        };

        var activity = Build(details).Single(section => section.AnchorId == "activity-history");

        Assert.IsTrue(activity.Rows.Single(row => row.Label == "Lock").IsInfo);
        Assert.IsTrue(activity.Rows.Single(row => row.Label == "Open windows").IsWarning);
    }

    [TestMethod]
    public void CapabilityRowsShowPositiveAndNegativeFlagsAndRawDisclosure()
    {
        var details = new CarInfoDetails
        {
            AdvertisedCapabilities = new Dictionary<VehicleCapability, bool>
            {
                [VehicleCapability.Locks] = true,
                [VehicleCapability.Windows] = false
            },
            Cards = new[]
            {
                new CarInfoCard("provider-scope", "Provider Access & Scope", "Access",
                    new[]
                    {
                        new CarInfoReading("Account linked to vehicle", "Yes"),
                        new CarInfoReading("Raw field", "35.42: 7", isRaw: true)
                    })
            }
        };

        var capabilities = Build(details).Single(section => section.AnchorId == "capabilities");

        Assert.AreEqual("Reported supported",
            capabilities.Rows.Single(row => row.Label == "Locks").ValueText);
        var windows = capabilities.Rows.Single(row => row.Label == "Windows");
        Assert.AreEqual("Not reported", windows.ValueText);
        Assert.IsNotNull(windows.Reason);
        var raw = capabilities.Rows.Single(row => row.Label == "Raw field");
        Assert.IsTrue(raw.IsRaw);
        Assert.AreEqual(CarReadingKind.Raw, raw.Kind);
    }

    [TestMethod]
    public void FreshnessCarriesRelativeAndClockTimeSourceAndEventId()
    {
        var recent = Now.AddMinutes(-3);
        var old = Now.AddHours(-2);
        var specifications = new VehicleSpecifications(
            "VIN",
            Now,
            new Dictionary<SpecificationCategory, SpecificationObservation>
            {
                [SpecificationCategory.Identity] = new(
                    old, ReceivedAt: old.AddMinutes(8), Source: SpecificationSource.PolestarPortal,
                    EventId: "event-42"),
                [SpecificationCategory.Tyres] = new(recent, Source: SpecificationSource.PolestarGraphQL)
            });

        var freshness = Build(
                new CarInfoDetails(),
                Features(AppFeature.VehicleIdentity, AppFeature.TyreAndWarnings),
                specifications)
            .Single(section => section.AnchorId == "timestamp-details");

        var identity = freshness.Rows.Single(row => row.Label == "Factory Build & Identity");
        var tyres = freshness.Rows.Single(row => row.Label == "Tyres");

        StringAssert.Contains(identity.ValueText, "ago");
        StringAssert.Contains(identity.ValueText, "·");
        StringAssert.Contains(identity.Source!, "portal");
        Assert.AreEqual("event-42", identity.EventId);
        Assert.IsTrue(identity.IsWarning);
        Assert.IsFalse(tyres.IsWarning);
        StringAssert.Contains(identity.DetailText(Now, Age), "Event event-42");
    }

    [TestMethod]
    public void RowMetadataMarksServiceDueInfoAndRawFields()
    {
        var details = new CarInfoDetails
        {
            Service = new Service(DaysToService: 12, DistanceToServiceKm: 800),
            SoftwareRawFields = new[] { "Field 40: 1" }
        };

        var sections = Build(details, Features(AppFeature.VehicleHealth, AppFeature.SoftwareUpdates),
            build: new FactoryBuild("VIN", SoftwareVersion: "P3.1.9"));
        var service = sections.Single(section => section.AnchorId == "service");
        var software = sections.Single(section => section.AnchorId == "ota");

        Assert.IsTrue(service.Rows.Single(row => row.Label == "Next service").IsWarning);
        Assert.IsTrue(service.Rows.Single(row => row.Label == "Or by").IsWarning);
        var raw = software.Rows.Single(row => row.Label == "Raw field");
        Assert.IsTrue(raw.IsRaw);
        Assert.AreEqual(CarReadingKind.Raw, raw.Kind);
    }

    [TestMethod]
    public void OpeningAndTyreDiagramsUseDomainStateNotEnglishText()
    {
        var details = new CarInfoDetails
        {
            Cards = new[]
            {
                new CarInfoCard("openings", "Doors & openings", "Access",
                    new[]
                    {
                        new CarInfoReading("Förardörr", "Öppen", reportedAt: Now,
                            key: "frontLeftDoor", openingState: DomainOpeningState.Open),
                        new CarInfoReading("Soltak", "Stängd", reportedAt: Now,
                            key: "sunroof", openingState: DomainOpeningState.Closed)
                    }),
                new CarInfoCard("tyres", "Tyre status", "Access",
                    new[]
                    {
                        new CarInfoReading("Vänster fram", "Lågt tryck", reportedAt: Now,
                            tyrePosition: TyrePosition.FrontLeft,
                            tyreWarning: CarTyreWarning.Low,
                            tyreSensor: CarTyreSensor.Inferred),
                        new CarInfoReading("Höger fram", "OK", reportedAt: Now,
                            tyrePosition: TyrePosition.FrontRight,
                            tyreWarning: CarTyreWarning.None,
                            tyreSensor: CarTyreSensor.Inferred),
                        new CarInfoReading("Vänster bak", "OK", reportedAt: Now,
                            tyrePosition: TyrePosition.RearLeft,
                            tyreWarning: CarTyreWarning.None,
                            tyreSensor: CarTyreSensor.Inferred),
                        new CarInfoReading("Höger bak", "OK", reportedAt: Now,
                            tyrePosition: TyrePosition.RearRight,
                            tyreWarning: CarTyreWarning.None,
                            tyreSensor: CarTyreSensor.Inferred)
                    })
            }
        };

        var sections = Build(details,
            AppFeature.ExteriorStatus, AppFeature.TyreAndWarnings);
        var openings = sections.Single(section => section.AnchorId == "openings");
        var tyres = sections.Single(section => section.AnchorId == "tyres");

        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible,
            openings.FrontLeftDoorOpenVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed,
            openings.SunroofOpenVisibility);
        StringAssert.Contains(openings.OpeningAutomationName("frontLeftDoor"), "Öppen");
        StringAssert.Contains(openings.SummaryText, "1 open");

        Assert.AreEqual("Pressure warning", tyres.SummaryText);
        Assert.IsTrue(tyres.TyreUsesInferredWarnings);
        StringAssert.Contains(tyres.TyreSensorNote, "indirect TPMS");
        StringAssert.Contains(tyres.TyreCornerAutomationName(TyrePosition.FrontLeft), "Lågt tryck");
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible,
            tyres.FrontLeftLowVisibility);
    }

    [TestMethod]
    public void VehicleReportCarriesMacSummaryAndEstimateDisclaimer()
    {
        var context = ReportContext(redacted: false);
        var report = CarInfoExporter.VehicleReport(
            "Polestar 2", "LPSVSEDEEM1234567", Array.Empty<CarInfoSection>(),
            Now, Age, redact: false, context);

        StringAssert.Contains(report, "Data From: Polestar cloud · 2m ago");
        StringAssert.Contains(report, "Architecture: Battery electric");
        StringAssert.Contains(report, "Battery: 62 %");
        StringAssert.Contains(report, "Range: 380 km");
        StringAssert.Contains(report, "Charging: Charging");
        StringAssert.Contains(report, "Charge Target: 80 %");
        StringAssert.Contains(report, "Service Due: in 12");
        StringAssert.Contains(report, "Manufacturer Warranty:");
        StringAssert.Contains(report, "Calculated SoH:");
        StringAssert.Contains(report, "94");
        StringAssert.Contains(report, "Parking Address: Home street");
        StringAssert.Contains(report, "Calculated values are estimates");
    }

    [TestMethod]
    public void RedactedVehicleReportOmitsRegistrationParkingAndCoordinates()
    {
        var report = CarInfoExporter.VehicleReport(
            "Polestar 2", "LPSVSEDEEM1234567", Array.Empty<CarInfoSection>(),
            Now, Age, redact: true, ReportContext(redacted: true));

        Assert.IsFalse(report.Contains("ABC 123", StringComparison.Ordinal));
        Assert.IsFalse(report.Contains("Home street", StringComparison.Ordinal));
        Assert.IsFalse(report.Contains("59.32932", StringComparison.Ordinal));
        StringAssert.Contains(report, "Privacy redaction: On");
    }

    [TestMethod]
    public void PassportCsvCarriesWindowStickerFieldsEquipmentAndExportTime()
    {
        var csv = CarInfoExporter.PassportCsv(new CarPassportInput(
            "LPSVSEDEEM1234567", Now, Redact: false,
            ModelName: "Polestar 2", ModelYear: "2024", Nickname: "Family car",
            RegistrationNumber: "ABC 123", FactorySpecificationCode: "PNO34-9988",
            BuildWeek: "2024-W12", Market: "se", ExteriorColour: "Midnight",
            Upholstery: "Charcoal", DriveType: "AWD", EnginePowerKw: 300,
            Gearbox: "Automatic", GrossWeightKg: 2600, FuelType: "Electric",
            BatterySerial: "BAT-9", SoftwareVersion: "P3.1.9",
            ContentCodes: new[] { "CODE1", "CODE2" },
            Equipment: new[] { new CarHandoverField("NFC reader", "B-pillar", "GetMyCars") }));

        StringAssert.Contains(csv, "Nickname,Family car,Reader");
        StringAssert.Contains(csv, "Battery Pack Serial,BAT-9,GetMyCars");
        StringAssert.Contains(csv, "NFC reader,B-pillar,GetMyCars");
        StringAssert.Contains(csv, "Factory Content Codes,CODE1 · CODE2,GetMyCars");
        StringAssert.Contains(csv, "Exported,");
        StringAssert.Contains(csv, "2026-12-09T12:00:00.0000000+00:00");
    }

    [TestMethod]
    public void RedactedPassportCsvNeverCarriesTheVin()
    {
        var csv = CarInfoExporter.PassportCsv(new CarPassportInput(
            "LPSVSEDEEM1234567", Now, Redact: true, ModelName: "Polestar 2"));

        Assert.IsFalse(csv.Contains("LPSV", StringComparison.Ordinal));
        Assert.IsFalse(csv.Contains("Registration No,", StringComparison.Ordinal));
        StringAssert.Contains(csv, "Model,Polestar 2,Factory build");
    }

    [TestMethod]
    public void TheDeadAwardPassportSectionIsNotRendered()
    {
        var details = new CarInfoDetails
        {
            Cards = new[]
            {
                new CarInfoCard("awards", "Award Passport", "Specifications",
                    new[] { new CarInfoReading("Award", "Best car") })
            }
        };

        var sections = Build(details, AppFeature.VehicleIdentity);
        Assert.IsFalse(sections.Any(section => section.AnchorId is "award-passport" or "awards"));
    }

    [TestMethod]
    public async Task ASaveWithoutAWindowFailsWithAReadableNotice()
    {
        var text = await CarExportService.SaveTextAsync(0, "report", "Text", ".txt", "body");
        var bytes = await CarExportService.SaveBytesAsync(0, "report", "PDF", ".pdf", [1, 2]);
        var folder = await CarExportService.ExportFolderAsync(0, new CarHandoverPack(
            "pack", new[] { new CarHandoverFile("summary.html", "<html></html>") }));

        foreach (var result in new[] { text, bytes, folder })
        {
            Assert.AreEqual(CarExportOutcome.Failed, result.Outcome);
            StringAssert.Contains(result.Error!, "window");
        }
    }

    [TestMethod]
    public void ExportResultsDistinguishFailureCancelAndSuccess()
    {
        Assert.IsTrue(CarExportResult.Saved.Done);
        Assert.AreEqual(CarExportOutcome.Cancelled, CarExportResult.Cancelled.Outcome);
        Assert.IsNull(CarExportResult.Cancelled.Error);

        var failed = CarExportResult.Failed("The file could not be written.");
        Assert.AreEqual(CarExportOutcome.Failed, failed.Outcome);
        Assert.IsFalse(failed.Done);
        StringAssert.Contains(failed.Error!, "could not be written");
    }

    [TestMethod]
    public void DiagramAndReportLinksCarryAccessibleNames()
    {
        var section = new CarInfoSection("tyres", "Tyres", "Access",
            new[]
            {
                new CarInfoReading("Front left", "240 kPa", reportedAt: Now,
                    tyrePosition: TyrePosition.FrontLeft,
                    tyreWarning: CarTyreWarning.None,
                    tyreSensor: CarTyreSensor.Measured)
            });
        StringAssert.Contains(section.TyreSchematicAutomationName, "Front left");
        StringAssert.Contains(section.TyreSchematicAutomationName, "240 kPa");

        section.NavigationDestination = ViewSurface.Log;
        section.NavigationLabel = "Open battery history";
        Assert.AreEqual("Open battery history", section.NavigationAutomationName);

        var openings = new CarInfoSection("openings", "Doors", "Access",
            new[] { new CarInfoReading("Tailgate", "Open", reportedAt: Now,
                key: "tailgate", openingState: DomainOpeningState.Open) });
        StringAssert.Contains(openings.DoorsSchematicAutomationName, "Tailgate: Open");
        StringAssert.Contains(openings.OpeningAutomationName("tailgate"), "Open");
    }

    private static CarReportContext ReportContext(bool redacted) => new(
        "Polestar 2", "2024", "ABC 123", "internal-7",
        "Battery electric", Format, Now.AddMinutes(-2),
        Source: "Polestar cloud", DataAge: "2m ago",
        ChargingStateName: "Charging", ChargeTargetPercent: 80,
        OdometerKm: 12_345, BatteryPercent: 62, RangeKm: 380,
        ExteriorPaint: "Midnight", Upholstery: "Charcoal",
        BuildWeek: "2024-W12", FactorySpecificationCode: "PNO34-9988",
        Market: "se", SoftwareVersion: "P3.1.9", ServiceDueDays: 12,
        InServiceDate: Now.AddYears(-1), FactoryWarrantyUntil: Now.AddYears(2),
        BatteryHealth: new BatteryHealthEstimate(
            94.5, 94.5, 5.5, 70.9, 75, 380, 480, Now.AddDays(-2), false,
            BatteryHealthEstimator.FullChargeRangeMethod),
        ParkingAddress: redacted ? "Home street" : "Home street",
        Latitude: 59.32932, Longitude: 18.06858);
}
