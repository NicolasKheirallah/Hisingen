using Hisingen.Domain;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Regression coverage for the command and automation parity bugs BUG-03, BUG-04, BUG-34 and BUG-35.
/// Every collaborator is a local fake; no test opens a socket or a provider.
/// </summary>
[TestClass]
public sealed class CmdBugFixTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 1, 7, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    // ---------------------------------------------------------------- BUG-04

    [TestMethod]
    public async Task CliCarriesTimerAndLocationIdsToTheAuthority()
    {
        var dispatcher = Suite(out _, out var transport);

        var deleted = await dispatcher.DispatchAsync("delete-climate-timer timer-1 --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, deleted.Status);
        Assert.AreEqual("timer-1", transport.LastRequest!.Value.Parameters["id"]);

        var renamed = await dispatcher.DispatchAsync("rename-charge-location loc-1 Workshop --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, renamed.Status);
        Assert.AreEqual("loc-1", transport.LastRequest!.Value.Parameters["id"]);
        Assert.AreEqual("Workshop", transport.LastRequest!.Value.Parameters["alias"]);

        var amps = await dispatcher.DispatchAsync("set-location-amp-limit loc-1 16 --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, amps.Status);
        Assert.AreEqual("loc-1", transport.LastRequest!.Value.Parameters["id"]);
        Assert.AreEqual("16", transport.LastRequest!.Value.Parameters["amps"]);

        var soc = await dispatcher.DispatchAsync("set-location-min-soc loc-1 80 --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, soc.Status);
        Assert.AreEqual("loc-1", transport.LastRequest!.Value.Parameters["id"]);
        Assert.AreEqual("80", transport.LastRequest!.Value.Parameters["percent"]);
    }

    [TestMethod]
    public async Task CliCarriesOnOffSwitchesAsExplicitValues()
    {
        var dispatcher = Suite(out _, out var transport);

        Assert.AreEqual(CliDispatchStatus.Delivered,
            (await dispatcher.DispatchAsync("set-location-optimised-charging loc-1 --off --confirm")).Status);
        Assert.AreEqual("false", transport.LastRequest!.Value.Parameters["enabled"]);

        Assert.AreEqual(CliDispatchStatus.Delivered,
            (await dispatcher.DispatchAsync("set-location-optimised-charging loc-1 --confirm")).Status);
        Assert.AreEqual("true", transport.LastRequest!.Value.Parameters["enabled"]);

        Assert.AreEqual(CliDispatchStatus.Delivered,
            (await dispatcher.DispatchAsync(
                "set-climate-timer --start 07:30 --weekdays mon,tue --inactive --confirm")).Status);
        var timer = transport.LastRequest!.Value.Parameters;
        Assert.AreEqual("false", timer["active"]);
        Assert.AreEqual("7", timer["hour"]);
        Assert.AreEqual("30", timer["minute"]);
    }

    [TestMethod]
    public async Task AMissingLocationOrTimerIdIsRejectedBeforeAnyWrite()
    {
        var authority = Ready(out var transport);
        var verifier = new Verifier(true);

        Assert.AreEqual(CommandStatus.DeniedParameters, (await authority.ExecuteAsync(
            Request(CommandCase.DeleteClimateTimer), verifier, transport)).Status);
        Assert.AreEqual(CommandStatus.DeniedParameters, (await authority.ExecuteAsync(
            Request(CommandCase.DeleteChargeLocation, Params("alias", "x")), verifier, transport)).Status);
        Assert.AreEqual(CommandStatus.DeniedParameters, (await authority.ExecuteAsync(
            Request(CommandCase.UpdateChargeLocationAlias, Params("alias", "Work")), verifier, transport)).Status);
        Assert.AreEqual(CommandStatus.DeniedParameters, (await authority.ExecuteAsync(
            Request(CommandCase.SetChargeLocationOptimisedCharging, Params("enabled", "false")),
            verifier, transport)).Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task AMissingOnOffSwitchIsRejectedBeforeAnyWrite()
    {
        var authority = Ready(out var transport);
        var verifier = new Verifier(true);

        Assert.AreEqual(CommandStatus.DeniedParameters, (await authority.ExecuteAsync(
            Request(CommandCase.SetChargeLocationOptimisedCharging, Params("id", "loc-1")),
            verifier, transport)).Status);
        Assert.AreEqual(CommandStatus.DeniedParameters, (await authority.ExecuteAsync(
            Request(CommandCase.SetChargeLocationOptimisedCharging, Params("id", "loc-1", "enabled", "maybe")),
            verifier, transport)).Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task CliRejectsAnIdCommandWithoutItsIdentifier()
    {
        var dispatcher = Suite(out _, out var transport);

        var result = await dispatcher.DispatchAsync("delete-climate-timer --confirm");

        Assert.AreEqual(CliDispatchStatus.Rejected, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    // ---------------------------------------------------------------- BUG-03

    [TestMethod]
    public void RoutineStepIsNotSentWithoutTheUnattendedOptIn()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "leave",
            Steps = [new RoutineStep(CommandCase.Lock, true)]
        };
        var context = new AutomationContext
        {
            Authorized = false,
            Capabilities = Cap("Lock"),
            GrantedCommands = Grants(CommandCase.Lock)
        };

        var report = routine.Run(sink, Now, context);

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(0, report.StoppedAtIndex);
        Assert.AreEqual(0, sink.Dispatches.Count);
    }

    [TestMethod]
    public void RoutineStepWithoutItsCapabilityIsNotSent()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "leave",
            Steps = [new RoutineStep(CommandCase.Lock, true)]
        };

        var report = routine.Run(sink, Now, new AutomationContext
        {
            Authorized = true,
            GrantedCommands = Grants(CommandCase.Lock)
        });

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(0, sink.Dispatches.Count);
    }

    [TestMethod]
    public void SecuritySensitiveRoutineStepIsRefusedEvenWhenFlaggedAndOptedIn()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "night",
            Steps =
            [
                new RoutineStep(CommandCase.StartClimate, true),
                new RoutineStep(CommandCase.Unlock, true),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap("StartClimate", "Unlock", "Lock"),
            GrantedCommands = Grants(CommandCase.StartClimate, CommandCase.Unlock, CommandCase.Lock)
        };

        var report = routine.Run(sink, Now, context);

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(1, report.StoppedAtIndex);
        CollectionAssert.AreEqual(new[] { CommandCase.StartClimate }, report.SentSteps.ToArray());
        Assert.AreEqual(1, sink.Dispatches.Count);
    }

    [TestMethod]
    public void SecuritySensitiveRoutineStepIsRefusedOnTheLegacyPathToo()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "legacy",
            Steps = [new RoutineStep(CommandCase.HonkHorn, true)]
        };

        var report = routine.Run(sink, Now);

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(0, sink.Dispatches.Count);
    }

    [TestMethod]
    public void RoutineIsRefusedWhenEveryCommandNeedsOwnerVerification()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "leave",
            Steps = [new RoutineStep(CommandCase.StartClimate, true)]
        };
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap("StartClimate"),
            GrantedCommands = Grants(CommandCase.StartClimate),
            OwnerVerificationRequiredForEveryCommand = true,
        };

        var report = routine.Run(sink, Now, context);

        Assert.AreEqual(RoutineOutcome.Stopped, report.Outcome);
        Assert.AreEqual(0, sink.Dispatches.Count);
    }

    [TestMethod]
    public void OptedInRoutineWithCapabilitiesRunsEveryStep()
    {
        var sink = new FakeSink();
        var routine = new Routine
        {
            Name = "leave",
            Steps =
            [
                new RoutineStep(CommandCase.StartClimate, true),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };
        var context = new AutomationContext
        {
            Authorized = true,
            Capabilities = Cap("StartClimate", "Lock"),
            GrantedCommands = Grants(CommandCase.StartClimate, CommandCase.Lock)
        };

        var report = routine.Run(sink, Now, context);

        Assert.AreEqual(RoutineOutcome.Completed, report.Outcome);
        Assert.AreEqual(2, sink.Dispatches.Count);
    }

    // ---------------------------------------------------------------- BUG-35

    [TestMethod]
    public void AScheduledFireIsNotRepeatedAfterARelaunch()
    {
        // One durable ledger shared by two host instances models a process restart: the second
        // host has no in-memory memory of the first, but the claimed occurrence is still on disk.
        var ledger = new InMemoryAutomationOccurrenceLedger();
        var sends = 0;

        var first = Host(ledger, () => sends++);
        var firstReport = first.Evaluate([Morning()], Context(), Now.AddSeconds(5));
        Assert.HasCount(1, firstReport.Due);
        Assert.IsTrue(first.Outcomes.Single().Sent);

        var relaunched = Host(ledger, () => sends++);
        var secondReport = relaunched.Evaluate([Morning()], Context(), Now.AddSeconds(40));

        Assert.HasCount(1, secondReport.Due);
        Assert.IsTrue(relaunched.Outcomes.Single().Suppressed);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(first.Outcomes.Single().OccurrenceKey, relaunched.Outcomes.Single().OccurrenceKey);
    }

    [TestMethod]
    public void TheNextDayIsANewOccurrence()
    {
        var ledger = new InMemoryAutomationOccurrenceLedger();
        var sends = 0;
        var host = Host(ledger, () => sends++);

        host.Evaluate([Morning()], Context(), Now.AddSeconds(5));
        host.Evaluate([Morning()], Context(), Now.AddDays(1).AddSeconds(5));

        Assert.AreEqual(2, sends);
    }

    [TestMethod]
    public void EngineDispatchKeyDoesNotDependOnTheEvaluationInstant()
    {
        var early = AutomationEngine.Evaluate([Morning()], Context(), Now.AddSeconds(5));
        var late = AutomationEngine.Evaluate([Morning()], Context(), Now.AddSeconds(40));

        Assert.HasCount(1, early);
        Assert.HasCount(1, late);
        Assert.AreEqual(early[0].OccurrenceKey, late[0].OccurrenceKey);
        Assert.IsFalse(string.IsNullOrEmpty(early[0].OccurrenceKey));
    }

    // ---------------------------------------------------------------- BUG-34

    [TestMethod]
    public async Task ATimeoutAfterTheTransportWasEnteredIsAnUnknownOutcome()
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now, TimeSpan.FromMilliseconds(30));
        Authorize(authority);
        var transport = new Transport { Delay = TimeSpan.FromSeconds(5) };

        var result = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);

        Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
        Assert.AreEqual(1, transport.Calls);
        Assert.IsFalse(string.IsNullOrEmpty(result.ReceiptId));
    }

    [TestMethod]
    public async Task AnUnknownOutcomeIsNotBlindlyResentAndCanStillBeObserved()
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now, TimeSpan.FromMilliseconds(30));
        Authorize(authority);
        var transport = new Transport { Delay = TimeSpan.FromSeconds(5) };
        var unknown = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);

        var resendTransport = new Transport();
        var resend = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), resendTransport);

        Assert.AreEqual(CommandStatus.DeniedCooldown, resend.Status);
        Assert.IsTrue(resend.RetryAfter is { } wait && wait > TimeSpan.Zero);
        Assert.AreEqual(0, resendTransport.Calls);
        Assert.AreEqual(CommandStatus.UnknownOutcome, unknown.Status);
        Assert.AreEqual(CommandStatus.Observed, authority.ConfirmObserved(unknown.ReceiptId));
    }

    [TestMethod]
    public async Task AnUnknownOutcomeIsNotOfferedAsUndo()
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now, TimeSpan.FromMilliseconds(30));
        Authorize(authority);
        var unknown = await authority.ExecuteAsync(
            Request(CommandCase.Lock), new Verifier(true), new Transport { Delay = TimeSpan.FromSeconds(5) });

        var undo = await authority.UndoAsync(unknown.ReceiptId, new Verifier(true), new Transport());

        Assert.AreEqual(CommandStatus.DeniedParameters, undo.Status);
    }

    [TestMethod]
    public async Task UndoIsAvailableJustBeforeThirtySecondsAndExpiresAtThirty()
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now);
        Authorize(authority);
        var transport = new Transport();
        var delivered = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.Delivered, delivered.Status);

        clock.Now = Now.AddSeconds(29);
        var undone = await authority.UndoAsync(delivered.ReceiptId, new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.Delivered, undone.Status);
        Assert.AreEqual(2, transport.Calls);
    }

    [TestMethod]
    public async Task UndoExpiresOnceThirtySecondsHavePassed()
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now);
        Authorize(authority);
        var transport = new Transport();
        var delivered = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);

        clock.Now = Now.AddSeconds(30);
        var undo = await authority.UndoAsync(delivered.ReceiptId, new Verifier(true), transport);

        Assert.AreEqual(CommandStatus.UndoExpired, undo.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    // ---------------------------------------------------------------- helpers

    private static IReadOnlySet<string> Cap(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    private static IReadOnlySet<CommandCase> Grants(params CommandCase[] commands) =>
        new HashSet<CommandCase>(commands);

    private static AutomationContext Context() => new()
    {
        Authorized = true,
        Capabilities = Cap("Lock"),
        GrantedCommands = Grants(CommandCase.Lock)
    };

    private static AutomationRule Morning() => new()
    {
        Id = "morning",
        Trigger = ScheduleTrigger.Create(7, 0),
        Command = CommandCase.Lock,
    };

    private static AutomationHost Host(IAutomationOccurrenceLedger ledger, Action onSend) =>
        new((command, scope) =>
        {
            onSend();
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, Guid.NewGuid().ToString("N"), Now));
        }, Vehicle, ledger);

    private static IReadOnlyDictionary<string, string> Params(params string[] pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < pairs.Length; index += 2)
        {
            values[pairs[index]] = pairs[index + 1];
        }

        return values;
    }

    private static CommandRequest Request(CommandCase command, IReadOnlyDictionary<string, string>? parameters = null) =>
        new(command, Vehicle, parameters ?? new Dictionary<string, string>(), "remoteCommands",
            command.ToString(), RequiresConfirmation: CommandRisk.RequiresConfirmation(command));

    private static void Authorize(CommandAuthority authority)
    {
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Vehicle, command.ToString(), true);
        }
    }

    private static CommandAuthority Ready(out Transport transport)
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now);
        Authorize(authority);
        transport = new Transport();
        return authority;
    }

    private static CliDispatcher Suite(out Verifier verifier, out Transport transport)
    {
        var clock = new Clock();
        var authority = new CommandAuthority(() => clock.Now);
        Authorize(authority);
        verifier = new Verifier(true);
        transport = new Transport();
        return new CliDispatcher(authority, verifier, transport, Vehicle);
    }

    private sealed class Clock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 8, 1, 7, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeSink : IAutomationSink
    {
        public List<AutomationDispatch> Dispatches { get; } = [];

        public void Dispatch(AutomationDispatch dispatch) => Dispatches.Add(dispatch);
    }

    private sealed class Verifier(bool confirmed) : IOwnerVerifier
    {
        public int Calls { get; private set; }

        public Task<bool> VerifyAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(confirmed);
        }
    }

    private sealed class Transport : ICommandTransport
    {
        public TimeSpan Delay { get; set; }
        public int Calls { get; private set; }
        public CommandRequest? LastRequest { get; private set; }

        public async Task<bool> SendAsync(CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return true;
        }
    }
}
