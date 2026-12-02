using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class FunctionalUxPresentationTests
{
    private sealed record FactoryIdentityRow(string Value, bool IsPrivate);

    [TestMethod]
    public void BlockedCarIdentityProjectionClearsAllArtworkAndIdentityInputs()
    {
        var build = new FactoryBuild(
            "YV1FAKE0000000001",
            ModelName: "Polestar 2",
            ModelYear: "2026",
            RegistrationNumber: "ABC 123");

        var hidden = FunctionalUxPresentation.ProjectCarIdentity(
            canExposeIdentity: false,
            redact: false,
            build.ModelName,
            build.ModelYear,
            build.RegistrationNumber,
            build.Vin);

        Assert.AreEqual(string.Empty, hidden.ModelName);
        Assert.AreEqual(string.Empty, hidden.ModelYear);
        Assert.AreEqual(string.Empty, hidden.Registration);
        Assert.AreEqual(string.Empty, hidden.Vin);
        Assert.AreEqual(string.Empty, hidden.DisplayVin);
    }

    [TestMethod]
    public void BlockedFactoryIdentityAdmitsZeroRows()
    {
        var build = new FactoryBuild(
            "YV1FAKE0000000001",
            ModelName: "Polestar 2",
            ModelYear: "2026",
            RegistrationNumber: "ABC 123");
        var rows = new[]
        {
            new FactoryIdentityRow(build.ModelName!, false),
            new FactoryIdentityRow(build.RegistrationNumber!, true)
        };
        var fullyBlocked = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Identity,
            featureEnabled: false,
            providerReported: true,
            cached: false,
            signedIn: false);
        var switchedOff = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Identity,
            featureEnabled: false,
            providerReported: true,
            cached: false,
            signedIn: true);

        Assert.AreEqual(0, FunctionalUxPresentation.AdmitCarIdentityRows(
            fullyBlocked, rows, row => row.IsPrivate, redact: false).Count);
        Assert.AreEqual(0, FunctionalUxPresentation.AdmitCarIdentityRows(
            switchedOff, rows, row => row.IsPrivate, redact: false).Count);
    }

    [TestMethod]
    public void PrivateIdentityRedactionRemovesOnlyPrivateFactoryRows()
    {
        var build = new FactoryBuild(
            "YV1FAKE0000000001",
            ModelName: "Polestar 2",
            RegistrationNumber: "ABC 123");
        var rows = new[]
        {
            new FactoryIdentityRow(build.ModelName!, false),
            new FactoryIdentityRow(build.RegistrationNumber!, true)
        };
        var available = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Identity,
            featureEnabled: true,
            providerReported: true,
            cached: false,
            signedIn: true);

        var visible = FunctionalUxPresentation.AdmitCarIdentityRows(
            available, rows, row => row.IsPrivate, redact: true);

        CollectionAssert.AreEqual(
            new[] { "Polestar 2" },
            visible.Select(row => row.Value).ToArray());
    }

    [TestMethod]
    public void CarIdentityGateRequiresRenderableDomainVerdict()
    {
        var now = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var reported = new VehicleSpecifications(
            "YV1FAKE0000000001",
            now,
            new Dictionary<SpecificationCategory, SpecificationObservation>
            {
                [SpecificationCategory.Identity] =
                    new(now, Source: SpecificationSource.PolestarGraphQL)
            });

        var available = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Identity, true, true, false, true);
        Assert.IsTrue(FunctionalUxPresentation.CanExposeCarIdentity(
            hasContent: true, available));
        Assert.IsFalse(FunctionalUxPresentation.CanExposeCarIdentity(
            hasContent: false, available));
        Assert.IsFalse(FunctionalUxPresentation.CanExposeCarIdentity(
            true,
            SpecificationAvailability.EvaluateVerdict(
                SpecificationCategory.Identity, true, true, false, false)));
        Assert.IsFalse(FunctionalUxPresentation.CanExposeCarIdentity(
            true,
            SpecificationAvailability.EvaluateVerdict(
                SpecificationCategory.Identity, false, true, false, true)));
        Assert.IsNotNull(reported.Observation(SpecificationCategory.Identity));
    }

    [TestMethod]
    public void ExplicitCarIdentityCapabilityRefusalOutranksSuppliedEvidence()
    {
        var fallbackRefusal = FunctionalUxPresentation.EvaluateCarSpecification(
            SpecificationCategory.Identity,
            featureEnabled: true,
            providerReported: true,
            cached: false,
            signedIn: true,
            fallbackSupported: false,
            supportedCategories: null);
        var categoryRefusal = FunctionalUxPresentation.EvaluateCarSpecification(
            SpecificationCategory.Identity,
            featureEnabled: true,
            providerReported: true,
            cached: false,
            signedIn: true,
            fallbackSupported: true,
            supportedCategories: new HashSet<SpecificationCategory>
            {
                SpecificationCategory.Powertrain
            });

        Assert.AreEqual(SpecificationAvailabilityCode.NotSupported, fallbackRefusal.Code);
        Assert.AreEqual(SpecificationAvailabilityCode.NotSupported, categoryRefusal.Code);
        Assert.IsFalse(FunctionalUxPresentation.CanExposeCarIdentity(true, fallbackRefusal));
        Assert.IsFalse(FunctionalUxPresentation.CanExposeCarIdentity(true, categoryRefusal));
    }

    [TestMethod]
    public void HistoryChartsUseStableGroupAndSelectedRange()
    {
        var range = new HistoryRange(
            new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 11, 0, 0, 0, TimeSpan.Zero));
        var values = new[]
        {
            new TelemetrySample(1, range.Start.AddHours(-1)),
            new TelemetrySample(2, range.Start),
            new TelemetrySample(3, range.End.AddTicks(-1)),
            new TelemetrySample(4, range.End)
        };

        CollectionAssert.AreEqual(
            new long[] { 2, 3 },
            FunctionalUxPresentation.FilterHistoryRange(
                    values, range, sample => sample.Timestamp)
                .Select(sample => sample.Id)
                .ToArray());
        Assert.IsTrue(FunctionalUxPresentation.IsHistoryChartVisible(
            HistoryGroup.Driving, "distance", true));
        Assert.IsFalse(FunctionalUxPresentation.IsHistoryChartVisible(
            HistoryGroup.Charging, "distance", true));
        Assert.IsFalse(FunctionalUxPresentation.IsHistoryChartVisible(
            HistoryGroup.Driving, "distance", false));
    }

    [TestMethod]
    public async Task SettingsStatusTimeoutHoldsOperationLockUntilCompletion()
    {
        var completion = new TaskCompletionSource<int>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = false;
        var waiting = FunctionalUxPresentation.AwaitSettingsOperation(
            completion.Task,
            TimeSpan.FromSeconds(10),
            () => pending = true,
            _ => Task.CompletedTask);

        await Task.Yield();
        Assert.IsTrue(pending);
        Assert.IsFalse(waiting.IsCompleted);

        completion.SetResult(42);
        Assert.AreEqual(42, await waiting);
    }

    [TestMethod]
    public void HomeChargerPairingRequiresUsableCurrentMapping()
    {
        Assert.IsTrue(FunctionalUxPresentation.CanPairHomeCharger(
            handlerAvailable: true,
            hasCharger: true,
            mappingUsable: true,
            pending: false));
        Assert.IsFalse(FunctionalUxPresentation.CanPairHomeCharger(
            true, true, false, false));
        Assert.IsFalse(FunctionalUxPresentation.CanPairHomeCharger(
            true, true, true, true));
    }

    [TestMethod]
    public void RedactedAccountDiscriminatorIsStableAndDoesNotEchoIdentity()
    {
        var first = FunctionalUxPresentation.RedactedAccountDiscriminator(
            "Polestar", "owner@example.com");
        var second = FunctionalUxPresentation.RedactedAccountDiscriminator(
            "Polestar", "owner@example.com");
        var other = FunctionalUxPresentation.RedactedAccountDiscriminator(
            "Polestar", "other@example.com");

        Assert.AreEqual(first, second);
        Assert.AreNotEqual(first, other);
        Assert.AreEqual(8, first.Length);
        Assert.IsFalse(first.Contains("owner", StringComparison.Ordinal));
        Assert.IsTrue(first.All(character => "0123456789ABCDEF".Contains(character)));
    }

    [TestMethod]
    public void NowHidesUnsupportedCommandsButKeepsReportedStateCards()
    {
        var visible = FunctionalUxPresentation.VisibleNowControls(
            NowQuickControls.All,
            new HashSet<NowFeatureFlag>(),
            hasElectricRange: true,
            new HashSet<NowCapability>(),
            supportsTrunkControl: false);

        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Locks,
                NowQuickControl.Climate,
                NowQuickControl.Charging
            },
            visible.ToArray());
    }

    [TestMethod]
    public void NowEnergyHeroRequiresElectricEvidenceOrAnElectricPowertrain()
    {
        var electric = new NowVehicleContext(true, VehiclePowertrain.BatteryElectric);
        var combustion = new NowVehicleContext(true, VehiclePowertrain.Combustion);

        Assert.IsTrue(FunctionalUxPresentation.ShowsEnergyHero(
            electric, hasBatteryReading: false, hasRangeReading: false));
        Assert.IsTrue(FunctionalUxPresentation.ShowsEnergyHero(
            combustion, hasBatteryReading: true, hasRangeReading: false));
        Assert.IsFalse(FunctionalUxPresentation.ShowsEnergyHero(
            combustion, hasBatteryReading: false, hasRangeReading: false));
        Assert.IsFalse(FunctionalUxPresentation.ShowsEnergyHero(
            vehicle: null, hasBatteryReading: false, hasRangeReading: false));
    }

    [TestMethod]
    public void ReadoutCompletenessKeepsPartialResponsesDistinct()
    {
        Assert.AreEqual(
            FunctionalUxReadoutCompleteness.None,
            FunctionalUxPresentation.ClassifyReadouts([false, false]));
        Assert.AreEqual(
            FunctionalUxReadoutCompleteness.Partial,
            FunctionalUxPresentation.ClassifyReadouts([true, false]));
        Assert.AreEqual(
            FunctionalUxReadoutCompleteness.Complete,
            FunctionalUxPresentation.ClassifyReadouts([true, true]));
    }
}
