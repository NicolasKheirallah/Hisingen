using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Run now is a forced dispatch, not an evaluation that quietly claims the schedule ran. These
/// vectors cover the trigger bypass and each gate that can still refuse it.
/// </summary>
[TestClass]
public sealed class AutomationRunNowTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    [TestMethod]
    public async Task RunNowIgnoresTheScheduleAndDoesNotCloseTheScheduledDay()
    {
        var sent = new List<CommandCase>();
        var host = new AutomationHost((command, scope) =>
        {
            sent.Add(command);
            return Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now));
        }, Vehicle);
        var rule = new AutomationRule
        {
            Id = "evening",
            Trigger = ScheduleTrigger.Create(23, 0),
            Command = CommandCase.Lock
        };
        var context = AuthorizedContext();

        var result = await host.RunNowAsync(rule, context, Now);

        Assert.IsTrue(result.Sent, result.Reason);
        CollectionAssert.AreEqual(new[] { CommandCase.Lock }, sent);
        Assert.IsNull(rule.LastFiredDay, "A manual run must not consume the scheduled day.");
        Assert.AreEqual("run now", host.Outcomes.Single().Dispatch.Reason);
        StringAssert.StartsWith(host.Outcomes.Single().OccurrenceKey, "run-now|");

        // The real schedule still fires later that day, through a separate occurrence.
        var due = AutomationEngine.Evaluate(
            [rule], context, new DateTimeOffset(2026, 6, 1, 23, 1, 0, TimeSpan.Zero));
        Assert.HasCount(1, due);
        Assert.AreEqual("schedule 23:00", due[0].Reason);
    }

    [TestMethod]
    public async Task RunNowSurfacesMissingCapabilityInsteadOfBlamesTheTrigger()
    {
        var host = new AutomationHost((command, scope) =>
            Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now)), Vehicle);
        var rule = new AutomationRule
        {
            Id = "lock",
            Trigger = ScheduleTrigger.Create(23, 0),
            Command = CommandCase.Lock
        };
        var context = AuthorizedContext() with
        {
            Capabilities = Cap("CloseWindows")
        };

        var result = await host.RunNowAsync(rule, context, Now);

        Assert.IsFalse(result.Sent);
        Assert.AreEqual(AutomationRuleBlock.MissingCapability, result.Readiness.Block);
        StringAssert.Contains(result.Reason, "does not report");
        Assert.IsEmpty(host.Outcomes);
    }

    [TestMethod]
    public async Task RunNowSurfacesAMissingWriteGrant()
    {
        var host = new AutomationHost((command, scope) =>
            Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now)), Vehicle);
        var rule = new AutomationRule
        {
            Id = "lock",
            Trigger = ScheduleTrigger.Create(23, 0),
            Command = CommandCase.Lock
        };
        var context = AuthorizedContext() with { GrantedCommands = new HashSet<CommandCase>() };

        var result = await host.RunNowAsync(rule, context, Now);

        Assert.IsFalse(result.Sent);
        Assert.AreEqual(AutomationRuleBlock.MissingGrant, result.Readiness.Block);
        StringAssert.Contains(result.Reason, "write grant");
        Assert.IsEmpty(host.Outcomes);
    }

    [TestMethod]
    public async Task RunNowStillNeedsTheOneTimeConfirmationWhenOwnerVerificationIsAlwaysOn()
    {
        var host = new AutomationHost((command, scope) =>
            Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now)), Vehicle);
        var rule = new AutomationRule
        {
            Id = "lock",
            Trigger = ScheduleTrigger.Create(23, 0),
            Command = CommandCase.Lock
        };
        var context = AuthorizedContext() with { OwnerVerificationRequiredForEveryCommand = true };

        var refused = await host.RunNowAsync(rule, context, Now);
        Assert.IsFalse(refused.Sent);
        Assert.AreEqual(AutomationRuleBlock.OwnerConfirmationRequired, refused.Readiness.Block);

        var confirmed = rule with { ConfirmedByOwner = true };
        var allowed = await host.RunNowAsync(confirmed, context, Now);
        Assert.IsTrue(allowed.Sent, allowed.Reason);
    }

    [TestMethod]
    public async Task RunNowRefusesARuleThatTargetsANonSelectedCar()
    {
        var host = new AutomationHost((command, scope) =>
            Task.FromResult(new CommandResult(CommandStatus.Delivered, "receipt", Now)), Vehicle);
        var rule = new AutomationRule
        {
            Id = "other-car",
            Trigger = ScheduleTrigger.Create(23, 0),
            Command = CommandCase.Lock,
            Target = AutomationTarget.Create("volvo", "account-1", "VIN-2")
        };
        var session = new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = AutomationTarget.Create(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin),
            ObservedAt = Now,
            Capabilities = Cap("Lock"),
            GrantedCommands = Cap(CommandCase.Lock)
        };

        var result = await host.RunNowAsync(
            rule, AutomationContext.ForSession(session), Now);

        Assert.IsFalse(result.Sent);
        Assert.AreEqual(AutomationRuleBlock.TargetNotSelected, result.Readiness.Block);
        StringAssert.Contains(result.Reason, "select this rule's vehicle");
        Assert.IsEmpty(host.Outcomes);
    }

    [TestMethod]
    public void ReadinessNamesTheMissingCapabilityGrantAndSelection()
    {
        var target = AutomationTarget.Create(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        var rule = new AutomationRule
        {
            Id = "lock",
            Trigger = ScheduleTrigger.Create(23, 0),
            Command = CommandCase.Lock
        };
        AutomationRuleReadiness Read(AutomationCapabilitySnapshot session, AutomationRule candidate) =>
            AutomationEngine.Readiness(candidate, AutomationContext.ForSession(session));

        var missingCapability = new AutomationCapabilitySnapshot
        {
            Authorized = true,
            ActiveTarget = target,
            ObservedAt = Now,
            Capabilities = Cap("CloseWindows"),
            GrantedCommands = Cap(CommandCase.Lock)
        };
        Assert.AreEqual(AutomationRuleBlock.MissingCapability, Read(missingCapability, rule).Block);

        var missingGrant = missingCapability with { Capabilities = Cap("Lock") };
        missingGrant = missingGrant with { GrantedCommands = new HashSet<CommandCase>() };
        Assert.AreEqual(AutomationRuleBlock.MissingGrant, Read(missingGrant, rule).Block);

        var otherTarget = rule with
        {
            Target = AutomationTarget.Create(Vehicle.Provider, Vehicle.AccountId, "VIN-2")
        };
        Assert.AreEqual(AutomationRuleBlock.TargetNotSelected, Read(missingGrant, otherTarget).Block);

        var noSelection = missingGrant with { ActiveTarget = AutomationTarget.Empty };
        Assert.AreEqual(AutomationRuleBlock.NoSelectedVehicle, Read(noSelection, rule).Block);
    }

    private static AutomationContext AuthorizedContext() => new()
    {
        Authorized = true,
        Capabilities = Cap(Enum.GetNames<CommandCase>()),
        GrantedCommands = Cap(Enum.GetValues<CommandCase>())
    };

    private static IReadOnlySet<string> Cap(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    private static IReadOnlySet<CommandCase> Cap(params CommandCase[] commands) =>
        new HashSet<CommandCase>(commands);
}
