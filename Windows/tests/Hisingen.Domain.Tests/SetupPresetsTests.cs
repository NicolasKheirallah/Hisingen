using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class SetupPresetsTests
{
    [TestMethod]
    public void RecommendedMatchesTheShippedDefaultSet()
    {
        var ids = SetupPresets.FeatureIds(SetupPresets.Recommended, [], remoteConsent: false);

        CollectionAssert.AreEquivalent(
            AppFeatures.DefaultEnabled.Select(AppFeatures.Id).ToArray(), ids);
    }

    [TestMethod]
    public void SafeEnablesEveryNonRemoteFeatureAndNoRemoteFeature()
    {
        var ids = SetupPresets.FeatureIds(SetupPresets.Safe, [], remoteConsent: false)
            .Select(AppFeatures.Resolve)
            .OfType<AppFeature>()
            .ToArray();

        var expected = AppFeatures.All
            .Where(feature => !AppFeatures.IsRemoteControl(feature))
            .ToArray();
        CollectionAssert.AreEquivalent(expected, ids);
        Assert.IsFalse(ids.Any(AppFeatures.IsRemoteControl));
    }

    [TestMethod]
    public void RemoteIsAdditiveAndOnlyAddsWithExplicitConsent()
    {
        var starting = AppFeatures.DefaultEnabled.Select(AppFeatures.Id).ToArray();

        var withoutConsent = SetupPresets.FeatureIds(SetupPresets.Remote, starting, remoteConsent: false)
            .Select(AppFeatures.Resolve)
            .OfType<AppFeature>()
            .ToHashSet();
        CollectionAssert.AreEquivalent(AppFeatures.DefaultEnabled.ToArray(), withoutConsent.ToArray());

        var withConsent = SetupPresets.FeatureIds(SetupPresets.Remote, starting, remoteConsent: true)
            .Select(AppFeatures.Resolve)
            .OfType<AppFeature>()
            .ToHashSet();
        Assert.IsTrue(withConsent.IsSupersetOf(AppFeatures.DefaultEnabled));
        Assert.IsTrue(withConsent.IsSupersetOf(AppFeatures.Remote));
        Assert.IsFalse(withConsent.Contains(AppFeature.SmartChargingPlanner));
    }

    [TestMethod]
    public void AnUnknownOrMissingPresetLeavesTheCurrentSetAlone()
    {
        var starting = new[] { AppFeature.VehicleIdentity, AppFeature.RemoteLocks };
        var ids = SetupPresets.FeatureIds(SetupPresets.None,
            starting.Select(feature => AppFeatures.Id(feature)), false);

        CollectionAssert.AreEquivalent(
            starting.Select(feature => AppFeatures.Id(feature)).ToArray(), ids);
    }
}
