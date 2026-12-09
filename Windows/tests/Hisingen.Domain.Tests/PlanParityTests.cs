using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class PlanParityTests
{
    private static readonly DateTimeOffset MondayMorning =
        new(2026, 12, 7, 6, 0, 0, TimeSpan.Zero);

    private static PlanSchedule Departure(int hour, int minute) => new(
        ScheduleKind.Departure,
        StartHour: hour,
        StartMinute: minute,
        Weekdays: [PlanWeekday.Monday]);

    [TestMethod]
    public void TimerSyncMatchesAReportedDepartureWithThePlan()
    {
        var plan = new PlanTimerSyncPlan(Departure: new DateTimeOffset(2026, 12, 7, 7, 30, 0, TimeSpan.Zero));

        var status = PlanTimerSync.Evaluate([Departure(7, 30)], false, plan, MondayMorning, TimeZoneInfo.Utc);

        Assert.AreEqual(PlanTimerSyncState.Matches, status.State);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 7, 7, 30, 0, TimeSpan.Zero), status.NextTimer);
    }

    [TestMethod]
    public void TimerSyncReportsWhenThePlannedDepartureDiffers()
    {
        var plan = new PlanTimerSyncPlan(Departure: new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero));

        var status = PlanTimerSync.Evaluate([Departure(7, 30)], false, plan, MondayMorning, TimeZoneInfo.Utc);

        Assert.AreEqual(PlanTimerSyncState.Differs, status.State);
    }

    [TestMethod]
    public void TimerSyncComparesAChargingWindowAcrossMidnight()
    {
        var charging = new PlanSchedule(
            ScheduleKind.GlobalCharging,
            StartHour: 22,
            StartMinute: 0,
            EndHour: 6,
            EndMinute: 0);
        var plan = new PlanTimerSyncPlan(
            ChargingStart: new DateTimeOffset(2026, 12, 7, 22, 0, 0, TimeSpan.Zero),
            ChargingEnd: new DateTimeOffset(2026, 12, 8, 6, 0, 0, TimeSpan.Zero));

        var status = PlanTimerSync.Evaluate([charging], false, plan, MondayMorning, TimeZoneInfo.Utc);

        Assert.AreEqual(PlanTimerSyncState.Matches, status.State);
    }

    [TestMethod]
    public void AQueuedUpdateOutranksEveryTimerComparison()
    {
        var status = PlanTimerSync.Evaluate(null, true, default, MondayMorning, TimeZoneInfo.Utc);

        Assert.AreEqual(PlanTimerSyncState.UpdateQueued, status.State);
        Assert.IsTrue(status.NeedsAttention);
    }

    [TestMethod]
    public void NoReportedTimerAndAnUnreadableStoreHaveDistinctStates()
    {
        Assert.AreEqual(
            PlanTimerSyncState.NoTimers,
            PlanTimerSync.Evaluate([], false, default, MondayMorning, TimeZoneInfo.Utc).State);
        Assert.AreEqual(
            PlanTimerSyncState.Unknown,
            PlanTimerSync.Evaluate(null, false, default, MondayMorning, TimeZoneInfo.Utc).State);
    }

    [TestMethod]
    public void RoutineSummaryShowsItsOrderedSteps()
    {
        var routine = new PlanRoutineSummary(
            "r1", "Leave work", ["Climate", "Charge target", "Lock"]);

        Assert.AreEqual("Climate · Charge target · Lock", routine.StepsText);
        Assert.AreEqual("Leave work, Climate · Charge target · Lock", routine.AutomationName);
        Assert.IsTrue(routine.CanRun);
        Assert.IsFalse(new PlanRoutineSummary("r2", "Empty", []).CanRun);
    }

    [TestMethod]
    public void ChargerTimerRangeUsesTheChargerClock()
    {
        var timer = new PlanChargerScheduleItem(22, 5, 6, 0, true);

        Assert.AreEqual("22:05–06:00", timer.TimeRangeText);
    }

    [TestMethod]
    public void LiveChargingNeedsAPositiveReading()
    {
        Assert.IsFalse(new PlanLiveCharging(IsCharging: true).HasReading);
        Assert.IsTrue(new PlanLiveCharging(IsCharging: true, PowerKw: 11).HasReading);
        Assert.IsTrue(new PlanLiveCharging(IsCharging: true, SessionEnergyKwh: 4.2).HasReading);
    }
}
