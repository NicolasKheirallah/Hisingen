using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleNotificationRulesTests
{
    private const string Vin = "YV1TESTVIN0001234";
    private static readonly DateTimeOffset At = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void FirstReadingNeverTriggers()
    {
        var drafts = Evaluate(null, Snapshot(battery: 10, power: 0), threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void UnchangedStateProducesNothing()
    {
        var drafts = Evaluate(Snapshot(battery: 50, power: 0), Snapshot(battery: 50, power: 0), threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void ChargingStartIsEdgeTriggered()
    {
        var drafts = Evaluate(Snapshot(battery: 40, power: 0), Snapshot(battery: 41, power: 7_000), threshold: 20);

        Assert.AreEqual(1, drafts.Count);
        Assert.AreEqual(NotificationKind.ChargingStarted, drafts[0].Kind);
        Assert.AreEqual("Charging started", drafts[0].Title);
        Assert.AreEqual("Started charging at 41%.", drafts[0].Body);
        Assert.IsFalse(drafts[0].IsUrgent);
    }

    [TestMethod]
    public void ContinuedChargingDoesNotRepeatStart()
    {
        var drafts = Evaluate(Snapshot(battery: 41, power: 7_000), Snapshot(battery: 42, power: 7_000), threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void MissingChargingPowerIsUnknownAndNeverStarts()
    {
        var drafts = Evaluate(Snapshot(battery: 40, power: null), Snapshot(battery: 41, power: 7_000), threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void ChargingCompleteUsesReportedTarget()
    {
        var drafts = Evaluate(
            Snapshot(battery: 79, power: 7_000, target: 80),
            Snapshot(battery: 80, power: 0, target: 80),
            threshold: 20);

        Assert.AreEqual(1, drafts.Count);
        Assert.AreEqual(NotificationKind.ChargingComplete, drafts[0].Kind);
        Assert.AreEqual("Charging complete", drafts[0].Title);
        Assert.AreEqual("Finished charging at 80%.", drafts[0].Body);
    }

    [TestMethod]
    public void ChargingBelowReportedTargetIsNotComplete()
    {
        var drafts = Evaluate(
            Snapshot(battery: 78, power: 7_000, target: 80),
            Snapshot(battery: 79, power: 0, target: 80),
            threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void ChargingCompleteFallsBackToNearlyFullWithoutTarget()
    {
        var full = Evaluate(Snapshot(battery: 98, power: 7_000), Snapshot(battery: 99.5, power: 0), threshold: 20);
        var notFull = Evaluate(Snapshot(battery: 98, power: 7_000), Snapshot(battery: 99, power: 0), threshold: 20);

        Assert.AreEqual(1, full.Count);
        Assert.AreEqual(NotificationKind.ChargingComplete, full[0].Kind);
        Assert.AreEqual(0, notFull.Count);
    }

    [TestMethod]
    public void LowBatteryFiresOnCrossingWhileNotCharging()
    {
        var drafts = Evaluate(Snapshot(battery: 21, power: 0), Snapshot(battery: 19, power: 0), threshold: 20);

        Assert.AreEqual(1, drafts.Count);
        Assert.AreEqual(NotificationKind.LowBattery, drafts[0].Kind);
        Assert.AreEqual("Low battery", drafts[0].Title);
        Assert.AreEqual("Battery is low at 19%.", drafts[0].Body);
    }

    [TestMethod]
    public void LowBatteryDoesNotRepeatWhileAlreadyLow()
    {
        var drafts = Evaluate(Snapshot(battery: 19, power: 0), Snapshot(battery: 18, power: 0), threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void LowBatteryDoesNotFireWhileCharging()
    {
        var drafts = Evaluate(Snapshot(battery: 21, power: 7_000), Snapshot(battery: 19, power: 7_000), threshold: 20);

        Assert.AreEqual(0, drafts.Count);
    }

    [TestMethod]
    public void LowBatteryNeedsKnownPreviousAndChargingState()
    {
        var missingPrevious = Evaluate(Snapshot(battery: null, power: 0), Snapshot(battery: 19, power: 0), threshold: 20);
        var unknownPower = Evaluate(Snapshot(battery: 21, power: 0), Snapshot(battery: 19, power: null), threshold: 20);

        Assert.AreEqual(0, missingPrevious.Count);
        Assert.AreEqual(0, unknownPower.Count);
    }

    [TestMethod]
    public void ThresholdIsClampedToSwiftRange()
    {
        var drafts = Evaluate(Snapshot(battery: 55, power: 0), Snapshot(battery: 50, power: 0), threshold: 80);

        Assert.AreEqual(1, drafts.Count);
        Assert.AreEqual("Low battery", drafts[0].Title);
        StringAssert.Contains(drafts[0].Body, "50%");
    }

    [TestMethod]
    public void PrivateDetailsOmitPercentages()
    {
        var started = Evaluate(Snapshot(battery: 40, power: 0), Snapshot(battery: 41, power: 7_000), threshold: 20, privateDetails: true);
        var low = Evaluate(Snapshot(battery: 21, power: 0), Snapshot(battery: 19, power: 0), threshold: 20, privateDetails: true);

        Assert.AreEqual("Started charging.", started[0].Body);
        Assert.AreEqual("Battery is low.", low[0].Body);
    }

    [TestMethod]
    public void TextNeverContainsVehicleIdentifier()
    {
        var drafts = Evaluate(Snapshot(battery: 40, power: 0), Snapshot(battery: 41, power: 7_000), threshold: 20);

        Assert.AreEqual(Vin, drafts[0].VehicleId);
        Assert.IsFalse(drafts[0].Title.Contains(Vin, StringComparison.Ordinal));
        Assert.IsFalse(drafts[0].Body.Contains(Vin, StringComparison.Ordinal));
    }

    [TestMethod]
    public void AChargingFaultIsEdgeTriggered()
    {
        var drafts = Evaluate(
            Snapshot(battery: 40, power: 7_000, state: DomainChargingState.Charging),
            Snapshot(battery: 40, power: 0, state: DomainChargingState.Fault),
            threshold: 20);

        Assert.AreEqual(1, drafts.Count);
        Assert.AreEqual(NotificationKind.ChargingProblem, drafts[0].Kind);
        Assert.AreEqual("Charging problem", drafts[0].Title);
        // A charging fault is an attention alert, not a security alert: it respects quiet hours.
        Assert.IsFalse(drafts[0].IsUrgent);
    }

    private static IReadOnlyList<NotificationDraft> Evaluate(
        ReadingSnapshot? previous,
        ReadingSnapshot current,
        int threshold,
        bool privateDetails = false) =>
        VehicleNotificationRules.Evaluate(previous, current, Vin, threshold, privateDetails);

    private static ReadingSnapshot Snapshot(
        double? battery, double? power, double? target = null,
        DomainChargingState? state = null)
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        var missing = new List<string>();
        Add(values, missing, VehicleNotificationRules.BatteryKey, battery);
        Add(values, missing, VehicleNotificationRules.ChargingPowerKey, power);
        Add(values, missing, VehicleNotificationRules.TargetSocKey, target);
        Add(values, missing, VehicleReadouts.ChargingStateKey, state is { } value ? (int)value : null);
        return new ReadingSnapshot(At, values, missing);
    }

    private static void Add(Dictionary<string, double?> values, List<string> missing, string key, double? value)
    {
        values[key] = value;
        if (value is null)
        {
            missing.Add(key);
        }
    }
}
