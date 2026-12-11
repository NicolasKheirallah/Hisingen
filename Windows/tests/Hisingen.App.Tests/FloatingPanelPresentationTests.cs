using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Pins the floating charging panel's truthfulness gates: a stale, cached or offline
/// reading is last known and never live, live requires a power figure above zero, and
/// every metric in the detail line carries its stat label.
/// </summary>
[TestClass]
public sealed class FloatingPanelPresentationTests
{
    [TestMethod]
    public void FreshChargingWithPowerIsLive()
    {
        Assert.IsTrue(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Charging, hasPositivePower: true));
        Assert.IsTrue(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.SmartCharging, hasPositivePower: true));
    }

    [TestMethod]
    public void StaleCachedOrOfflineChargingIsNeverLive()
    {
        // Power is proved in every case: the last-known flags alone must close the gate.
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: true,
            DomainChargingState.Charging, hasPositivePower: true));
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: true, isOffline: false, isStale: false,
            DomainChargingState.Charging, hasPositivePower: true));
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: true, isStale: false,
            DomainChargingState.Charging, hasPositivePower: true));
    }

    [TestMethod]
    public void LiveRequiresAnActivelyChargingStateAndPositivePower()
    {
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Charging, hasPositivePower: false));
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Paused, hasPositivePower: true));
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Scheduled, hasPositivePower: true));
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Idle, hasPositivePower: true));
    }

    [TestMethod]
    public void CompactPowerVerdictClosesTheGateAtZeroWatts()
    {
        // The caller passes CompactReadouts.IsLiveCharging, whose power>0 rule comes from
        // CompactReadoutProjection; a zero-watt or stale reading must stay closed here too.
        var zeroPower = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 0d));
        var livePower = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d));
        var stalePower = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d, IsStale: true));

        Assert.IsFalse(zeroPower.IsLiveCharging);
        Assert.IsTrue(livePower.IsLiveCharging);
        Assert.IsFalse(stalePower.IsLiveCharging);

        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Charging, zeroPower.IsLiveCharging));
        Assert.IsTrue(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: false,
            DomainChargingState.Charging, livePower.IsLiveCharging));
        Assert.IsFalse(App.FloatingIsLiveCharging(
            isCached: false, isOffline: false, isStale: stalePower.IsStale,
            DomainChargingState.Charging, stalePower.IsLiveCharging));
    }

    [TestMethod]
    public void LastKnownCoversCachedOfflineAndStaleOnly()
    {
        Assert.IsTrue(App.FloatingIsLastKnown(isCached: true, isOffline: false, isStale: false));
        Assert.IsTrue(App.FloatingIsLastKnown(isCached: false, isOffline: true, isStale: false));
        Assert.IsTrue(App.FloatingIsLastKnown(isCached: false, isOffline: false, isStale: true));
        Assert.IsFalse(App.FloatingIsLastKnown(isCached: false, isOffline: false, isStale: false));
    }

    [TestMethod]
    public void DetailLineLabelsEverySegmentInCanonicalOrder()
    {
        // Input order must not leak into the panel: target, power, time, limit.
        var metrics = new[]
        {
            new NowChargingMetric(ChargingStat.Limit, "Current limit", "16 A"),
            new NowChargingMetric(ChargingStat.TimeToTarget, "Time to target", "42 min"),
            new NowChargingMetric(ChargingStat.Power, "Charging power", "11 kW"),
            new NowChargingMetric(ChargingStat.Target, "Target limit", "80 %")
        };

        Assert.AreEqual(
            "Target limit 80 % \u00B7 Charging power 11 kW \u00B7 Time to target 42 min \u00B7 Current limit 16 A",
            App.FloatingDetailText(metrics, fallback: "80 %"));
    }

    [TestMethod]
    public void DetailLineKeepsAnUnlabelledValueBareAndSkipsEmptyValues()
    {
        var metrics = new[]
        {
            new NowChargingMetric(ChargingStat.Power, " ", "11 kW"),
            new NowChargingMetric(ChargingStat.Target, "Target limit", " ")
        };

        Assert.AreEqual("11 kW", App.FloatingDetailText(metrics, fallback: "80 %"));
    }

    [TestMethod]
    public void DetailLineFallsBackVerbatimWhenNoPanelMetricIsReported()
    {
        var unrelated = new[]
        {
            new NowChargingMetric(ChargingStat.Connection, "Charger connection", "Connected")
        };

        Assert.AreEqual("80 %", App.FloatingDetailText(unrelated, fallback: "80 %"));
        Assert.AreEqual("80 %", App.FloatingDetailText(metrics: null, fallback: "80 %"));
        Assert.AreEqual("Charging", App.FloatingDetailText([], fallback: "Charging"));
        Assert.IsNull(App.FloatingDetailText(metrics: null, fallback: null));
    }
}
