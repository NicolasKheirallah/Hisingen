using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// PLAN-07: the schedule editor, its two authoring buttons and the command authority must agree
/// on which timer kinds are writable. A disabled Remote Schedules feature hides the onboard kinds
/// while leaving the local departure.
/// </summary>
[TestClass]
public sealed class PlanScheduleGateTests
{
    private static IReadOnlySet<string> Features(params AppFeature[] features) =>
        features.Select(AppFeatures.Id).ToHashSet(StringComparer.Ordinal);

    [TestMethod]
    public void OnlyTheRemoteSchedulesFeatureEnablesOnboardTimerKinds()
    {
        var none = Features();
        Assert.IsTrue(PlanScheduleGate.Allows(ScheduleKind.Departure, none));
        Assert.IsFalse(PlanScheduleGate.Allows(ScheduleKind.GlobalCharging, none));
        Assert.IsFalse(PlanScheduleGate.Allows(ScheduleKind.Climate, none));

        var chargingOnly = Features(AppFeature.RemoteCharging);
        Assert.IsFalse(PlanScheduleGate.Allows(ScheduleKind.GlobalCharging, chargingOnly));
        Assert.IsFalse(PlanScheduleGate.Allows(ScheduleKind.Climate, chargingOnly));

        var schedules = Features(AppFeature.RemoteSchedules);
        Assert.IsTrue(PlanScheduleGate.Allows(ScheduleKind.GlobalCharging, schedules));
        Assert.IsTrue(PlanScheduleGate.Allows(ScheduleKind.Climate, schedules));
    }

    [TestMethod]
    public void FilteringRemovesBothOnboardKindsAndKeepsTheLocalDeparture()
    {
        var kinds = new[]
        {
            ScheduleKind.Departure, ScheduleKind.GlobalCharging, ScheduleKind.Climate
        };

        CollectionAssert.AreEquivalent(
            new[] { ScheduleKind.Departure },
            PlanScheduleGate.Filter(kinds, Features()).ToArray());
        CollectionAssert.AreEquivalent(
            kinds,
            PlanScheduleGate.Filter(kinds, Features(AppFeature.RemoteSchedules)).ToArray());
    }
}

/// <summary>
/// PLAN-07: a timer write stays queued until the car reports the matching schedule back. A normal
/// refresh that still shows the previous timers must not drop the note; the bounded lifetime and a
/// refused write are the only ways it disappears without a report.
/// </summary>
[TestClass]
public sealed class PlanTimerUpdateStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static PlanSchedule Charging() => new(
        ScheduleKind.GlobalCharging,
        StartHour: 22,
        StartMinute: 30,
        EndHour: 6,
        EndMinute: 15,
        Weekdays: Array.Empty<PlanWeekday>(),
        IsActive: true);

    [TestMethod]
    public void AQueuedTimerSurvivesRefreshesUntilTheCarReportsIt()
    {
        var state = new PlanTimerUpdateState();
        var charging = Charging();
        state.Record(charging, delete: false, Now);

        Assert.IsTrue(state.IsQueued(Now.AddMinutes(1)));
        Assert.IsTrue(state.Observe(Array.Empty<PlanSchedule>(), Now.AddMinutes(1)),
            "A refresh that still shows the old timers keeps the queued note.");
        Assert.IsTrue(state.Observe(null, Now.AddMinutes(2)),
            "An unavailable schedule list cannot prove the write landed.");
        Assert.IsFalse(state.Observe(new[] { charging }, Now.AddMinutes(3)));
        Assert.IsFalse(state.IsQueued(Now.AddMinutes(3)));
    }

    [TestMethod]
    public void AQueuedTimerExpiresAfterItsBoundedLifetime()
    {
        var state = new PlanTimerUpdateState();
        state.Record(Charging(), delete: false, Now);

        Assert.IsFalse(state.Observe(Array.Empty<PlanSchedule>(), Now + PlanTimerUpdateState.Lifetime));
        Assert.IsFalse(state.IsQueued(Now + PlanTimerUpdateState.Lifetime));
    }

    [TestMethod]
    public void AQueuedDeleteClearsOnlyWhenTheTimerIsGone()
    {
        var state = new PlanTimerUpdateState();
        var charging = Charging();
        state.Record(charging, delete: true, Now);

        Assert.IsTrue(state.Observe(new[] { charging }, Now.AddMinutes(1)),
            "The timer is still reported, so the delete is queued.");
        Assert.IsFalse(state.Observe(Array.Empty<PlanSchedule>(), Now.AddMinutes(2)));
    }

    [TestMethod]
    public void ANewClimateTimerMatchesByItsWallTimeAndDaysRatherThanAnAssignedId()
    {
        var state = new PlanTimerUpdateState();
        var climate = new PlanSchedule(
            ScheduleKind.Climate,
            StartHour: 7,
            StartMinute: 30,
            Weekdays: new[] { PlanWeekday.Monday, PlanWeekday.Wednesday },
            IsActive: true);
        state.Record(climate, delete: false, Now);

        var reported = climate with { BackendId = "timer-9", Index = 2 };
        Assert.IsFalse(state.Observe(new[] { reported }, Now.AddMinutes(1)));
    }
}
