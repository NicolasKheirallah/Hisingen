using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic coverage for authored automations: the public store API, strict validation,
/// capability/grant gating, routines, calendar and planner kinds, broadcast and recurring reports.
/// No network, calendar or credential access is involved.
/// </summary>
[TestClass]
public sealed class AutomationActivationTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly AutomationTarget Car = AutomationTarget.Create("volvo", "account-1", "VIN-1");
    private static readonly AutomationTarget SecondCar = AutomationTarget.Create("polestar", "account-2", "VIN-2");
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    private readonly List<string> paths = [];

    [TestInitialize]
    public void SetUp() => paths.Clear();

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var path in paths)
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }

        paths.Clear();
    }

    [TestMethod]
    public void AuthoringApiAddsUpdatesListsTogglesAndDeletesRulesWithAllTriggers()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        var schedule = new AutomationRule
        {
            Id = "schedule",
            Trigger = ScheduleTrigger.Create(7, 30, [DayOfWeek.Monday]),
            Command = CommandCase.SetChargeTarget,
            Target = Car
        };
        var geofence = new AutomationRule
        {
            Id = "geofence",
            Trigger = GeofenceTrigger.Create(57.7089, 11.9746, 150, GeofenceEvent.Entry),
            Command = CommandCase.StartClimate
        };
        var calendar = new AutomationRule
        {
            Id = "calendar",
            Trigger = CalendarEventTrigger.Create(15),
            Command = CommandCase.StartPreCleaning,
            Enabled = false
        };
        var price = new AutomationRule
        {
            Id = "price",
            Trigger = new PriceThresholdTrigger(3.5, PriceBasis.AllIn),
            Command = CommandCase.SetChargeTarget,
            Parameters = Values(("percent", "80"))
        };

        Assert.IsTrue(store.Add(schedule));
        Assert.IsTrue(store.Add(geofence));
        Assert.IsTrue(store.Add(calendar));
        Assert.IsTrue(store.Add(price));
        Assert.IsFalse(store.Add(schedule), "add must not silently replace an id");
        Assert.HasCount(4, store.List());

        var replacement = schedule with
        {
            Trigger = ScheduleTrigger.Create(8, 0, [DayOfWeek.Tuesday]),
            Target = SecondCar,
            Parameters = Values(("percent", "90"))
        };
        Assert.IsTrue(store.Update(replacement));
        Assert.IsFalse(store.Update(schedule with { Id = "missing" }));

        var updated = store.List().Single(rule => rule.Id == "schedule");
        Assert.AreEqual(SecondCar, updated.Target);
        Assert.AreEqual(CommandCase.SetChargeTarget, updated.Command);
        Assert.AreEqual(8, ((ScheduleTrigger)updated.Trigger).Hour);
        Assert.AreEqual("90", updated.Parameters["percent"]);

        Assert.IsTrue(store.SetEnabled("calendar", true));
        Assert.IsTrue(store.List().Single(rule => rule.Id == "calendar").Enabled);
        Assert.IsFalse(store.SetEnabled("missing", true));
        Assert.IsTrue(store.Delete("price"));
        Assert.IsFalse(store.Delete("price"));

        var reopened = new AutomationRuleStore(path).List();
        Assert.HasCount(3, reopened);
        Assert.AreEqual(AutomationRuleKind.Trigger, reopened[0].Kind);
        Assert.AreEqual(GeofenceEvent.Entry, ((GeofenceTrigger)reopened[1].Trigger).Event);
        Assert.IsTrue(reopened[2].Enabled);
    }

    [TestMethod]
    public void MalformedRulesAndCredentialPayloadsAreRejectedWithoutPersistence()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);

        Assert.IsFalse(store.Add(new AutomationRule { Id = "  ", Command = CommandCase.Lock }));
        Assert.IsFalse(store.Add(Rule("bad-command", (CommandCase)9999)));
        Assert.IsFalse(store.Add(Rule("unlock", CommandCase.Unlock)));
        Assert.IsFalse(store.Add(Rule("custom", CommandCase.Lock, new CustomTrigger())));
        Assert.IsFalse(store.Add(Rule("nan", CommandCase.Lock,
            new GeofenceTrigger(double.NaN, 10, 100, GeofenceEvent.Entry))));
        Assert.IsFalse(store.Add(Rule("freeze", CommandCase.Lock, new CalendarEventTrigger(0))));
        Assert.IsFalse(store.Add(Rule("free-price", CommandCase.Lock,
            new PriceThresholdTrigger(0, PriceBasis.Retail))));
        Assert.IsFalse(store.Add(Rule("bad-weekday", CommandCase.Lock,
            new ScheduleTrigger(7, 0, new HashSet<DayOfWeek> { (DayOfWeek)99 }))));
        Assert.IsFalse(store.Add(Rule("token", CommandCase.Lock,
            trigger: null, parameters: Values(("access_token", "secret")))));
        Assert.IsFalse(store.Add(Rule("hour-out-of-range", CommandCase.Lock,
            new ScheduleTrigger(25, 0, new HashSet<DayOfWeek>()))));

        // Fleet and planner kinds carry their own consent requirements.
        Assert.IsFalse(store.Add(new AutomationRule
        {
            Id = "broadcast-without-opt-in",
            Kind = AutomationRuleKind.Broadcast,
            Command = CommandCase.Lock,
            ConfirmedByOwner = true
        }));
        Assert.IsFalse(store.Add(new AutomationRule
        {
            Id = "planner-without-consent",
            Kind = AutomationRuleKind.PlannerAutoStart,
            Trigger = ScheduleTrigger.Create(2, 0),
            Command = CommandCase.StartChargingOverride
        }));

        Assert.IsEmpty(store.List());
        Assert.IsFalse(File.ReadAllText(path).Contains("secret", StringComparison.Ordinal));

        // A hand-edited row carrying a credential is not decoded back into the authoring layer.
        InsertRaw(path, "injected", CommandCase.Lock, Values(("access_token", "secret")));
        Assert.IsEmpty(store.List());
    }

    [TestMethod]
    public void AllFourTriggersEvaluateFromInjectedShellContextAndFailClosedWithoutIt()
    {
        var session = Session(Car, ("Lock", CommandCase.Lock),
            ("CloseWindows", CommandCase.CloseWindows),
            ("StartClimate", CommandCase.StartClimate),
            ("StartPreCleaning", CommandCase.StartPreCleaning),
            ("SetChargeTarget", CommandCase.SetChargeTarget));
        var context = AutomationContext.ForSession(session);

        var schedule = Rule("schedule", ScheduleTrigger.Create(12, 0), CommandCase.Lock);
        Assert.HasCount(1, AutomationEngine.Evaluate([schedule], context, Now));

        var geofence = Rule("geofence",
            GeofenceTrigger.Create(57.7089, 11.9746, 150, GeofenceEvent.Exit), CommandCase.CloseWindows)
            with
        { Target = Car };
        var inside = context with { VehiclePosition = new VehiclePosition(57.7089, 11.9746, Now) };
        Assert.IsEmpty(AutomationEngine.Evaluate([geofence], inside, Now));
        var outside = context with { VehiclePosition = new VehiclePosition(58.0, 12.0, Now) };
        var crossed = AutomationEngine.Evaluate([geofence], outside, Now);
        Assert.HasCount(1, crossed);
        Assert.AreEqual("geofence exit", crossed[0].Reason);
        Assert.AreEqual(Car, crossed[0].Target);

        var preconditioning = new AutomationRule
        {
            Id = "calendar",
            Kind = AutomationRuleKind.CalendarPreconditioning,
            Trigger = CalendarEventTrigger.Create(15),
            Command = CommandCase.StartClimate,
            LeadMinutes = 45,
            CalendarIds = ["work"],
            ConfirmedByOwner = true
        };
        var withEvent = context.WithCalendarEvents([new CalendarEvent("e1", Now.AddMinutes(30), false, Now)]);
        var calendarDispatch = AutomationEngine.Evaluate([preconditioning], withEvent, Now);
        Assert.HasCount(1, calendarDispatch);
        Assert.AreEqual("calendar lead 45", calendarDispatch[0].Reason);
        var request = AutomationRequests.CalendarFor(preconditioning, Now);
        Assert.AreEqual(45, request.LeadMinutes);
        CollectionAssert.AreEqual(new[] { "work" }, request.CalendarIds.ToArray());
        Assert.AreEqual(TimeSpan.FromHours(48), request.Lookahead);

        var hourStart = new DateTimeOffset(2026, 6, 1, 11, 0, 0, TimeSpan.Zero);
        var price = Rule("price", new PriceThresholdTrigger(3.0, PriceBasis.Retail),
            CommandCase.SetChargeTarget, Values(("percent", "80")));
        var priced = context with
        {
            PriceSlots =
            [
                new PriceSlot(hourStart.AddHours(-1), hourStart, 1.0),
                new PriceSlot(hourStart, hourStart.AddHours(1), 2.5)
            ],
            RatePolicy = new ElectricityRatePolicy(ElectricityRateMode.Automatic, 100, 0, false)
        };
        Assert.HasCount(1, AutomationEngine.Evaluate([price], priced, hourStart.AddMinutes(30)));

        // No shell snapshot, and no capabilities in a legacy context, both deny every rule.
        Assert.IsEmpty(AutomationEngine.Evaluate([Rule("denied", ScheduleTrigger.Create(12, 0), CommandCase.Lock)],
            AutomationContext.ForSession(new AutomationCapabilitySnapshot { Authorized = true, ActiveTarget = Car }), Now));
        Assert.IsEmpty(AutomationEngine.Evaluate(
            [Rule("denied", ScheduleTrigger.Create(12, 0), CommandCase.Lock)], new AutomationContext(), Now));
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            AutomationEngine.Evaluate([Rule("denied", ScheduleTrigger.Create(12, 0), CommandCase.Lock)], null!, Now));
    }

    [TestMethod]
    public void CapabilityGrantOptInAndConfirmationGatesDenyUnattendedSends()
    {
        var rule = Rule("gated", ScheduleTrigger.Create(12, 0), CommandCase.Lock);
        var withCapability = new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = Car,
            ObservedAt = Now,
            Capabilities = Cap(("Lock", CommandCase.Lock)),
            GrantedCommands = new HashSet<CommandCase>()
        };
        Assert.IsEmpty(AutomationEngine.Evaluate([rule], AutomationContext.ForSession(withCapability), Now),
            "a capability without a write grant must not fire");

        var withGrant = withCapability with { Capabilities = new HashSet<string>(StringComparer.Ordinal) };
        Assert.IsEmpty(AutomationEngine.Evaluate([rule], AutomationContext.ForSession(withGrant), Now),
            "a grant without a capability must not fire");

        var noSnapshot = withCapability with { ObservedAt = default };
        Assert.IsEmpty(AutomationEngine.Evaluate([rule], AutomationContext.ForSession(noSnapshot), Now));

        var optedOut = withCapability with { Authorized = false, GrantedCommands = Cap(CommandCase.Lock) };
        Assert.IsEmpty(AutomationEngine.Evaluate([rule], AutomationContext.ForSession(optedOut), Now));

        var legacy = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap(("Lock", CommandCase.Lock)),
            GrantedCommands = Cap(CommandCase.Lock)
        };
        Assert.IsEmpty(AutomationEngine.Evaluate(
            [rule with { RequiresConfirmation = true }], legacy with { }, Now));
        Assert.IsEmpty(AutomationEngine.Evaluate([rule],
            legacy with { OwnerVerificationRequiredForEveryCommand = true }, Now));

        var confirmed = Rule("confirmed", ScheduleTrigger.Create(12, 0), CommandCase.Lock) with
        {
            ConfirmedByOwner = true
        };
        Assert.HasCount(1, AutomationEngine.Evaluate([confirmed],
            legacy with { OwnerVerificationRequiredForEveryCommand = true }, Now));
    }

    [TestMethod]
    public void RoutinesCanBeNamedOrderedPersistedAndRunWithAReport()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        var routine = RoutineDefinition.Create("morning", "Leave work")
            .AddStep(CommandCase.StartClimate)
            .AddStep(CommandCase.SetChargeTarget, parameters: Values(("percent", "80")))
            .AddStep(CommandCase.Lock);
        Assert.IsTrue(store.SaveRoutine(routine));
        Assert.IsTrue(store.RenameRoutine("morning", "Depart"));
        Assert.IsTrue(store.InsertRoutineStep("morning", 1, new RoutineStep(CommandCase.CloseWindows, true)));
        var inserted = store.ReadRoutine("morning")!;
        Assert.AreEqual(CommandCase.CloseWindows, inserted.Steps[1].Command);
        Assert.IsTrue(store.MoveRoutineStep("morning", 1, 2));
        Assert.AreEqual(CommandCase.SetChargeTarget, store.ReadRoutine("morning")!.Steps[1].Command);
        Assert.IsTrue(store.RemoveRoutineStep("morning", 0));
        Assert.IsFalse(store.RemoveRoutineStep("morning", 99));
        Assert.IsTrue(store.ReplaceRoutineStep("morning", 0, new RoutineStep(CommandCase.StartClimate, true)));
        var saved = new AutomationRuleStore(path).ListRoutines().Single();
        Assert.AreEqual("Depart", saved.Name);
        Assert.HasCount(3, saved.Steps);
        Assert.AreEqual(CommandCase.StartClimate, saved.Steps[0].Command);

        var sent = new List<CommandCase>();
        var host = new AutomationHost((command, scope) =>
        {
            sent.Add(command);
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, $"r{sent.Count}", Now));
        }, Vehicle);
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap(Enum.GetNames<CommandCase>()),
            GrantedCommands = Cap(Enum.GetValues<CommandCase>())
        };
        var report = host.RunRoutine(saved, context, Now);
        Assert.AreEqual(RoutineOutcome.Completed, report.Report.Outcome);
        Assert.IsTrue(report.Completed);
        Assert.HasCount(3, report.Outcomes);
        CollectionAssert.AreEqual(
            new[] { CommandCase.StartClimate, CommandCase.CloseWindows, CommandCase.Lock }, sent.ToArray());
        Assert.AreEqual(3, report.Report.StepReports!.Count);

        sent.Clear();
        var blocked = saved with
        {
            Steps = [new RoutineStep(CommandCase.Lock, false), new RoutineStep(CommandCase.CloseWindows, true)]
        };
        var stopped = host.RunRoutine(blocked, context, Now);
        Assert.AreEqual(RoutineOutcome.Stopped, stopped.Report.Outcome);
        Assert.AreEqual(0, stopped.Report.StoppedAtIndex);
        Assert.IsEmpty(sent);
        Assert.IsTrue(store.DeleteRoutine("morning"));
        Assert.IsEmpty(store.ListRoutines());
    }

    [TestMethod]
    public void BroadcastRequiresFleetOptInAndPerVehicleCapabilityGates()
    {
        var sent = new List<AutomationTarget>();
        var host = new AutomationHost((command, scope) =>
        {
            sent.Add(new AutomationTarget(scope.Provider, scope.AccountId, scope.Vin));
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now));
        }, Vehicle);
        var session = new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = Car,
            ObservedAt = Now,
            Capabilities = Cap(("Lock", CommandCase.Lock)),
            GrantedCommands = Cap(CommandCase.Lock),
            PerVehicleCapabilities = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [Car.Vin] = Cap(("Lock", CommandCase.Lock)),
                [SecondCar.Vin] = new HashSet<string>(StringComparer.Ordinal)
            },
            PerVehicleGrants = new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [Car.Vin] = Cap(CommandCase.Lock),
                [SecondCar.Vin] = new HashSet<CommandCase>()
            }
        };
        var context = AutomationContext.ForSession(session);

        var noConsent = new AutomationRule
        {
            Id = "broadcast-no-consent",
            Kind = AutomationRuleKind.Broadcast,
            Command = CommandCase.Lock,
            ConfirmedByOwner = true,
            VehicleOptIns = OptIns(("VIN-1", true))
        };
        var refused = host.BroadcastAsync(noConsent, [Car], context, Now).GetAwaiter().GetResult();
        Assert.IsEmpty(refused.Outcomes);
        Assert.HasCount(1, refused.Skipped);
        Assert.IsEmpty(sent);

        var optedIn = noConsent with { Id = "broadcast", FleetOptIn = true };
        var report = host.BroadcastAsync(optedIn, [Car, SecondCar], context, Now).GetAwaiter().GetResult();
        Assert.HasCount(1, report.Outcomes);
        Assert.IsTrue(report.Outcomes[0].Sent);
        Assert.HasCount(1, report.Skipped);
        Assert.AreEqual("vehicle not opted in", report.Skipped[0].Reason);
        Assert.AreEqual(Car.Vin, sent.Single().Vin);

        var bothOptedIn = optedIn with { VehicleOptIns = OptIns(("VIN-1", true), ("VIN-2", true)) };
        var gated = host.BroadcastAsync(bothOptedIn, [Car, SecondCar], context, Now.AddMinutes(1)).GetAwaiter().GetResult();
        Assert.AreEqual(1, gated.SentCount);
        Assert.AreEqual("capability not proven for this vehicle", gated.Skipped.Single().Reason);
    }

    [TestMethod]
    public void BroadcastReachesANonSelectedCarWithItsOwnPerVehicleMaps()
    {
        var sent = new List<AutomationTarget>();
        var host = new AutomationHost((command, scope) =>
        {
            sent.Add(new AutomationTarget(scope.Provider, scope.AccountId, scope.Vin));
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now));
        }, Vehicle);
        IReadOnlySet<CommandCase> lockOnly = Cap(CommandCase.Lock);
        var session = new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = Car,
            ObservedAt = Now,
            Capabilities = Cap(("Lock", CommandCase.Lock)),
            GrantedCommands = lockOnly,
            PerVehicleCapabilities = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [Car.Vin] = Cap(("Lock", CommandCase.Lock)),
                [SecondCar.Vin] = Cap(("Lock", CommandCase.Lock))
            },
            PerVehicleGrants = new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase)
            {
                [Car.Vin] = lockOnly,
                [SecondCar.Vin] = lockOnly
            }
        };
        var rule = new AutomationRule
        {
            Id = "fleet",
            Kind = AutomationRuleKind.Broadcast,
            Command = CommandCase.Lock,
            ConfirmedByOwner = true,
            FleetOptIn = true,
            VehicleOptIns = OptIns(("VIN-1", true), ("VIN-2", true))
        };

        var report = host.BroadcastAsync(
            rule, [Car, SecondCar], AutomationContext.ForSession(session), Now).GetAwaiter().GetResult();

        Assert.AreEqual(2, report.SentCount);
        Assert.IsEmpty(report.Skipped);
        CollectionAssert.AreEquivalent(
            new[] { Car.Vin.ToUpperInvariant(), SecondCar.Vin.ToUpperInvariant() },
            sent.Select(target => target.Vin.ToUpperInvariant()).ToArray());
    }

    [TestMethod]
    public void BroadcastSkipTextHidesTheVinWhenRedactionIsOn()
    {
        var skip = new BroadcastSkip(
            AutomationTarget.Create("volvo", "account", "ABCDE12345"), "capability missing");

        Assert.AreEqual("capability missing", AutomationHost.DescribeSkip(skip, redactVin: true));
        Assert.AreEqual("2345 — capability missing", AutomationHost.DescribeSkip(skip, redactVin: false));
    }

    [TestMethod]
    public void CalendarPlannerAndRecurringReportKindsPersistAndSurfaceWithoutExternalCalls()
    {
        var path = NewPath();
        var store = new AutomationRuleStore(path);
        var calendar = new AutomationRule
        {
            Id = "precondition",
            Kind = AutomationRuleKind.CalendarPreconditioning,
            Trigger = CalendarEventTrigger.Create(15),
            Command = CommandCase.StartClimate,
            LeadMinutes = 45,
            CalendarIds = ["work"],
            ConfirmedByOwner = true,
            Target = Car
        };
        var planner = new AutomationRule
        {
            Id = "auto-start",
            Kind = AutomationRuleKind.PlannerAutoStart,
            Trigger = ScheduleTrigger.Create(2, 0),
            Command = CommandCase.StartChargingOverride,
            LeadMinutes = 10,
            ConfirmedByOwner = true
        };
        var report = new AutomationRule
        {
            Id = "weekly",
            Kind = AutomationRuleKind.RecurringReport,
            Command = CommandCase.StartClimate,
            ReportCadence = Hisingen.Persistence.Automation.ReportCadence.Weekly,
            FleetOptIn = true,
            ConfirmedByOwner = true,
            VehicleOptIns = OptIns(("VIN-1", true))
        };
        Assert.IsTrue(store.Add(calendar));
        Assert.IsTrue(store.Add(planner));
        Assert.IsTrue(store.Add(report));

        var decoded = new AutomationRuleStore(path).List();
        Assert.HasCount(3, decoded);
        var decodedCalendar = decoded.Single(rule => rule.Id == "precondition");
        Assert.AreEqual(AutomationRuleKind.CalendarPreconditioning, decodedCalendar.Kind);
        Assert.AreEqual(45, decodedCalendar.LeadMinutes);
        CollectionAssert.AreEqual(new[] { "work" }, decodedCalendar.CalendarIds.ToArray());
        Assert.AreEqual(AutomationRuleKind.PlannerAutoStart, decoded.Single(rule => rule.Id == "auto-start").Kind);
        var decodedReport = decoded.Single(rule => rule.Id == "weekly");
        Assert.AreEqual(Hisingen.Persistence.Automation.ReportCadence.Weekly, decodedReport.ReportCadence);
        Assert.IsTrue(decodedReport.AllowsVehicle("vin-1"));
        Assert.IsFalse(decodedReport.AllowsVehicle("VIN-2"));

        var plannerRequest = AutomationRequests.PlannerAutoStartFor(decoded.Single(rule => rule.Id == "auto-start"), Now);
        Assert.AreEqual(10, plannerRequest.LeadMinutes);
        Assert.IsTrue(plannerRequest.ConfirmedByOwner);
        Assert.IsFalse(plannerRequest.RequiresConfirmation);

        var context = AutomationContext.ForSession(new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = Car,
            ObservedAt = Now
        });
        var due = RecurringReports.Due(decoded, context, Now);
        Assert.HasCount(1, due);
        Assert.AreEqual(new DateOnly(2026, 6, 1), due[0].WindowStart);
        Assert.AreEqual(new DateOnly(2026, 6, 8), due[0].WindowEnd);
        Assert.IsEmpty(RecurringReports.Due(decoded, context, Now), "one banner per period");
        Assert.IsEmpty(RecurringReports.Due(decoded, context, Now.AddDays(1)));
    }

    [TestMethod]
    public void APersistedReportDayStopsARelaunchFromRepeatingTheSameWindow()
    {
        var report = new AutomationRule
        {
            Id = "monthly",
            Kind = AutomationRuleKind.RecurringReport,
            ReportCadence = Hisingen.Persistence.Automation.ReportCadence.Monthly,
            FleetOptIn = true,
            ConfirmedByOwner = true,
            VehicleOptIns = OptIns(("VIN-1", true)),
            LastFiredDay = new DateOnly(2026, 6, 1)
        };
        var context = AutomationContext.ForSession(new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = Car,
            ObservedAt = Now
        });

        Assert.IsEmpty(RecurringReports.Due([report], context, Now));
        report.LastFiredDay = null;
        Assert.HasCount(1, RecurringReports.Due([report], context, Now));

        // A report for another named car is not due while that car is not selected.
        Assert.IsEmpty(RecurringReports.Due(
            [report with { Target = SecondCar }], context, Now));
    }

    [TestMethod]
    public async Task ParameterizedCommandsUseSchemaDefaultsAndAuthoredOverrides()
    {
        var canonical = AutomationHost.ResolveParameters(CommandCase.SetChargeTarget, null);
        Assert.IsTrue(canonical.IsValid);
        Assert.AreEqual("50", canonical.Values["percent"]);

        var authored = AutomationHost.ResolveParameters(
            CommandCase.SetChargeTarget, Values(("percent", "80")));
        Assert.AreEqual("80", authored.Values["percent"]);

        var missingId = AutomationHost.ResolveParameters(CommandCase.DeleteChargeLocation, null);
        Assert.IsFalse(missingId.IsValid);
        StringAssert.Contains(missingId.Reason, "Missing required parameter");

        var withId = AutomationHost.ResolveParameters(
            CommandCase.DeleteChargeLocation, Values(("id", "loc-9")));
        Assert.IsTrue(withId.IsValid);
        Assert.AreEqual("loc-9", withId.Values["id"]);

        var credential = AutomationHost.ResolveParameters(
            CommandCase.Lock, Values(("access_token", "secret")));
        Assert.IsFalse(credential.IsValid);
        StringAssert.Contains(credential.Reason, "Unexpected parameter");
        Assert.IsFalse(credential.Values.ContainsKey("access_token"));

        // A timer's moment is reader input: no invented 07:30 defaults.
        foreach (var timer in new[] { CommandCase.SetClimateTimer, CommandCase.SetGlobalChargeTimer })
        {
            var unresolved = AutomationHost.ResolveParameters(timer, null);
            Assert.IsFalse(unresolved.IsValid, timer.ToString());
            StringAssert.Contains(unresolved.Reason, "Missing required parameter");
            Assert.IsFalse(unresolved.Values.ContainsKey("hour"), timer.ToString());
            Assert.IsFalse(unresolved.Values.ContainsKey("minute"), timer.ToString());
        }

        var outOfRange = AutomationHost.ResolveParameters(
            CommandCase.SetChargeTarget, Values(("percent", "101")));
        Assert.IsFalse(outOfRange.IsValid);
        StringAssert.Contains(outOfRange.Reason, "Invalid value");

        // Credential-like keys are never allowed for any case, and never resolvable.
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            Assert.IsFalse(AutomationParameters.IsAllowedKey(command, "access_token"), command.ToString());
            Assert.IsFalse(AutomationParameters.IsAllowedKey(command, "password"), command.ToString());
            Assert.IsFalse(AutomationHost.ResolveParameters(
                command, Values(("access_token", "secret"))).IsValid, command.ToString());
            Assert.IsFalse(AutomationHost.ResolveParameters(
                command, Values(("password", "secret"))).IsValid, command.ToString());
        }

        // The full command path receives the resolved dictionary, not an empty one.
        var requests = new List<CommandRequest>();
        var host = new AutomationHost(
            (request, verifier, sink, variantSupported, cancellationToken) =>
            {
                requests.Add(request);
                return Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now));
            },
            Vehicle, new Verifier(), new Sink());
        var at = Now.AddSeconds(1);
        var withOverride = new AutomationDispatch(
            "target", CommandCase.SetChargeTarget, at, "rule",
            "target|1", Car, Values(("percent", "80")));
        await host.DispatchAsync(withOverride);
        Assert.AreEqual("80", requests.Single().Parameters["percent"]);

        host.Reset();
        host.Dispatch(new AutomationDispatch(
            "target-default", CommandCase.SetChargeTarget, at.AddSeconds(1), "rule"));
        Assert.AreEqual("50", requests.Last().Parameters["percent"]);

        host.Reset();
        var denied = await host.DispatchAsync(new AutomationDispatch(
            "location", CommandCase.DeleteChargeLocation, at.AddSeconds(2), "rule"));
        Assert.AreEqual(CommandStatus.DeniedParameters, denied.Status);
        StringAssert.Contains(denied.Reason, "Missing required parameter");
        Assert.HasCount(2, requests);
        Assert.IsEmpty(host.Outcomes.Where(outcome => outcome.Sent).ToArray());
    }

    private static AutomationRule Rule(
        string id,
        CommandCase command,
        AutomationTrigger? trigger = null,
        IReadOnlyDictionary<string, string>? parameters = null) =>
        new()
        {
            Id = id,
            Trigger = trigger ?? ScheduleTrigger.Create(12, 0),
            Command = command,
            Parameters = parameters ?? AutomationParameters.Empty
        };

    private static AutomationRule Rule(
        string id,
        AutomationTrigger trigger,
        CommandCase command,
        IReadOnlyDictionary<string, string>? parameters = null) =>
        Rule(id, command, trigger, parameters);

    private static AutomationCapabilitySnapshot Session(
        AutomationTarget target, params (string Capability, CommandCase Command)[] grants)
    {
        var capabilities = new HashSet<string>(grants.Select(grant => grant.Capability), StringComparer.Ordinal);
        return new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = target,
            ObservedAt = Now,
            Capabilities = capabilities,
            GrantedCommands = new HashSet<CommandCase>(grants.Select(grant => grant.Command))
        };
    }

    private static IReadOnlySet<string> Cap(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    private static IReadOnlySet<string> Cap(params (string Capability, CommandCase Command)[] grants) =>
        new HashSet<string>(grants.Select(grant => grant.Capability), StringComparer.Ordinal);

    private static IReadOnlySet<CommandCase> Cap(params CommandCase[] commands) =>
        new HashSet<CommandCase>(commands);

    private static IReadOnlyDictionary<string, string> Values(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, bool> OptIns(params (string Vin, bool Allowed)[] pairs) =>
        pairs.ToDictionary(pair => pair.Vin.ToUpperInvariant(), pair => pair.Allowed, StringComparer.OrdinalIgnoreCase);

    private string NewPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-activation-test-{Guid.NewGuid():N}.sqlite3");
        paths.Add(path);
        return path;
    }

    private static void InsertRaw(string path, string id, CommandCase command, IReadOnlyDictionary<string, string> parameters)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();
        using var insertCommand = connection.CreateCommand();
        insertCommand.CommandText = """
            INSERT INTO automation_rules
                (rule_id, trigger_kind, trigger_payload, command_case, enabled, command_parameters)
            VALUES ($id, 'calendar', '{"lead_minutes":15}', $case, 1, $parameters)
            """;
        insertCommand.Parameters.AddWithValue("$id", id);
        insertCommand.Parameters.AddWithValue("$case", command.ToString());
        insertCommand.Parameters.AddWithValue("$parameters",
            System.Text.Json.JsonSerializer.Serialize(parameters));
        insertCommand.ExecuteNonQuery();
    }

    private sealed class Verifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class Sink : IProviderCommandSink
    {
        public Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope, IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant, CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderDelivery(true, "remote-receipt", null));
    }

    private sealed record CustomTrigger : AutomationTrigger;
}
