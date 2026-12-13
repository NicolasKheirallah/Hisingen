using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class AutomationEngineTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ScheduleFiresOnTheMatchingWeekdayWithinCatchUp()
    {
        var rule = Scheduled("morning", ScheduleTrigger.Create(7, 30, [DayOfWeek.Monday]), CommandCase.Lock);
        var context = AuthorizedContext(out var sink);

        // 2026-06-01 is a Monday; a late tick inside the fifteen-minute window still fires.
        Assert.AreEqual(1, AutomationEngine.Evaluate([rule], context, At(6, 1, 7, 35)).Count);
        Assert.AreEqual(1, sink.Dispatches.Count);
        Assert.AreEqual("morning", sink.Dispatches[0].RuleId);
        Assert.AreEqual(CommandCase.Lock, sink.Dispatches[0].Command);
        Assert.AreEqual<DateOnly?>(new DateOnly(2026, 6, 1), rule.LastFiredDay);

        // The next day is a Tuesday, which the weekday set excludes.
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], context, At(6, 2, 7, 35)).Count);
    }

    [TestMethod]
    public void ScheduleOutsideCatchUpIsSkippedAndInvalidTimesAreClamped()
    {
        var late = Scheduled("late", ScheduleTrigger.Create(7, 30, [DayOfWeek.Monday]), CommandCase.Lock);
        Assert.AreEqual(0, AutomationEngine.Evaluate([late], AuthorizedContext(out _), At(6, 1, 7, 50)).Count);
        Assert.IsNull(late.LastFiredDay);

        var clamped = Scheduled("clamped", ScheduleTrigger.Create(25, 99, [DayOfWeek.Monday]), CommandCase.Lock);
        Assert.AreEqual(1, AutomationEngine.Evaluate([clamped], AuthorizedContext(out _), At(6, 1, 23, 59)).Count);
    }

    [TestMethod]
    public void DispatchRequiresAuthorizationCapabilityAndRoutineRisk()
    {
        var rule = Scheduled("gated", ScheduleTrigger.Create(12, 0), CommandCase.Lock);
        var moment = At(6, 1, 12, 0);

        var unauthorized = new AutomationContext
        {
            Authorized = false,
            Capabilities = Cap("Lock"),
            GrantedCommands = AllGrants()
        };
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], unauthorized, moment).Count);

        var missingCapability = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap("Unlock"),
            GrantedCommands = AllGrants()
        };
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], missingCapability, moment).Count);

        // Unlock is security-sensitive, so an unattended path can never carry it.
        var sensitive = Scheduled("sensitive", ScheduleTrigger.Create(12, 0), CommandCase.Unlock);
        Assert.AreEqual(0, AutomationEngine.Evaluate([sensitive], AuthorizedContext(out _), moment).Count);
        Assert.IsNull(rule.LastFiredDay);
    }

    [TestMethod]
    public void GeofenceFiresOnCrossingOnlyAfterTheFirstObservationEstablishesABaseline()
    {
        const double homeLatitude = 57.7089;
        const double homeLongitude = 11.9746;
        var state = new Dictionary<string, bool>(StringComparer.Ordinal);
        var sink = new FakeSink();
        var rule = new AutomationRule
        {
            Id = "home",
            Trigger = GeofenceTrigger.Create(homeLatitude, homeLongitude, 150, GeofenceEvent.Entry),
            Command = CommandCase.CloseWindows
        };

        AutomationContext AtPosition(VehiclePosition position) => new()
        {
            Authorized = true,
            Capabilities = Cap("CloseWindows"),
            GrantedCommands = AllGrants(),
            GeofenceState = state,
            Sink = sink,
            VehiclePosition = position
        };

        // First snapshot inside only records the baseline; it is not an arrival.
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], AtPosition(new VehiclePosition(homeLatitude, homeLongitude, At(6, 1, 8, 0))), At(6, 1, 8, 0)).Count);
        Assert.IsTrue(state["home"]);

        // Leaving fires nothing for an entry trigger, but moves the baseline outside.
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], AtPosition(new VehiclePosition(58.0, 12.0, At(6, 1, 9, 0))), At(6, 1, 9, 0)).Count);
        Assert.IsFalse(state["home"]);

        // Coming back is the entry crossing.
        Assert.AreEqual(1, AutomationEngine.Evaluate([rule], AtPosition(new VehiclePosition(homeLatitude, homeLongitude, At(6, 1, 10, 0))), At(6, 1, 10, 0)).Count);
        Assert.AreEqual("geofence entry", sink.Dispatches[0].Reason);

        // A second crossing the same day is deduplicated by the fired day.
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], AtPosition(new VehiclePosition(58.0, 12.0, At(6, 1, 11, 0))), At(6, 1, 11, 0)).Count);
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], AtPosition(new VehiclePosition(homeLatitude, homeLongitude, At(6, 1, 12, 0))), At(6, 1, 12, 0)).Count);
        Assert.AreEqual(1, sink.Dispatches.Count);
    }

    [TestMethod]
    public void GeofenceRejectsStalePositionObservations()
    {
        var sink = new FakeSink();
        var rule = new AutomationRule
        {
            Id = "stale",
            Trigger = GeofenceTrigger.Create(57.7089, 11.9746, 150, GeofenceEvent.Entry),
            Command = CommandCase.CloseWindows
        };
        var state = new Dictionary<string, bool>(StringComparer.Ordinal);
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap("CloseWindows"),
            GrantedCommands = AllGrants(),
            GeofenceState = state,
            Sink = sink,
            VehiclePosition = new VehiclePosition(57.7089, 11.9746, Now.AddHours(-1))
        };

        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], context, Now).Count);
        Assert.AreEqual(0, sink.Dispatches.Count);
    }

    [TestMethod]
    public void CalendarFiresWithinTheLeadTimeAndRejectsUnusableEvents()
    {
        var fired = new HashSet<string>(StringComparer.Ordinal);
        var sink = new FakeSink();
        var trigger = CalendarEventTrigger.Create(15);

        AutomationContext With(params CalendarEvent[] events) => new()
        {
            Authorized = true,
            Capabilities = Cap("StartClimate"),
            GrantedCommands = AllGrants(),
            CalendarEvents = events,
            FiredCalendarOccurrences = fired,
            Sink = sink
        };

        var due = new CalendarEvent("e1", Now.AddMinutes(10), false, Now);
        Assert.AreEqual(1, AutomationEngine.Evaluate(
            [Scheduled("cal", trigger, CommandCase.StartClimate)], With(due), Now).Count);
        Assert.AreEqual(1, sink.Dispatches.Count);
        Assert.AreEqual("calendar lead 15", sink.Dispatches[0].Reason);

        // The occurrence key is shared across rules, so a second rule cannot replay it.
        Assert.AreEqual(0, AutomationEngine.Evaluate(
            [Scheduled("cal-dup", trigger, CommandCase.StartClimate)], With(due), Now).Count);
        // Already started, all-day and events beyond the lead are never due.
        Assert.AreEqual(0, AutomationEngine.Evaluate(
            [Scheduled("started", trigger, CommandCase.StartClimate)],
            With(new CalendarEvent("e2", Now.AddMinutes(-5), false, Now)), Now).Count);
        Assert.AreEqual(0, AutomationEngine.Evaluate(
            [Scheduled("all-day", trigger, CommandCase.StartClimate)],
            With(new CalendarEvent("e3", Now.AddMinutes(10), true, Now)), Now).Count);
        Assert.AreEqual(0, AutomationEngine.Evaluate(
            [Scheduled("early", trigger, CommandCase.StartClimate)],
            With(new CalendarEvent("e4", Now.AddMinutes(30), false, Now)), Now).Count);
    }

    [TestMethod]
    public void CalendarSelectionFiltersKnownCalendarIdsAndKeepsLegacyEvents()
    {
        var fired = new HashSet<string>(StringComparer.Ordinal);
        var sink = new FakeSink();
        var rule = new AutomationRule
        {
            Id = "work-calendar",
            Trigger = CalendarEventTrigger.Create(15),
            Command = CommandCase.StartClimate,
            CalendarIds = ["work"]
        };
        AutomationContext With(params CalendarEvent[] events) => new()
        {
            Authorized = true,
            Capabilities = Cap("StartClimate"),
            GrantedCommands = AllGrants(),
            CalendarEvents = events,
            FiredCalendarOccurrences = fired,
            Sink = sink
        };

        // A different named calendar is excluded; a rule without an id list still sees every event.
        Assert.AreEqual(0, AutomationEngine.Evaluate(
            [rule], With(new CalendarEvent("home-event", Now.AddMinutes(10), false, Now,
                "home")), Now).Count);
        rule.LastFiredDay = null;
        Assert.AreEqual(1, AutomationEngine.Evaluate(
            [rule], With(new CalendarEvent("work-event", Now.AddMinutes(10), false, Now,
                "work")), Now).Count);
        Assert.AreEqual("calendar lead 15", sink.Dispatches[^1].Reason);

        // Events from a reader that does not name a calendar keep the previous all-events behavior.
        fired.Clear();
        rule.LastFiredDay = null;
        Assert.AreEqual(1, AutomationEngine.Evaluate(
            [rule], With(new CalendarEvent("legacy-event", Now.AddMinutes(10), false, Now)),
            Now).Count);
    }

    [TestMethod]
    public void PriceThresholdAlertsOnARetailCrossingAndHonoursThePriceBasis()
    {
        var hourStart = new DateTimeOffset(2026, 6, 1, 11, 0, 0, TimeSpan.Zero);
        var now = hourStart.AddMinutes(30);
        var retail = new ElectricityRatePolicy(ElectricityRateMode.Automatic, 100, 0, IncludesVAT: false);
        var slots = PriceSeries(hourStart, previous: 1.0, current: 2.5);

        var retailDecision = PriceAlertPolicy.Evaluate(slots, retail, PriceBasis.Retail, now, threshold: 3.0);
        Assert.AreEqual(PriceAlertDecisionKind.Alert, retailDecision.Kind);
        Assert.AreEqual(PriceAlertWindow.Current, retailDecision.Crossing!.Value.Window);
        Assert.AreEqual(hourStart, retailDecision.Crossing!.Value.SlotStart);

        // All-in compares the raw slot price, not the marked-up retail figure.
        var allIn = PriceAlertPolicy.Evaluate(slots, retail, PriceBasis.AllIn, now, threshold: 2.2);
        Assert.AreEqual(PriceAlertDecisionKind.Alert, allIn.Kind);

        var rule = new AutomationRule
        {
            Id = "price",
            Trigger = new PriceThresholdTrigger(3.0, PriceBasis.Retail),
            Command = CommandCase.SetChargeTarget
        };
        var context = PriceContext(slots, retail, PriceBasis.Retail, out var sink);
        Assert.AreEqual(1, AutomationEngine.Evaluate([rule], context, now).Count);
        Assert.AreEqual(1, sink.Dispatches.Count);
        Assert.AreEqual("price current crossing", sink.Dispatches[0].Reason);
    }

    [TestMethod]
    public void PriceAlertPolicyDeduplicatesAcrossQuietPeriodAndAnnouncedSlot()
    {
        var hourStart = new DateTimeOffset(2026, 6, 1, 11, 0, 0, TimeSpan.Zero);
        var now = hourStart.AddMinutes(30);
        var slots = PriceSeries(hourStart, previous: 1.0, current: 2.5);
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic, 0, 0, IncludesVAT: false);

        var first = PriceAlertPolicy.Evaluate(slots, policy, PriceBasis.AllIn, now, threshold: 2.0);
        Assert.AreEqual(PriceAlertDecisionKind.Alert, first.Kind);

        var quiet = PriceAlertPolicy.Evaluate(slots, policy, PriceBasis.AllIn, now, threshold: 2.0,
            lastAlertAt: now);
        Assert.AreEqual(PriceAlertDecisionKind.QuietPeriod, quiet.Kind);

        var announced = PriceAlertPolicy.Evaluate(slots, policy, PriceBasis.AllIn, now, threshold: 2.0,
            lastAlertedSlotStart: first.Crossing!.Value.SlotStart);
        Assert.AreEqual(PriceAlertDecisionKind.AlreadyAnnounced, announced.Kind);
    }

    [TestMethod]
    public void PriceAlertPolicyNeedsFullCoverageBeforeComparingTheNextHour()
    {
        var hourStart = new DateTimeOffset(2026, 6, 1, 11, 0, 0, TimeSpan.Zero);
        var now = hourStart.AddMinutes(30);
        var hourEnd = hourStart.AddHours(1);
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic, 0, 0, IncludesVAT: false);

        // The next hour is high but only half covered, so no crossing may be declared.
        var partial = new[]
        {
            new PriceSlot(hourStart.AddHours(-1), hourStart, 1.0),
            new PriceSlot(hourStart, hourEnd, 1.0),
            new PriceSlot(hourEnd, hourEnd.AddMinutes(30), 5.0)
        };
        Assert.AreEqual(PriceAlertDecisionKind.BelowThreshold,
            PriceAlertPolicy.Evaluate(partial, policy, PriceBasis.AllIn, now, threshold: 3.0).Kind);

        Assert.AreEqual(PriceAlertDecisionKind.NoSeries,
            PriceAlertPolicy.Evaluate([], policy, PriceBasis.AllIn, now, threshold: 3.0).Kind);
        Assert.AreEqual(PriceAlertDecisionKind.ThresholdNotSet,
            PriceAlertPolicy.Evaluate(partial, policy, PriceBasis.AllIn, now, threshold: 0).Kind);
    }

    [TestMethod]
    public void ADispatchIsLimitedToOnePerRulePerDay()
    {
        var rule = Scheduled("daily", ScheduleTrigger.Create(7, 0), CommandCase.Lock);
        var context = AuthorizedContext(out var sink);

        Assert.AreEqual(1, AutomationEngine.Evaluate([rule], context, At(6, 1, 7, 0)).Count);
        Assert.AreEqual(0, AutomationEngine.Evaluate([rule], context, At(6, 1, 7, 5)).Count);
        Assert.AreEqual(1, sink.Dispatches.Count);

        Assert.AreEqual(1, AutomationEngine.Evaluate([rule], context, At(6, 2, 7, 0)).Count);
        Assert.AreEqual(2, sink.Dispatches.Count);
    }

    [TestMethod]
    public void RoutineDispatchesInOrderAndStopsAtTheFirstDeniedStep()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "Leave work",
            Steps =
            [
                new RoutineStep(CommandCase.StartClimate, true),
                new RoutineStep(CommandCase.SetChargeTarget, true),
                new RoutineStep(CommandCase.Unlock, false),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };

        var report = routine.Run(sink, Now);

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(2, report.StoppedAtIndex);
        CollectionAssert.AreEqual(
            new[] { CommandCase.StartClimate, CommandCase.SetChargeTarget }, report.SentSteps.ToArray());
        Assert.AreEqual(2, sink.Dispatches.Count);
        Assert.AreEqual(CommandCase.SetChargeTarget, sink.Dispatches[1].Command);
        Assert.AreEqual("routine step 2", sink.Dispatches[1].Reason);
    }

    [TestMethod]
    public void RoutineCapabilityCheckCancelsTheRemainingSteps()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "Charge and lock",
            Steps =
            [
                new RoutineStep(CommandCase.SetChargeTarget, true),
                new RoutineStep(CommandCase.CloseWindows, true),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };

        var report = routine.Run(sink, Now, capabilityCheck: command => command != CommandCase.CloseWindows);

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(1, report.StoppedAtIndex);
        CollectionAssert.AreEqual(new[] { CommandCase.SetChargeTarget }, report.SentSteps.ToArray());
        Assert.AreEqual(1, sink.Dispatches.Count);
    }

    [TestMethod]
    public void RoutineCompletesWhenEveryIndependentStepIsAuthorized()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "Wind down",
            Steps =
            [
                new RoutineStep(CommandCase.StopClimate, true),
                new RoutineStep(CommandCase.CloseWindows, true),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };

        var report = routine.Run(sink, Now);

        Assert.AreEqual(RoutineOutcome.Completed, report.Outcome);
        Assert.AreEqual(3, report.SentSteps.Count);
        Assert.AreEqual(3, sink.Dispatches.Count);
    }

    [TestMethod]
    public void InteractiveRoutineLetsTheRouterConfirmASecuritySensitiveStep()
    {
        var routine = new Routine
        {
            Name = "Unlock and load",
            Steps =
            [
                new RoutineStep(CommandCase.StartClimate, true),
                new RoutineStep(CommandCase.Unlock, true),
                new RoutineStep(CommandCase.OpenTailgate, true)
            ]
        };
        var context = AuthorizedContext(out var interactiveSink) with
        {
            OwnerVerificationRequiredForEveryCommand = true
        };

        var unattended = routine.Run(interactiveSink, Now, context);
        Assert.AreEqual(RoutineOutcome.Stopped, unattended.Outcome);
        Assert.AreEqual(0, interactiveSink.Dispatches.Count);

        var interactive = routine.RunInteractive(interactiveSink, Now, context);
        Assert.AreEqual(RoutineOutcome.Completed, interactive.Outcome);
        CollectionAssert.AreEqual(
            new[] { CommandCase.StartClimate, CommandCase.Unlock, CommandCase.OpenTailgate },
            interactive.SentSteps.ToArray());
        Assert.AreEqual(3, interactiveSink.Dispatches.Count);
    }

    private static AutomationRule Scheduled(string id, AutomationTrigger trigger, CommandCase command) =>
        new() { Id = id, Trigger = trigger, Command = command };

    private static IReadOnlySet<string> Cap(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    private static IReadOnlySet<CommandCase> AllGrants() =>
        new HashSet<CommandCase>(Enum.GetValues<CommandCase>());

    private static AutomationContext AuthorizedContext(out FakeSink sink)
    {
        sink = new FakeSink();
        return new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap(Enum.GetNames<CommandCase>()),
            GrantedCommands = AllGrants(),
            Sink = sink
        };
    }

    private static AutomationContext PriceContext(
        IReadOnlyList<PriceSlot> slots, ElectricityRatePolicy policy, PriceBasis basis, out FakeSink sink)
    {
        sink = new FakeSink();
        return new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap(Enum.GetNames<CommandCase>()),
            GrantedCommands = AllGrants(),
            Sink = sink,
            PriceSlots = slots,
            RatePolicy = policy,
            PriceAlertBasis = basis
        };
    }

    private static IReadOnlyList<PriceSlot> PriceSeries(
        DateTimeOffset hourStart, double previous, double current) =>
    [
        new PriceSlot(hourStart.AddHours(-1), hourStart, previous),
        new PriceSlot(hourStart, hourStart.AddHours(1), current)
    ];

    private static DateTimeOffset At(int month, int day, int hour, int minute) =>
        new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private sealed class FakeSink : IAutomationSink
    {
        public List<AutomationDispatch> Dispatches { get; } = [];

        public void Dispatch(AutomationDispatch dispatch) => Dispatches.Add(dispatch);
    }
}
