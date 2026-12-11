using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleChargeBoundsTests
{
    [TestMethod]
    public void WithoutAdvertisedLimitsTheSourceFallbackApplies()
    {
        var bounds = VehicleChargeBounds.From(null, null, null);

        Assert.AreEqual(40, bounds.TargetRange.Lower);
        Assert.AreEqual(100, bounds.TargetRange.Upper);
        Assert.AreEqual(6, bounds.AmperageRange.Lower);
        Assert.AreEqual(32, bounds.AmperageRange.Upper);
        Assert.IsNull(bounds.DailyTarget);
    }

    [TestMethod]
    [DataRow(20, 20)]
    [DataRow(40, 40)]
    [DataRow(50, 50)]
    public void AProfileTargetMinimumIsNotForcedToForty(int advertised, int expected)
    {
        var bounds = VehicleChargeBounds.From(advertised, 6, 32);

        Assert.AreEqual(expected, bounds.TargetRange.Lower);
        Assert.AreEqual(100, bounds.TargetRange.Upper);
        Assert.IsTrue(bounds.AllowsTarget(expected));
        Assert.IsTrue(bounds.AllowsTarget(100));
        Assert.IsFalse(bounds.AllowsTarget(expected - 1));
    }

    [TestMethod]
    public void CurrentRangeUsesTheAdvertisedMinimumAndSixtyFourAmpCeiling()
    {
        var standard = VehicleChargeBounds.From(40, 6, 32);
        var wide = VehicleChargeBounds.From(null, 6, 64);
        var narrow = VehicleChargeBounds.From(null, 10, 32);

        CollectionAssert.AreEqual(new[] { 6, 32 }, new[]
        {
            standard.AmperageRange.Lower, standard.AmperageRange.Upper
        });
        CollectionAssert.AreEqual(new[] { 6, 64 }, new[]
        {
            wide.AmperageRange.Lower, wide.AmperageRange.Upper
        });
        CollectionAssert.AreEqual(new[] { 10, 32 }, new[]
        {
            narrow.AmperageRange.Lower, narrow.AmperageRange.Upper
        });
        Assert.IsTrue(wide.AllowsAmperage(64));
        Assert.IsFalse(wide.AllowsAmperage(65));
        Assert.IsFalse(standard.AllowsAmperage(64));
    }

    [TestMethod]
    public void OnlyThePureFallbackCountsAsUnadvertised()
    {
        Assert.IsTrue(VehicleChargeBounds.Fallback.IsFallback);
        Assert.IsTrue(VehicleChargeBounds.From(null, null, null).IsFallback);
        // A profile that advertises exactly the fallback ranges carries no distinguishing
        // information either; anything wider or with a daily target is advertised.
        Assert.IsTrue(VehicleChargeBounds.From(40, 6, 32).IsFallback);
        Assert.IsFalse(VehicleChargeBounds.From(20, 6, 64, 60).IsFallback);
        Assert.IsFalse(VehicleChargeBounds.From(null, 6, 64).IsFallback);
        Assert.IsFalse(VehicleChargeBounds.From(40, 6, 32, 80).IsFallback);
    }

    [TestMethod]
    public void AnInvertedOrImpossibleCurrentRangeStaysUsable()
    {
        var bounds = VehicleChargeBounds.From(null, 64, 6);
        Assert.AreEqual(64, bounds.AmperageRange.Lower);
        Assert.AreEqual(64, bounds.AmperageRange.Upper);

        var capped = VehicleChargeBounds.From(null, 6, 80);
        Assert.AreEqual(64, capped.AmperageRange.Upper);
    }

    [TestMethod]
    public void DailyTargetMustBeInsideTheAdvertisedTargetRange()
    {
        Assert.AreEqual(60, VehicleChargeBounds.From(20, 6, 64, 60).DailyTarget);
        Assert.IsNull(VehicleChargeBounds.From(50, 6, 64, 40).DailyTarget);
        Assert.IsNull(VehicleChargeBounds.From(20, 6, 64, 101).DailyTarget);
    }

    [TestMethod]
    public void PresetsComeFromTheAdvertisedRangeAndIncludeTheDailyTarget()
    {
        var bounds = VehicleChargeBounds.From(20, 6, 64, 55);

        CollectionAssert.AreEqual(
            new[] { 20, 30, 40, 50, 55, 60, 70, 80, 90, 100 },
            bounds.TargetPresets().ToArray());
        CollectionAssert.AreEqual(
            new[] { 6, 8, 10, 13, 16, 20, 24, 32 },
            bounds.AmperagePresets().ToArray());

        var restricted = VehicleChargeBounds.From(40, 10, 50);
        CollectionAssert.AreEqual(new[] { 10, 13, 16, 20, 24, 32 },
            restricted.AmperagePresets().ToArray());
    }

    [TestMethod]
    public void TheProviderSinkEnvelopeAllowsSixtyFourAmpsBeforeTheVehicleBoundsApply()
    {
        var accepted = new Dictionary<string, string> { ["amps"] = "64" };
        var belowMinimum = new Dictionary<string, string> { ["amps"] = "5" };

        Assert.AreEqual(ProviderCommandRefusal.None,
            ProviderCommandPolicy.Validate(CommandCase.SetAmpLimit, accepted));
        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.SetAmpLimit, belowMinimum));
        Assert.IsTrue(CommandParameters.Validate(CommandCase.SetAmpLimit, accepted, out var reason), reason);
        // The authority still applies the selected vehicle's range, not this hard envelope.
        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.UpdateChargeLocationAmpLimit,
                new Dictionary<string, string> { ["id"] = "loc-1", ["amps"] = "65" }));
    }
}
