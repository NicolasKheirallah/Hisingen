using System;
using System.Collections.Generic;
using System.Linq;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Deterministic vectors for the Car specifications and section-jump contracts.</summary>
[TestClass]
public sealed class VehicleSpecificationsTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static IReadOnlyDictionary<SpecificationCategory, SpecificationObservation> Observations(
        params (SpecificationCategory Category, SpecificationObservation Observation)[] entries)
        => entries.ToDictionary(entry => entry.Category, entry => entry.Observation);

    [TestMethod]
    public void EveryCategoryHasAStableOrdinalAndOneJumpSection()
    {
        var values = Enum.GetValues<SpecificationCategory>();
        Assert.AreEqual(15, values.Length);

        foreach (var category in values)
        {
            Assert.IsTrue(category.IsKnown(), category.ToString());
            Assert.IsTrue((int)category > 0, category.ToString());

            var section = SpecificationCatalog.For(category);
            Assert.IsTrue(section.HasValue, category.ToString());
            Assert.AreEqual(category, section!.Value.Category);
            Assert.IsFalse(string.IsNullOrWhiteSpace(section.Value.AnchorId));
            Assert.IsFalse(string.IsNullOrWhiteSpace(section.Value.Title));
            Assert.IsFalse(string.IsNullOrWhiteSpace(section.Value.CompositionItemId));
        }
    }

    [TestMethod]
    public void SectionsFollowThePublishedDisplayOrder()
    {
        var ordered = SpecificationCategories.InDisplayOrder;
        CollectionAssert.AreEqual(
            ordered.ToArray(),
            SpecificationCatalog.Sections.Select(section => section.Category).ToArray());

        for (var i = 0; i < ordered.Count; i++)
        {
            Assert.AreEqual(i, ordered[i].DisplayIndex());
            if (i > 0)
            {
                Assert.IsTrue((int)ordered[i] > (int)ordered[i - 1]);
            }
        }
    }

    [TestMethod]
    public void SectionAnchorsAndUpstreamItemIdsAreStable()
    {
        var expected = new Dictionary<SpecificationCategory, (string Anchor, string Item)>
        {
            [SpecificationCategory.Identity] = ("identity", "info-factory-build"),
            [SpecificationCategory.Parking] = ("parking", "info-location"),
            [SpecificationCategory.Openings] = ("openings", "info-doors"),
            [SpecificationCategory.Tyres] = ("tyres", "info-tyres"),
            [SpecificationCategory.Fluids] = ("fluids", "info-fluids"),
            [SpecificationCategory.Lighting] = ("lighting", "info-fluids"),
            [SpecificationCategory.Powertrain] = ("powertrain", "info-powertrain"),
            [SpecificationCategory.Exterior] = ("exterior", "info-exterior"),
            [SpecificationCategory.Interior] = ("interior", "info-interior"),
            [SpecificationCategory.Connectivity] = ("connectivity", "info-connectivity"),
            [SpecificationCategory.Service] = ("service", "info-service"),
            [SpecificationCategory.Warranty] = ("warranty", "info-warranty"),
            [SpecificationCategory.Ota] = ("ota", "info-software"),
            [SpecificationCategory.Capabilities] = ("capabilities", "info-capabilities"),
            [SpecificationCategory.TimestampDetails] = ("timestamp-details", "info-freshness")
        };

        foreach (var (category, ids) in expected)
        {
            var section = SpecificationCatalog.For(category)!.Value;
            Assert.AreEqual(ids.Anchor, section.AnchorId);
            Assert.AreEqual(ids.Item, section.CompositionItemId);
            Assert.AreEqual(section, SpecificationCatalog.ForAnchor(ids.Anchor)!.Value);
        }

        Assert.AreEqual(15, SpecificationCatalog.Sections.Select(section => section.AnchorId).Distinct().Count());
        Assert.IsNull(SpecificationCatalog.ForAnchor(null));
        Assert.IsNull(SpecificationCatalog.ForAnchor("missing"));
    }

    [TestMethod]
    public void EvaluateReturnsNotSignedInBeforeEveryOtherGate()
    {
        foreach (var category in Enum.GetValues<SpecificationCategory>())
        {
            Assert.AreEqual(SpecificationAvailabilityCode.NotSignedIn,
                SpecificationAvailability.Evaluate(category, false, false, false, false));
            Assert.AreEqual(SpecificationAvailabilityCode.NotSignedIn,
                SpecificationAvailability.Evaluate(category, true, true, true, false));
            Assert.AreEqual(SpecificationAvailabilityCode.NotSignedIn,
                SpecificationAvailability.Evaluate(category, true, true, true, false, false));
        }
    }

    [TestMethod]
    public void EvaluateReturnsSwitchedOffBeforeCapabilityAndObservation()
    {
        var category = SpecificationCategory.Powertrain;
        Assert.AreEqual(SpecificationAvailabilityCode.SwitchedOff,
            SpecificationAvailability.Evaluate(category, false, true, false, true));
        Assert.AreEqual(SpecificationAvailabilityCode.SwitchedOff,
            SpecificationAvailability.Evaluate(category, false, false, true, true));
        Assert.AreEqual(SpecificationAvailabilityCode.SwitchedOff,
            SpecificationAvailability.Evaluate(category, false, true, true, true, false));
    }

    [TestMethod]
    public void EvaluateReturnsNotSupportedBeforeAnyObservation()
    {
        var category = SpecificationCategory.Ota;
        Assert.AreEqual(SpecificationAvailabilityCode.NotSupported,
            SpecificationAvailability.Evaluate(category, true, true, true, true, false));
        Assert.AreEqual(SpecificationAvailabilityCode.NotSupported,
            SpecificationAvailability.Evaluate(category, true, false, false, true, false));
        Assert.AreEqual(SpecificationAvailabilityCode.NotSupported,
            SpecificationAvailability.Evaluate((SpecificationCategory)999, true, true, false, true));
    }

    [TestMethod]
    public void EvaluateLabelsCachedObservationsEvenWhenTheProviderReported()
    {
        var category = SpecificationCategory.Tyres;
        Assert.AreEqual(SpecificationAvailabilityCode.Cached,
            SpecificationAvailability.Evaluate(category, true, false, true, true));
        Assert.AreEqual(SpecificationAvailabilityCode.Cached,
            SpecificationAvailability.Evaluate(category, true, true, true, true));
    }

    [TestMethod]
    public void EvaluateReportsAvailableOnlyForAFreshProviderReport()
    {
        Assert.AreEqual(SpecificationAvailabilityCode.Available,
            SpecificationAvailability.Evaluate(SpecificationCategory.Service, true, true, false, true));
    }

    [TestMethod]
    public void MissingReportIsNotReportedAndNeverRenderable()
    {
        var verdict = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Warranty, true, false, false, true);

        Assert.AreEqual(SpecificationAvailabilityCode.NotReported, verdict.Code);
        Assert.AreEqual(SpecificationCategory.Warranty, verdict.Category);
        Assert.IsFalse(verdict.IsRenderable);
        Assert.IsTrue(verdict.IsUnavailable);
        Assert.AreEqual("not-reported", verdict.CodeText);
    }

    [TestMethod]
    public void UnknownAndZeroValuedVerdictsAreNeverAvailable()
    {
        Assert.IsFalse(Enum.IsDefined(typeof(SpecificationAvailabilityCode), 0));
        foreach (var code in Enum.GetValues<SpecificationAvailabilityCode>())
        {
            Assert.IsTrue((int)code > 0, code.ToString());
        }

        var unknownCategory = (SpecificationCategory)0;
        Assert.IsFalse(unknownCategory.IsKnown());
        Assert.AreEqual(-1, unknownCategory.DisplayIndex());
        Assert.AreEqual(SpecificationAvailabilityCode.NotSupported,
            SpecificationAvailability.Evaluate(unknownCategory, true, true, false, true));

        Assert.AreEqual("not-reported", default(SpecificationAvailabilityCode).Text());
        Assert.IsFalse(new SpecificationAvailabilityVerdict(SpecificationCategory.Identity, default).IsRenderable);
    }

    [TestMethod]
    public void AvailabilityCodesHaveStableText()
    {
        Assert.AreEqual("available", SpecificationAvailabilityCode.Available.Text());
        Assert.AreEqual("cached", SpecificationAvailabilityCode.Cached.Text());
        Assert.AreEqual("not-reported", SpecificationAvailabilityCode.NotReported.Text());
        Assert.AreEqual("switched-off", SpecificationAvailabilityCode.SwitchedOff.Text());
        Assert.AreEqual("not-signed-in", SpecificationAvailabilityCode.NotSignedIn.Text());
        Assert.AreEqual("not-supported", SpecificationAvailabilityCode.NotSupported.Text());
    }

    [TestMethod]
    public void SourceLabelsNameTheTransportTheReaderSees()
    {
        Assert.AreEqual("Polestar GraphQL", SpecificationSource.PolestarGraphQL.DisplayName());
        Assert.AreEqual("Polestar cloud", SpecificationSource.PolestarCloud.DisplayName());
        Assert.AreEqual("Polestar portal", SpecificationSource.PolestarPortal.DisplayName());
        Assert.AreEqual("Live stream", SpecificationSource.LiveStream.DisplayName());
        Assert.AreEqual("Weather service", SpecificationSource.WeatherService.DisplayName());
        Assert.AreEqual("Volvo cloud", SpecificationSource.VolvoCloud.DisplayName());
        Assert.AreEqual("Unknown", SpecificationSource.Unknown.DisplayName());

        Assert.AreEqual("App", SpecificationSource.PolestarGraphQL.ReadoutWord());
        Assert.AreEqual("gRPC", SpecificationSource.PolestarCloud.ReadoutWord());
        Assert.AreEqual("Portal", SpecificationSource.PolestarPortal.ReadoutWord());
        Assert.AreEqual("Live", SpecificationSource.LiveStream.ReadoutWord());
        Assert.AreEqual("Weather", SpecificationSource.WeatherService.ReadoutWord());
        Assert.AreEqual("Volvo", SpecificationSource.VolvoCloud.ReadoutWord());
        Assert.IsNull(SpecificationSource.Unknown.ReadoutWord());
    }

    [TestMethod]
    public void ProvenanceDistinguishesReportedOfflineCopyAndUnknown()
    {
        Assert.AreEqual("Reported", SpecificationProvenance.Raw.Label());
        Assert.AreEqual("Offline copy", SpecificationProvenance.Cached.Label());
        Assert.AreEqual("Unknown", SpecificationProvenance.Unknown.Label());

        var raw = new SpecificationObservation(Now, Source: SpecificationSource.VolvoCloud);
        Assert.AreEqual(SpecificationProvenance.Raw, raw.Provenance);
        Assert.AreEqual(SpecificationProvenance.Cached, (raw with { IsCached = true }).Provenance);
        Assert.AreEqual(SpecificationProvenance.Unknown, new SpecificationObservation(Now).Provenance);
    }

    [TestMethod]
    public void IngestLagAppearsOnlyWhenTheQueueDelayIsVisible()
    {
        Assert.IsNull(new SpecificationObservation(Now, Now.AddSeconds(30), SpecificationSource.PolestarPortal)
            .IngestLagMinutes);
        Assert.AreEqual(1, new SpecificationObservation(Now, Now.AddSeconds(61), SpecificationSource.PolestarPortal)
            .IngestLagMinutes);
        Assert.AreEqual(2, new SpecificationObservation(Now, Now.AddMinutes(2.5), SpecificationSource.PolestarPortal)
            .IngestLagMinutes);
        Assert.IsNull(new SpecificationObservation(Now, null, SpecificationSource.PolestarPortal).IngestLagMinutes);
    }

    [TestMethod]
    public void TimestampDetailsCarryAgeSourceAndProvenance()
    {
        var observation = new SpecificationObservation(
            Now.AddMinutes(-5), Now.AddMinutes(-3), SpecificationSource.PolestarPortal);
        var details = observation.Details(Now);

        Assert.AreEqual(TimeSpan.FromMinutes(5), details.Age);
        Assert.AreEqual("5m ago", details.RelativeAgeText);
        Assert.AreEqual(2, details.IngestLagMinutes);
        Assert.AreEqual("Portal", details.SourceWord);
        Assert.AreEqual("Reported", details.ProvenanceLabel);

        var defaultTransport = new SpecificationObservation(Now, null, SpecificationSource.PolestarGraphQL)
            .Details(Now);
        Assert.IsNull(defaultTransport.SourceWord);

        var cached = (observation with { IsCached = true }).Details(Now);
        Assert.AreEqual("Offline copy", cached.ProvenanceLabel);
    }

    [TestMethod]
    public void SpecificationsExposeTimestampDetailsPerCategory()
    {
        var snapshot = new VehicleSpecifications(
            "VIN",
            Now,
            Observations(
                (SpecificationCategory.Tyres,
                    new SpecificationObservation(Now.AddMinutes(-2), null, SpecificationSource.VolvoCloud)),
                (SpecificationCategory.Parking,
                    new SpecificationObservation(Now.AddMinutes(-9), null, SpecificationSource.PolestarPortal, true))),
            Now.AddMinutes(-1),
            ServedByFallback: true);

        Assert.IsTrue(snapshot.HasReportedDates);
        Assert.AreEqual(Now.AddMinutes(-2), snapshot.ReportedAt(SpecificationCategory.Tyres));
        Assert.IsNull(snapshot.ReportedAt(SpecificationCategory.Service));
        Assert.AreEqual(SpecificationSource.VolvoCloud, snapshot.SourceFor(SpecificationCategory.Tyres));
        Assert.AreEqual(SpecificationSource.Unknown, snapshot.SourceFor(SpecificationCategory.Service));
        Assert.AreEqual(SpecificationProvenance.Raw, snapshot.Provenance(SpecificationCategory.Tyres));
        Assert.AreEqual(SpecificationProvenance.Cached, snapshot.Provenance(SpecificationCategory.Parking));
        Assert.AreEqual("Offline copy", snapshot.ProvenanceLabel(SpecificationCategory.Parking));
        Assert.AreEqual("Unknown", snapshot.ProvenanceLabel(SpecificationCategory.Service));
        Assert.IsTrue(snapshot.ServedByFallback);

        var details = snapshot.TimestampDetails(SpecificationCategory.Tyres, Now);
        Assert.IsTrue(details.HasValue);
        Assert.AreEqual("Volvo", details!.Value.SourceWord);
        Assert.IsNull(snapshot.TimestampDetails(SpecificationCategory.Service, Now));

        var offline = new VehicleSpecifications("VIN", Now, Observations(), IsCached: true);
        Assert.IsFalse(offline.HasReportedDates);
        Assert.AreEqual(SpecificationProvenance.Cached, offline.Provenance(SpecificationCategory.Tyres));
    }

    [TestMethod]
    public void FactoryBuildUsesIsoWeekAndNeverInventsABuildDate()
    {
        var dated = new FactoryBuild("VIN", BuildDate: Now.AddDays(-10), StructureWeek: "2026-W01");
        Assert.AreEqual(10, dated.AgeDaysAt(Now));
        Assert.AreEqual($"2026-W{ISOWeekNumber(Now.AddDays(-10)):D2}", dated.BuildWeekLabel);
        Assert.IsTrue(dated.HasIdentity);

        var raw = new FactoryBuild("VIN", StructureWeek: "2025-W48");
        Assert.AreEqual("2025-W48", raw.BuildWeekLabel);
        Assert.IsNull(raw.AgeDaysAt(Now));

        var empty = new FactoryBuild(string.Empty);
        Assert.IsFalse(empty.HasIdentity);
        Assert.IsNull(empty.BuildWeekLabel);
    }

    private static int ISOWeekNumber(DateTimeOffset date)
        => System.Globalization.ISOWeek.GetWeekOfYear(date.UtcDateTime);

    [TestMethod]
    public void WarrantyCoverageDistinguishesUnknownExpiredAndCovered()
    {
        var warranty = new Warranty(
            FactoryValidUntil: Now.AddDays(10),
            CorrosionValidUntil: Now.AddDays(-1),
            RoadsideValidUntil: Now,
            DigitalServicesValidUntil: null);

        Assert.AreEqual(WarrantyCoverage.Covered, warranty.FactoryCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Expired, warranty.CorrosionCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Covered, warranty.RoadsideCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Unknown, warranty.DigitalServicesCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Unknown, new Warranty().FactoryCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Expired, warranty.FactoryCoverage(Now.AddDays(11)));
    }

    [TestMethod]
    public void BatteryWarrantyCombinesDateAndDistanceLimits()
    {
        var warranty = new Warranty(
            BatteryValidUntil: Now.AddDays(30), BatteryLimitKm: 160_000, OdometerKm: 100_000);

        Assert.AreEqual(WarrantyCoverage.Covered, warranty.BatteryDateCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Covered, warranty.BatteryDistanceCoverage);
        Assert.AreEqual(WarrantyCoverage.Covered, warranty.BatteryCoverage(Now));
        Assert.AreEqual(60_000d, warranty.BatteryKilometresRemaining);

        Assert.AreEqual(WarrantyCoverage.Expired,
            (warranty with { OdometerKm = 160_000 }).BatteryDistanceCoverage);
        Assert.AreEqual(WarrantyCoverage.Expired,
            (warranty with { OdometerKm = 200_000 }).BatteryCoverage(Now));
        Assert.AreEqual(0d, (warranty with { OdometerKm = 200_000 }).BatteryKilometresRemaining);
        Assert.AreEqual(WarrantyCoverage.Unknown,
            (warranty with { BatteryLimitKm = null }).BatteryCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Unknown,
            (warranty with { OdometerKm = null }).BatteryCoverage(Now));
        Assert.AreEqual(WarrantyCoverage.Expired,
            (warranty with { BatteryValidUntil = Now.AddDays(-1) }).BatteryCoverage(Now));
    }

    [TestMethod]
    public void BatteryDistanceLimitUsesTheObservedPace()
    {
        var warranty = new Warranty(
            BatteryValidUntil: Now.AddDays(365), BatteryLimitKm: 100_000, OdometerKm: 90_000);

        Assert.AreEqual(Now.AddDays(100), warranty.BatteryDistanceLimitDate(Now, 100));
        Assert.IsTrue(warranty.BatteryDistanceRunsOutFirst(Now, 100));
        Assert.IsNull(warranty.BatteryDistanceRunsOutFirst(Now, 0));
        Assert.IsNull(warranty.BatteryDistanceRunsOutFirst(Now, null));
        Assert.IsNull((warranty with { OdometerKm = null }).BatteryDistanceLimitDate(Now, 100));

        var slowerDate = new Warranty(
            BatteryValidUntil: Now.AddDays(10), BatteryLimitKm: 100_000, OdometerKm: 90_000);
        Assert.IsFalse(slowerDate.BatteryDistanceRunsOutFirst(Now, 100));
    }

    [TestMethod]
    public void ServiceDueSoonRequiresAPositiveCountdownBelowTheThreshold()
    {
        Assert.IsFalse(new Service().IsDueSoon());
        Assert.IsFalse(new Service(DaysToService: 30).IsDueSoon());
        Assert.IsTrue(new Service(DaysToService: 29).IsDueSoon());
        Assert.IsTrue(new Service(DaysToService: 0).IsDueSoon());
        Assert.IsFalse(new Service(DaysToService: 29).IsDueSoon(20));

        Assert.AreEqual(Now.AddDays(7), new Service(DaysToService: 7).DueDateFromDays(Now));
        Assert.IsNull(new Service().DueDateFromDays(Now));
        Assert.IsNull(new Service(DaysToService: 0).DueDateFromDays(Now));
    }

    [TestMethod]
    public void ServiceForecastRequiresDistanceAndAWeekOfDriving()
    {
        var samples = new[]
        {
            new ServiceOdometerSample(Now.AddDays(-20), 10_000),
            new ServiceOdometerSample(Now.AddDays(-5), 10_300)
        };

        Assert.IsNull(Service.EstimateForecast(null, null, samples, Now));
        Assert.IsNull(Service.EstimateForecast(0, null, samples, Now));
        Assert.IsNull(Service.EstimateForecast(-5, null, samples, Now));
        Assert.IsNull(Service.EstimateForecast(300, null, [], Now));
        Assert.IsNull(Service.EstimateForecast(300, null, [samples[0]], Now));

        var flat = new[]
        {
            new ServiceOdometerSample(Now.AddDays(-20), 10_000),
            new ServiceOdometerSample(Now.AddDays(-5), 10_000)
        };
        Assert.IsNull(Service.EstimateForecast(300, null, flat, Now));

        var shortSpan = new[]
        {
            new ServiceOdometerSample(Now.AddDays(-2), 10_000),
            new ServiceOdometerSample(Now.AddDays(-1), 10_300)
        };
        Assert.IsNull(Service.EstimateForecast(300, null, shortSpan, Now));

        var outsideWindow = new[]
        {
            new ServiceOdometerSample(Now.AddDays(-40), 10_000),
            new ServiceOdometerSample(Now.AddDays(-35), 10_300)
        };
        Assert.IsNull(Service.EstimateForecast(300, null, outsideWindow, Now));

        var future = new[]
        {
            new ServiceOdometerSample(Now.AddDays(1), 10_000),
            new ServiceOdometerSample(Now.AddDays(5), 10_300)
        };
        Assert.IsNull(Service.EstimateForecast(300, null, future, Now));
    }

    [TestMethod]
    public void ServiceForecastUsesObservedRateAndCapsAtTheVehicleCountdown()
    {
        var samples = new[]
        {
            new ServiceOdometerSample(Now.AddDays(-20), 10_000),
            new ServiceOdometerSample(Now.AddDays(-5), 10_300)
        };

        var forecast = Service.EstimateForecast(600, null, samples, Now);
        Assert.IsNotNull(forecast);
        Assert.AreEqual(20.0, forecast!.Value.KilometresPerDay, 0.0001);
        Assert.AreEqual(Now.AddDays(30), forecast.Value.DueDate);

        var capped = Service.EstimateForecast(600, 10, samples, Now);
        Assert.IsNotNull(capped);
        Assert.AreEqual(Now.AddDays(10), capped!.Value.DueDate);

        var later = Service.EstimateForecast(600, 90, samples, Now);
        Assert.IsNotNull(later);
        Assert.AreEqual(Now.AddDays(30), later!.Value.DueDate);

        var service = new Service(DaysToService: 10, DistanceToServiceKm: 600);
        Assert.AreEqual(capped, service.Forecast(samples, Now));
    }
}
