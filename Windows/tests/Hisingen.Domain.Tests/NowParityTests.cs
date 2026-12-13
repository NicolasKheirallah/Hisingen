using System;
using System.Collections.Generic;
using System.Linq;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Focused vectors for the Now attention, status, glyph and limit decisions.</summary>
[TestClass]
public sealed class NowParityTests
{
    [TestMethod]
    public void AttentionFindsEveryProvedFactInReadingOrder()
    {
        var findings = NowAttentionDecision.Findings(
            alarmTriggered: true,
            lowBattery: true,
            tyresNeedAttention: true,
            softwareNeedsAttention: true,
            readingIsStale: true);

        CollectionAssert.AreEqual(
            new[]
            {
                NowAttentionKind.Alarm,
                NowAttentionKind.LowBattery,
                NowAttentionKind.Tyres,
                NowAttentionKind.Software,
                NowAttentionKind.Freshness
            },
            findings.Select(finding => finding.Kind).ToArray());
    }

    [TestMethod]
    public void AttentionRowsOpenTheCarSectionThatExplainsThem()
    {
        Assert.AreEqual("openings", new NowAttentionFinding(NowAttentionKind.Alarm).CarAnchorId);
        Assert.AreEqual("battery-health", new NowAttentionFinding(NowAttentionKind.LowBattery).CarAnchorId);
        Assert.AreEqual("tyres", new NowAttentionFinding(NowAttentionKind.Tyres).CarAnchorId);
        Assert.AreEqual("ota", new NowAttentionFinding(NowAttentionKind.Software).CarAnchorId);
        Assert.AreEqual("timestamp-details", new NowAttentionFinding(NowAttentionKind.Freshness).CarAnchorId);
    }

    [TestMethod]
    public void AttentionStaysQuietWhenNothingNeedsTheReader()
    {
        var findings = NowAttentionDecision.Findings(
            alarmTriggered: false,
            lowBattery: false,
            tyresNeedAttention: false,
            softwareNeedsAttention: false,
            readingIsStale: false);

        Assert.AreEqual(0, findings.Count);
    }

    [TestMethod]
    public void OfflineOutranksCachedStaleAndSignInInThatOrder()
    {
        var empty = Array.Empty<NowStatusReadout>();
        Assert.AreEqual(NowStatusReason.Loading,
            Reason(isLoading: true, isOffline: true, isCached: true, isStale: true, isSignedIn: false, empty));
        Assert.AreEqual(NowStatusReason.Offline,
            Reason(isLoading: false, isOffline: true, isCached: true, isStale: true, isSignedIn: false, empty));
        Assert.AreEqual(NowStatusReason.Cached,
            Reason(isLoading: false, isOffline: false, isCached: true, isStale: true, isSignedIn: false, empty));
        Assert.AreEqual(NowStatusReason.Stale,
            Reason(isLoading: false, isOffline: false, isCached: false, isStale: true, isSignedIn: false, empty));
        Assert.AreEqual(NowStatusReason.NotSignedIn,
            Reason(isLoading: false, isOffline: false, isCached: false, isStale: false, isSignedIn: false, empty));
    }

    [TestMethod]
    public void AHiddenCardCannotMakeTheRemainingReadingsPartial()
    {
        var readouts = new[]
        {
            new NowStatusReadout(NowCardKind.Charging, true),
            new NowStatusReadout(NowCardKind.FuelEngine, false),
            new NowStatusReadout(NowCardKind.Tyres, true)
        };
        var withoutFuel = new[] { TabItemId.VehicleHero, TabItemId.VehicleCharging, TabItemId.VehicleTyres };
        var withFuel = withoutFuel.Concat([TabItemId.VehicleFuelEngine]).ToArray();

        Assert.AreEqual(NowStatusReason.Reported,
            Reason(isLoading: false, isOffline: false, isCached: false, isStale: false, isSignedIn: true,
                readouts, withoutFuel));
        Assert.AreEqual(NowStatusReason.Partial,
            Reason(isLoading: false, isOffline: false, isCached: false, isStale: false, isSignedIn: true,
                readouts, withFuel));
    }

    [TestMethod]
    public void EveryNowCardHasItsOwnCompositionSlot()
    {
        var slots = Enum.GetValues<NowCardKind>().Select(kind => kind.VehicleItem()).ToArray();
        Assert.AreEqual(slots.Length, slots.Distinct().Count());
        Assert.AreEqual(TabItemId.VehicleWeather, NowCardKind.Weather.VehicleItem());
        Assert.AreEqual(TabItemId.VehicleReadiness, NowCardKind.Readiness.VehicleItem());
        CollectionAssert.Contains(TabCatalog.DefaultItems(BuiltInTab.Vehicle).ToArray(), TabItemId.VehicleWeather);
        CollectionAssert.Contains(TabCatalog.DefaultItems(BuiltInTab.Vehicle).ToArray(), TabItemId.VehicleReadiness);
    }

    [TestMethod]
    public void UnknownLockStateHasItsOwnGlyph()
    {
        Assert.AreEqual("NowIconLocks", NowLockGlyph.For(true));
        Assert.AreEqual("NowIconLocksOpen", NowLockGlyph.For(false));
        Assert.AreEqual("NowIconLocksUnknown", NowLockGlyph.For(null));
    }

    [TestMethod]
    public void LimitAutomationAcceptsOnlyAdmittedWholeValues()
    {
        var range = new IntegerRange(40, 100);
        Assert.AreEqual(80, NowLimitAutomation.Requested(80.4, range));
        Assert.AreEqual(40, NowLimitAutomation.Requested(39.6, range));
        Assert.IsNull(NowLimitAutomation.Requested(39, range));
        Assert.IsNull(NowLimitAutomation.Requested(101, range));
        Assert.IsNull(NowLimitAutomation.Requested(double.NaN, range));

        // The advertised range may start below 40 and reach 64 A; the adjustment helper must not
        // impose the old fixed bounds on the card.
        var target = new IntegerRange(20, 100);
        var current = new IntegerRange(6, 64);
        Assert.AreEqual(20, NowLimitAutomation.Requested(20, target));
        Assert.AreEqual(50, NowLimitAutomation.Requested(50, target));
        Assert.AreEqual(6, NowLimitAutomation.Requested(6, current));
        Assert.AreEqual(32, NowLimitAutomation.Requested(32, current));
        Assert.AreEqual(64, NowLimitAutomation.Requested(64, current));
        Assert.IsNull(NowLimitAutomation.Requested(65, current));
    }

    private static NowStatusReason Reason(
        bool isLoading,
        bool isOffline,
        bool isCached,
        bool isStale,
        bool isSignedIn,
        IReadOnlyList<NowStatusReadout> readouts,
        IReadOnlyList<TabItemId>? composition = null,
        int featureCount = 1) =>
        NowStatusDecision.Reason(
            isLoading, isOffline, isCached, isStale, isSignedIn, featureCount, composition, readouts);
}
