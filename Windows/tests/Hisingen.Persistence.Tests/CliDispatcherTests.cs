using Hisingen.Domain;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Verifies that the CLI entry point cannot dispatch a write without explicit authorization,
/// always carries the selected account/VIN scope, and returns stable codes. All fakes are local.
/// </summary>
[TestClass]
public sealed class CliDispatcherTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    [TestMethod]
    public async Task AllThirtyThreeWritesRequireExplicitConfirmation()
    {
        var writes = CliCommandTable.Specs.Where(spec => spec.IsWrite).ToArray();
        Assert.AreEqual(33, writes.Length);
        var dispatcher = Suite(out var verifier, out var transport);

        foreach (var spec in writes)
        {
            Assert.IsTrue(spec.RequiresExplicitAuthorization, spec.Name);
            var result = await dispatcher.DispatchAsync(Invocation(spec.Name, confirm: false));
            Assert.AreEqual(CliDispatchStatus.DeniedConfirmation, result.Status, spec.Name);
            Assert.AreEqual(string.Empty, result.ReceiptId, spec.Name);
        }

        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task AConfirmedWriteIsVerifiedAndSentWithTheSelectedScope()
    {
        var dispatcher = Suite(out var verifier, out var transport);

        var result = await dispatcher.DispatchAsync("lock --confirm");

        Assert.AreEqual(CliDispatchStatus.Delivered, result.Status);
        Assert.IsFalse(string.IsNullOrEmpty(result.ReceiptId));
        Assert.AreEqual(1, verifier.Calls);
        Assert.AreEqual(1, transport.Calls);
        Assert.AreEqual(result.ReceiptId, transport.LastReceipt);
        var sent = transport.LastRequest!.Value;
        Assert.AreEqual(CommandCase.Lock, sent.Case);
        Assert.AreEqual(Vehicle, sent.Scope);
        Assert.AreEqual("remoteCommands", sent.Feature);
        Assert.IsTrue(sent.RequiresConfirmation);
    }

    [TestMethod]
    public async Task HeadlessCliFailsClosedWhenOwnerVerificationIsRequired()
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Vehicle, command.ToString(), true);
        }

        // Security-sensitive commands fail closed headlessly even when biometrics-for-all is off.
        var transport = new Transport(delivered: true);
        var defaultVerifier = new CommandLineOwnerVerifier(requiredForEveryCommand: false);
        var defaultDispatcher = new CliDispatcher(authority, defaultVerifier, transport, Vehicle);

        var unlock = await defaultDispatcher.DispatchAsync("unlock --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedConfirmation, unlock.Status);
        Assert.AreEqual(0, transport.Calls);

        // When biometrics are required for every command, headless CLI fails closed even for Routine.
        var strictVerifier = new CommandLineOwnerVerifier(requiredForEveryCommand: true);
        var strictDispatcher = new CliDispatcher(authority, strictVerifier, transport, Vehicle);
        var lockBlocked = await strictDispatcher.DispatchAsync("lock --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedConfirmation, lockBlocked.Status);
        Assert.AreEqual(0, transport.Calls);
        Assert.IsFalse(await strictVerifier.VerifyAsync(CancellationToken.None));

        // Routine commands succeed headlessly when biometrics-for-all is off.
        var lockOk = await defaultDispatcher.DispatchAsync("lock --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, lockOk.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task ACompletedWriteNotifiesTheHostWithItsReceiptRequest()
    {
        (CommandRequest Request, CommandResult Result)? completed = null;
        var dispatcher = Suite(
            out _, out var transport, commandCompleted: (request, result) => completed = (request, result));

        var result = await dispatcher.DispatchAsync("lock --confirm");

        Assert.AreEqual(CliDispatchStatus.Delivered, result.Status);
        Assert.AreEqual(CommandCase.Lock, completed?.Request.Case);
        Assert.AreEqual(result.ReceiptId, completed?.Result.ReceiptId);
        Assert.AreEqual(CommandStatus.Delivered, completed?.Result.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task AllThirtyThreeConfirmedWritesReachTheAuthority()
    {
        var dispatcher = Suite(out var verifier, out var transport);

        foreach (var spec in CliCommandTable.Specs.Where(spec => spec.IsWrite))
        {
            var result = await dispatcher.DispatchAsync(Invocation(spec.Name));
            Assert.AreEqual(CliDispatchStatus.Delivered, result.Status, spec.Name);
        }

        Assert.AreEqual(33, verifier.Calls);
        Assert.AreEqual(33, transport.Calls);
    }

    [TestMethod]
    public async Task ReadOnlyCommandsDoNotDispatchAWrite()
    {
        var dispatcher = Suite(out var verifier, out var transport);

        foreach (var commandLine in new[]
                 {
                     "help", "list", "list --json", "list --refresh", "status", "refresh", "list --confirm"
                 })
        {
            var result = await dispatcher.DispatchAsync(commandLine);
            Assert.AreEqual(CliDispatchStatus.ReadOnly, result.Status, commandLine);
            Assert.AreEqual(string.Empty, result.ReceiptId, commandLine);
        }

        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task WrongPositionalCountsAreRejectedWithAnExplicitMessage()
    {
        var dispatcher = Suite(out var verifier, out var transport);

        var missing = await dispatcher.DispatchAsync("delete-charge-location --confirm");
        Assert.AreEqual(CliDispatchStatus.Rejected, missing.Status);
        Assert.IsTrue(missing.Message.Contains("needs", StringComparison.Ordinal), missing.Message);

        var extra = await dispatcher.DispatchAsync("set-charge-target 80 extra --confirm");
        Assert.AreEqual(CliDispatchStatus.Rejected, extra.Status);
        Assert.IsTrue(extra.Message.Contains("accepts", StringComparison.Ordinal), extra.Message);

        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task UnknownCommandsAndArgumentsAreRejectedBeforeDispatch()
    {
        var dispatcher = Suite(out var verifier, out var transport);

        var unknown = await dispatcher.DispatchAsync("launch-missiles --confirm");
        Assert.AreEqual(CliDispatchStatus.Rejected, unknown.Status);
        Assert.IsTrue(unknown.Message.Contains("Unknown command", StringComparison.Ordinal), unknown.Message);

        var badArgument = await dispatcher.DispatchAsync("lock --turbo on --confirm");
        Assert.AreEqual(CliDispatchStatus.Rejected, badArgument.Status);
        Assert.IsTrue(badArgument.Message.Contains("Unknown argument", StringComparison.Ordinal), badArgument.Message);

        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ADuplicateSubmissionIsGuardedWhileAWriteIsInFlight()
    {
        var dispatcher = Suite(out var verifier, out var transport);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Gate = release.Task;

        var first = dispatcher.DispatchAsync("lock --confirm");
        await Task.Delay(30);
        var second = await dispatcher.DispatchAsync("lock --confirm");
        release.SetResult(true);
        var firstResult = await first;

        Assert.AreEqual(CliDispatchStatus.Duplicate, second.Status);
        Assert.AreEqual(CliDispatchStatus.Delivered, firstResult.Status);
        Assert.AreEqual(1, verifier.Calls);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task VehicleAndAccountScopeAreEnforced()
    {
        var dispatcher = Suite(out var verifier, out var transport);

        var wrongVin = await dispatcher.DispatchAsync("lock --vin ZZ-999 --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedScope, wrongVin.Status);
        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);

        // Case and spacing differences in the CLI flag still resolve to the selected VIN.
        var matchingVin = await dispatcher.DispatchAsync("lock --vin \" vin-1 \" --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, matchingVin.Status);
        var sent = transport.LastRequest!.Value;
        Assert.AreEqual("VIN-1", sent.Scope.Vin);
        Assert.AreEqual("account-1", sent.Scope.AccountId);

        // A different selected account fails the authority's scope gate before transport.
        var otherAccount = Suite(out _, out var otherTransport, account: "account-2");
        var denied = await otherAccount.DispatchAsync("lock --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedScope, denied.Status);
        Assert.AreEqual(0, otherTransport.Calls);
    }

    [TestMethod]
    public async Task OwnerRefusalAndInvalidParametersFailClosed()
    {
        var refused = Suite(out _, out var refusedTransport, confirmed: false);
        var denial = await refused.DispatchAsync("lock --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedConfirmation, denial.Status);
        Assert.AreEqual(0, refusedTransport.Calls);

        var dispatcher = Suite(out _, out var transport);
        var invalid = await dispatcher.DispatchAsync("set-amp-limit 40 --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedParameters, invalid.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task CliArgumentsAreMappedToAuthorityParameters()
    {
        var dispatcher = Suite(out _, out var transport);

        await dispatcher.DispatchAsync("set-amp-limit 16 --confirm");
        Assert.AreEqual("16", transport.LastRequest!.Value.Parameters["amps"]);

        await dispatcher.DispatchAsync("set-charge-timer --start 07:30 --stop 17:00 --confirm");
        var timer = transport.LastRequest!.Value.Parameters;
        Assert.AreEqual("7", timer["hour"]);
        Assert.AreEqual("30", timer["minute"]);
        Assert.AreEqual("17:00", timer["stop"]);
    }

    [TestMethod]
    public async Task SocIsNormalizedToPercentForChargeTargetCases()
    {
        var dispatcher = Suite(out _, out var transport);
        var spec = CliCommandTable.Find("set-charge-target")!;
        var request = new CliRequest(
            spec,
            new Dictionary<string, string> { ["soc"] = "80", ["vin"] = "VIN-1" },
            new HashSet<string> { "confirm" },
            Array.Empty<string>());

        var result = await dispatcher.DispatchAsync(request);

        Assert.AreEqual(CliDispatchStatus.Delivered, result.Status);
        var parameters = transport.LastRequest!.Value.Parameters;
        Assert.AreEqual("80", parameters["percent"]);
        Assert.IsFalse(parameters.ContainsKey("soc"));

        // Location creation keeps "soc": its authority schema names the input that way.
        var location = await dispatcher.DispatchAsync(
            "create-charge-location Home --amps 16 --soc 80 --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, location.Status);
        var locationParameters = transport.LastRequest!.Value.Parameters;
        Assert.AreEqual("80", locationParameters["soc"]);
        Assert.IsFalse(locationParameters.ContainsKey("percent"));
    }

    private static CliDispatcher Suite(
        out Verifier verifier,
        out Transport transport,
        string account = "account-1",
        string vin = "VIN-1",
        bool confirmed = true,
        bool delivered = true,
        Action<CommandRequest, CommandResult>? commandCompleted = null)
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", account, vin);
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Vehicle, command.ToString(), true);
        }

        verifier = new Verifier(confirmed);
        transport = new Transport(delivered);
        return new CliDispatcher(
            authority, verifier, transport, Vehicle, commandCompleted: commandCompleted);
    }

    private static string Invocation(string name, bool confirm = true)
    {
        var arguments = name switch
        {
            "start-climate" => " --temperature 21",
            "set-charge-target" => " 80",
            "set-amp-limit" => " 16",
            "set-charge-timer" => " --start 07:30 --stop 17:00",
            "set-climate-timer" => " --start 07:30 --weekdays mon,tue",
            "delete-climate-timer" => " timer-1",
            "schedule-ota" => " 10",
            "create-charge-location" => " Home --amps 16 --soc 80",
            "rename-charge-location" => " timer-1 Workshop",
            "set-location-amp-limit" => " loc-1 16",
            "set-location-min-soc" => " loc-1 80",
            "set-location-optimised-charging" => " loc-1 --off",
            "delete-charge-location" => " loc-1",
            "start-engine" => " 15",
            _ => string.Empty
        };

        return name + arguments + (confirm ? " --confirm" : string.Empty);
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

    private sealed class Transport(bool delivered) : ICommandTransport
    {
        public bool Delivered { get; set; } = delivered;
        public int Calls { get; private set; }
        public CommandRequest? LastRequest { get; private set; }
        public string? LastReceipt { get; private set; }
        public Task<bool>? Gate { get; set; }

        public async Task<bool> SendAsync(
            CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            LastReceipt = receiptId;
            if (Gate is not null)
            {
                await Gate.WaitAsync(cancellationToken);
            }

            return Delivered;
        }
    }
}
