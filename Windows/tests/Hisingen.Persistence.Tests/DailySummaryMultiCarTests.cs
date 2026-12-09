using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// SHELL-01/SHELL-10: the daily summary covers every unmuted car, names charged energy, warnings,
/// service, alarm and failed commands, and renders through resource keys rather than fixed copy.
/// </summary>
[TestClass]
public sealed class DailySummaryMultiCarTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static DailySummaryVehicle Volvo() => new(
        "YV1TESTVIN0001234",
        "Volvo EX30",
        BatteryPercentage: 62,
        RangeText: "310 km",
        ChargedEnergyKwh: 5.2,
        WarningCount: 2,
        ServiceDueSoon: true,
        AlarmTriggered: true,
        FailedCommands: 1);

    private static DailySummaryVehicle Polestar() => new(
        "LPSVSTESTVIN00001",
        "Polestar 4",
        BatteryPercentage: 48,
        RangeText: "260 km",
        ChargedEnergyKwh: 8,
        ChargedEnergyIsEstimate: true,
        WarningCount: 0,
        ServiceDueSoon: false);

    [TestMethod]
    public void ListsEveryCarAndEverySummaryFact()
    {
        var draft = DailySummaryNotice.Evaluate(
            [Volvo(), Polestar()], true, true, 8, At, TimeZoneInfo.Utc, lastAttemptDay: null);

        Assert.IsNotNull(draft);
        Assert.AreEqual(NotificationKind.DailySummary, draft.Value.Kind);
        Assert.AreEqual(string.Empty, draft.Value.VehicleId);
        var body = draft.Value.Body;
        StringAssert.Contains(body, "Volvo EX30");
        StringAssert.Contains(body, "Polestar 4");
        StringAssert.Contains(body, "62% battery");
        StringAssert.Contains(body, "kWh charged");
        StringAssert.Contains(body, "About 8 kWh charged");
        StringAssert.Contains(body, "2 warnings");
        StringAssert.Contains(body, "Service due soon");
        StringAssert.Contains(body, "Alarm triggered");
        StringAssert.Contains(body, "1 failed command in 24 h");
        StringAssert.Contains(body, "No warnings");
        Assert.IsFalse(body.Contains("YV1TESTVIN0001234", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("LPSVSTESTVIN00001", StringComparison.Ordinal));
    }

    [TestMethod]
    public void OneCarKeepsTheCarScopedClaimAndMuteGate()
    {
        var draft = DailySummaryNotice.Evaluate(
            [Volvo()], true, true, 8, At, TimeZoneInfo.Utc, lastAttemptDay: null);

        Assert.IsNotNull(draft);
        Assert.AreEqual("YV1TESTVIN0001234", draft.Value.VehicleId);
        var policy = new NotificationPolicy { VehicleMuteProbe = vin => vin == "YV1TESTVIN0001234" };
        Assert.AreEqual(
            ActivationStatus.Suppressed,
            new NotificationPublishPolicy().Evaluate(
                new PublishIntent(draft.Value, string.Empty, false), policy, At).Status);
    }

    [TestMethod]
    public void NoCarsOrOffSwitchesProduceNoSummary()
    {
        Assert.IsNull(DailySummaryNotice.Evaluate(
            Array.Empty<DailySummaryVehicle>(), true, true, 8, At, TimeZoneInfo.Utc, null));
        Assert.IsNull(DailySummaryNotice.Evaluate(
            [Volvo()], masterEnabled: false, dailySummaryEnabled: true, 8, At, TimeZoneInfo.Utc, null));
        Assert.IsNull(DailySummaryNotice.Evaluate(
            [Volvo()], masterEnabled: true, dailySummaryEnabled: false, 8, At, TimeZoneInfo.Utc, null));
    }

    [TestMethod]
    public void UnknownReadingsSayNotReportedInsteadOfInventingZero()
    {
        var unknown = new DailySummaryVehicle("VIN-UNKNOWN", "Unknown car");
        var draft = DailySummaryNotice.Evaluate(
            [unknown], true, true, 8, At, TimeZoneInfo.Utc, null);

        Assert.IsNotNull(draft);
        StringAssert.Contains(draft.Value.Body, "Battery not reported");
        StringAssert.Contains(draft.Value.Body, "Range not reported");
        StringAssert.Contains(draft.Value.Body, "Warnings and service not reported");
    }

    [TestMethod]
    public void ResourceKeysSupplyTheSummaryWords()
    {
        var keys = new List<string>();
        string Localize(string key, string fallback)
        {
            keys.Add(key);
            return key;
        }

        var draft = DailySummaryNotice.Evaluate(
            [Volvo()], true, true, 8, At, TimeZoneInfo.Utc, null, Localize);

        Assert.IsNotNull(draft);
        CollectionAssert.Contains(keys, "Notification.DailySummaryBattery");
        CollectionAssert.Contains(keys, "Notification.DailySummaryCharged");
        CollectionAssert.Contains(keys, "Notification.DailySummaryWarnings");
        CollectionAssert.Contains(keys, "Notification.DailySummaryServiceDue");
        CollectionAssert.Contains(keys, "Notification.DailySummaryAlarm");
        CollectionAssert.Contains(keys, "Notification.DailySummaryOneFailedCommand");
    }
}
