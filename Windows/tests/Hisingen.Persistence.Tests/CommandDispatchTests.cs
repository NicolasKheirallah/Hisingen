using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic coverage for the shared decision layer behind the Windows command sink, receipt
/// lifecycle, CLI read verbs and owner-verification fallback. Everything is local: no vendor call,
/// no process, no Windows Hello prompt and no real credential or token is used.
/// </summary>
[TestClass]
public sealed class CommandDispatchTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private static readonly TripHistoryScope OtherAccount = new("volvo", "account-2", "VIN-1");
    private static readonly TripHistoryScope OtherVin = new("volvo", "account-1", "VIN-2");
    private static readonly IReadOnlyDictionary<string, string> NoParameters =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private string receiptPath = null!;

    [TestInitialize]
    public void SetUp() =>
        receiptPath = Path.Combine(Path.GetTempPath(), $"hisingen-dispatch-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            File.Delete(receiptPath + suffix);
        }
    }

    [TestMethod]
    public void AllThirtyThreeCasesAreMappedValidatedAndFailClosed()
    {
        var cases = Enum.GetValues<CommandCase>();
        Assert.AreEqual(33, cases.Length);
        Assert.AreEqual(33, ProviderCommandPolicy.Operations.Count);
        Assert.AreEqual(33, cases.Distinct().Count(command =>
            ProviderCommandPolicy.Operations.TryGetValue(command, out var operation)
            && !string.IsNullOrWhiteSpace(operation)));

        foreach (var command in cases)
        {
            var plan = ProviderCommandPolicy.Plan(command, Vehicle, NoParameters, CredentialGrant.Write);
            Assert.IsTrue(plan.HasValue, command.ToString());
            Assert.IsTrue(plan!.Value.Known, command.ToString());
            Assert.AreEqual(ProviderCommandRefusal.None,
                ProviderCommandPolicy.Validate(command, CommandParameters.DefaultsFor(command)),
                command.ToString());
        }

        Assert.IsNull(ProviderCommandPolicy.Plan((CommandCase)999, Vehicle, NoParameters, CredentialGrant.Write));

        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.SetChargeTarget, Values(("percent", "101"))));
        Assert.AreEqual(ProviderCommandRefusal.None,
            ProviderCommandPolicy.Validate(CommandCase.SetChargeTarget, Values(("percent", "80"))));
        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.SetAmpLimit, Values(("amps", "5"))));
        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.StartEngine, Values(("minutes", "0"))));
        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.DeleteChargeLocation, NoParameters));
        Assert.AreEqual(ProviderCommandRefusal.InvalidParameters,
            ProviderCommandPolicy.Validate(CommandCase.SetClimateTimer,
                Values(("hour", "25"), ("minute", "0"))));

        // Every missing gate is a refusal; a read-only grant never becomes a write grant.
        Assert.AreEqual(ProviderCommandRefusal.MissingAccount,
            ProviderCommandPolicy.Admit(Vehicle, CommandCase.Lock, CredentialGrant.Write, null, null, null));
        Assert.AreEqual(ProviderCommandRefusal.MissingWriteGrant,
            ProviderCommandPolicy.Admit(Vehicle, CommandCase.Lock, CredentialGrant.Write, Yes, null, null));
        Assert.AreEqual(ProviderCommandRefusal.MissingCapability,
            ProviderCommandPolicy.Admit(Vehicle, CommandCase.Lock, CredentialGrant.Write, Yes, WriteOnly, null));
        Assert.AreEqual(ProviderCommandRefusal.MissingWriteGrant,
            ProviderCommandPolicy.Admit(Vehicle, CommandCase.Lock, CredentialGrant.Read, Yes, WriteOnly, Yes));
        Assert.AreEqual(ProviderCommandRefusal.None,
            ProviderCommandPolicy.Admit(Vehicle, CommandCase.Lock, CredentialGrant.Write, Yes, WriteOnly, Yes));
    }

    [TestMethod]
    public void AnAcceptedFlagWithoutARemoteReceiptIsNotADelivery()
    {
        Assert.IsFalse(ProviderCommandPolicy.DeliveryAccepted(new ProviderDelivery(true, null, null)));
        Assert.IsFalse(ProviderCommandPolicy.DeliveryAccepted(new ProviderDelivery(true, "  ", null)));
        Assert.IsFalse(ProviderCommandPolicy.DeliveryAccepted(new ProviderDelivery(false, "remote", "refused")));
        Assert.IsTrue(ProviderCommandPolicy.DeliveryAccepted(new ProviderDelivery(true, "remote-1", null)));

        Assert.IsTrue(ProviderCommandPolicy.Error(ProviderCommandRefusal.MissingTransport)
            .Contains("transport", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(ProviderCommandPolicy.Error(ProviderCommandRefusal.MissingWriteGrant)
            .Contains("grant", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task WrongProviderAndRefusalCodesFailClosed()
    {
        Assert.AreEqual("wrong_provider",
            ProviderCommandPolicy.Error(ProviderCommandRefusal.WrongProvider));
        Assert.AreEqual("transport_failed",
            ProviderCommandPolicy.Error(ProviderCommandRefusal.TransportFailed));
        Assert.AreEqual("transport_cancelled",
            ProviderCommandPolicy.Error(ProviderCommandRefusal.Cancelled));
        Assert.AreEqual("unsupported_command",
            ProviderCommandPolicy.Error(ProviderCommandRefusal.UnknownCase));
        Assert.AreEqual("no_remote_receipt",
            ProviderCommandPolicy.Error(ProviderCommandRefusal.NoRemoteReceipt));

        // The Volvo sink refuses a Polestar-scoped write before any transport delegate runs.
        var wrong = await new VolvoCommandSink().SendAsync(
            CommandCase.Lock, new TripHistoryScope("polestar", "account-1", "VIN-1"),
            NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(wrong.Accepted);
        Assert.IsNull(wrong.RemoteReceipt);
        Assert.AreEqual("wrong_provider", wrong.Error);

        var calls = 0;
        var volvoOnly = new ProviderCommandSinkPolicy(
            (scope, _) => string.Equals(scope.Provider, "volvo", StringComparison.OrdinalIgnoreCase),
            WriteOnly, Yes,
            (_, _) =>
            {
                calls++;
                return Task.FromResult(new ProviderDelivery(true, "remote", null));
            }, () => Epoch);
        var other = await ProviderCommandExecutor.ExecuteAsync(
            volvoOnly, CommandCase.Lock,
            new TripHistoryScope("polestar", "account-1", "VIN-1"),
            NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(other.Accepted);
        Assert.IsNull(other.RemoteReceipt);
        Assert.AreEqual("no_account", other.Delivery.Error);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task SinkAttemptsRefuseWithoutFabricatingADelivery()
    {
        var noPolicy = await ProviderCommandExecutor.ExecuteAsync(
            null, CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(string.IsNullOrWhiteSpace(noPolicy.AttemptId));
        Assert.IsFalse(noPolicy.Accepted);
        Assert.IsNull(noPolicy.RemoteReceipt);
        Assert.AreEqual("no_account", noPolicy.Delivery.Error);

        var calls = 0;
        string? lastOperation = null;
        var open = new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes, (plan, _) =>
        {
            calls++;
            lastOperation = plan.Operation;
            return Task.FromResult(new ProviderDelivery(true, "remote-1", null));
        }, () => Epoch);
        var withoutTransport = new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes, null, () => Epoch);

        var noTransport = await ProviderCommandExecutor.ExecuteAsync(
            withoutTransport, CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.AreEqual("command_transport_unavailable", noTransport.Delivery.Error);
        Assert.IsFalse(noTransport.Accepted);
        Assert.IsNull(noTransport.RemoteReceipt);

        var invalid = await ProviderCommandExecutor.ExecuteAsync(
            open, CommandCase.SetAmpLimit, Vehicle, Values(("amps", "3")),
            CredentialGrant.Write, CancellationToken.None);
        Assert.AreEqual("invalid_parameters", invalid.Delivery.Error);
        Assert.AreEqual(0, calls);

        var noReceipt = await ProviderCommandExecutor.ExecuteAsync(
            new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes,
                (_, _) => Task.FromResult(new ProviderDelivery(true, null, null)), () => Epoch),
            CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(noReceipt.Accepted);
        Assert.IsNull(noReceipt.RemoteReceipt);
        Assert.AreEqual("no_remote_receipt", noReceipt.Delivery.Error);

        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var attempt = await ProviderCommandExecutor.ExecuteAsync(
                open, command, Vehicle, CommandParameters.DefaultsFor(command),
                CredentialGrant.Write, CancellationToken.None);
            Assert.IsTrue(attempt.Accepted, command.ToString());
            Assert.AreEqual("remote-1", attempt.RemoteReceipt, command.ToString());
        }

        Assert.AreEqual(33, calls);
        Assert.IsFalse(string.IsNullOrWhiteSpace(lastOperation));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            ProviderCommandExecutor.ExecuteAsync(
                open, CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Write, cancelled.Token));
    }

    [TestMethod]
    public async Task ProviderDispatchAcceptsHalfDegreeAndSeatOnlyClimateParameters()
    {
        var calls = 0;
        var sink = new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes, (plan, _) =>
        {
            calls++;
            Assert.AreEqual(CommandCase.StartClimate, plan.Case);
            return Task.FromResult(new ProviderDelivery(true, $"remote-{calls}", null));
        }, () => Epoch);

        var halfDegree = await ProviderCommandExecutor.ExecuteAsync(
            sink, CommandCase.StartClimate, Vehicle, Values(("temperature", "21.5")),
            CredentialGrant.Write, CancellationToken.None);
        var seatOnly = await ProviderCommandExecutor.ExecuteAsync(
            sink, CommandCase.StartClimate, Vehicle,
            Values(("frontLeftSeat", "2"), ("steeringWheel", "1")),
            CredentialGrant.Write, CancellationToken.None);

        Assert.IsTrue(halfDegree.Accepted);
        Assert.IsTrue(seatOnly.Accepted);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task ExecutorReportsTransportFailureCancellationAndUnknownCase()
    {
        var failed = await ProviderCommandExecutor.ExecuteAsync(
            new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes,
                (_, _) => Task.FromResult(new ProviderDelivery(false, "remote-receipt", "remote-rejected")),
                () => Epoch),
            CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(failed.Accepted);
        Assert.IsNull(failed.RemoteReceipt);
        Assert.AreEqual("transport_failed", failed.Delivery.Error);

        var cancelled = await ProviderCommandExecutor.ExecuteAsync(
            new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes,
                (_, _) => Task.FromException<ProviderDelivery>(new OperationCanceledException()),
                () => Epoch),
            CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(cancelled.Accepted);
        Assert.IsNull(cancelled.RemoteReceipt);
        Assert.AreEqual("transport_cancelled", cancelled.Delivery.Error);

        var unknown = await ProviderCommandExecutor.ExecuteAsync(
            new ProviderCommandSinkPolicy(Yes, WriteOnly, Yes,
                (_, _) => Task.FromResult(new ProviderDelivery(true, "remote", null)),
                () => Epoch),
            (CommandCase)999, Vehicle, NoParameters, CredentialGrant.Write, CancellationToken.None);
        Assert.IsFalse(unknown.Accepted);
        Assert.IsNull(unknown.RemoteReceipt);
        Assert.IsFalse(string.IsNullOrWhiteSpace(unknown.AttemptId));
        Assert.AreEqual("unsupported_command", unknown.Delivery.Error);
    }

    [TestMethod]
    public async Task LegacyUnsupportedEndsAsCommandTransportUnavailable()
    {
        // Mirrors the App sink's default gates and its legacy Volvo path. The shipped sink has no
        // command endpoint, so every case must end in the code the quick controls already expect.
        var volvo = new VolvoCommandSink();
        var policy = new ProviderCommandSinkPolicy(
            (scope, _) => !string.IsNullOrWhiteSpace(scope.AccountId),
            (_, grant) => grant == CredentialGrant.Write,
            (_, command) => ProviderCommandCatalog.Binding(command) is not null,
            (plan, token) => volvo.SendAsync(plan.Case, plan.Scope, plan.Parameters, plan.Grant, token),
            () => Epoch);

        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var attempt = await ProviderCommandExecutor.ExecuteAsync(
                policy, command, Vehicle, CommandParameters.DefaultsFor(command),
                CredentialGrant.Write, CancellationToken.None);
            Assert.IsFalse(attempt.Accepted, command.ToString());
            Assert.IsNull(attempt.RemoteReceipt, command.ToString());
            Assert.AreEqual("command_transport_unavailable", attempt.Delivery.Error, command.ToString());
        }

        var readOnly = await ProviderCommandExecutor.ExecuteAsync(
            policy, CommandCase.Lock, Vehicle, NoParameters, CredentialGrant.Read, CancellationToken.None);
        Assert.AreEqual("no_write_grant", readOnly.Delivery.Error);
    }

    [TestMethod]
    public void ReceiptLifecycleFilesConfirmsAndRejectsReplay()
    {
        var store = new CommandReceiptStore(receiptPath, () => Epoch);
        var lifecycle = new CommandReceiptLifecycle(store, () => Epoch);
        var result = new CommandResult(CommandStatus.Delivered, "receipt-1", Epoch);

        var filed = lifecycle.File(Vehicle, result, CommandCase.Lock);
        Assert.AreEqual(ReceiptOutcome.Filed, filed.Outcome);
        Assert.IsTrue(filed.Changed);
        Assert.AreEqual(CommandReceiptStatus.Pending, filed.Receipt!.State);
        Assert.HasCount(1, lifecycle.Pending(Vehicle));

        // Delivery is not observation: the stamp has to be supplied and be inside the window.
        Assert.AreEqual(ReceiptOutcome.OutOfWindow,
            lifecycle.Observe(Vehicle, "receipt-1", Epoch.AddSeconds(-1)).Outcome);
        var confirmed = lifecycle.Observe(Vehicle, "receipt-1", Epoch.AddSeconds(10));
        Assert.AreEqual(ReceiptOutcome.Confirmed, confirmed.Outcome);
        Assert.IsTrue(confirmed.Changed);
        Assert.AreEqual(CommandReceiptStatus.Confirmed, confirmed.Receipt!.State);
        Assert.AreEqual<DateTimeOffset?>(Epoch.AddSeconds(10), confirmed.Receipt!.ObservedAt);

        Assert.AreEqual(ReceiptOutcome.Replayed,
            lifecycle.Observe(Vehicle, "receipt-1", Epoch.AddSeconds(20)).Outcome);
        Assert.IsFalse(store.ConfirmObserved("receipt-1", Epoch.AddSeconds(30)));
        Assert.IsEmpty(lifecycle.Pending(Vehicle));

        // A failed or receipt-less send files nothing.
        Assert.AreEqual(ReceiptOutcome.NotDelivered, lifecycle.File(Vehicle,
            new CommandResult(CommandStatus.TransportFailed, string.Empty, Epoch), CommandCase.Lock).Outcome);
    }

    [TestMethod]
    public void ReFilingADeliveredReceiptNeverDowngradesIt()
    {
        var store = new CommandReceiptStore(receiptPath, () => Epoch);
        var lifecycle = new CommandReceiptLifecycle(store, () => Epoch);
        var delivered = new CommandResult(CommandStatus.Delivered, "r", Epoch);

        Assert.AreEqual(ReceiptOutcome.Filed, lifecycle.File(Vehicle, delivered, CommandCase.Lock).Outcome);
        var again = lifecycle.File(Vehicle, delivered, CommandCase.Lock);
        Assert.AreEqual(ReceiptOutcome.AlreadyFiled, again.Outcome);
        Assert.IsFalse(again.Changed);
        Assert.AreEqual(CommandReceiptStatus.Pending, store.Read("r")!.State);

        Assert.IsTrue(store.ConfirmObserved("r", Epoch.AddSeconds(5)));
        var confirmed = lifecycle.File(Vehicle, delivered, CommandCase.Lock);
        Assert.AreEqual(ReceiptOutcome.AlreadyFiled, confirmed.Outcome);
        Assert.IsFalse(confirmed.Changed);
        Assert.AreEqual(CommandReceiptStatus.Confirmed, store.Read("r")!.State);
    }

    [TestMethod]
    public void ObservationUndoAndScopeWindowsAreBounded()
    {
        var clock = Epoch;
        var store = new CommandReceiptStore(receiptPath, () => clock);
        var lifecycle = new CommandReceiptLifecycle(store, () => clock);
        lifecycle.File(Vehicle, new CommandResult(CommandStatus.Delivered, "r", Epoch), CommandCase.Lock);
        lifecycle.File(Vehicle, new CommandResult(CommandStatus.Delivered, "w", Epoch.AddSeconds(10)),
            CommandCase.CloseWindows);

        Assert.IsTrue(lifecycle.CanUndo(Vehicle, "r"));
        clock = Epoch.AddSeconds(30);
        Assert.IsFalse(lifecycle.CanUndo(Vehicle, "r"));
        Assert.IsTrue(lifecycle.CanUndo(Vehicle, "w"));

        clock = Epoch.AddMinutes(5);
        Assert.AreEqual(1, lifecycle.ExpireStale());
        Assert.AreEqual(ReceiptOutcome.OutOfWindow, lifecycle.Observe(Vehicle, "r", clock).Outcome);
        Assert.AreEqual(CommandReceiptStatus.Expired, store.Read("r")!.State);

        lifecycle.File(Vehicle, new CommandResult(CommandStatus.Delivered, "scoped", Epoch), CommandCase.Lock);
        Assert.AreEqual(ReceiptOutcome.WrongScope,
            lifecycle.Observe(OtherAccount, "scoped", Epoch.AddSeconds(1)).Outcome);
        Assert.AreEqual(ReceiptOutcome.WrongScope,
            lifecycle.Observe(OtherVin, "scoped", Epoch.AddSeconds(1)).Outcome);
        Assert.AreEqual(ReceiptOutcome.Unknown,
            lifecycle.Observe(Vehicle, "missing", Epoch.AddSeconds(1)).Outcome);
        Assert.AreEqual(CommandReceiptStatus.Pending, store.Read("scoped")!.State);
    }

    [TestMethod]
    public async Task CliReadOnlyAnswersFromHostStateWithoutASelectedCar()
    {
        var verifier = new CountingVerifier();
        var transport = new CountingTransport();
        var dispatcher = new CliDispatcher(new CommandAuthority(), verifier, transport, null,
            new CliHostState([VehicleReport()], null, null));

        var list = await dispatcher.DispatchAsync("vehicles/list");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, list.Status);
        Assert.HasCount(1, list.Vehicles!);
        Assert.IsTrue(list.Message.Contains("Volvo", StringComparison.Ordinal));
        Assert.IsTrue(list.Message.Contains("Model", StringComparison.Ordinal));

        var alias = await dispatcher.DispatchAsync("list");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, alias.Status);
        Assert.AreEqual(list.Message, alias.Message);

        var status = await dispatcher.DispatchAsync("status");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, status.Status);
        Assert.IsTrue(status.Message.Contains("1 vehicle(s)", StringComparison.Ordinal));
        Assert.IsFalse(status.Message.Contains("VIN-1", StringComparison.Ordinal));

        var help = await dispatcher.DispatchAsync("help");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, help.Status);
        Assert.IsTrue(help.Message.Contains("Usage:", StringComparison.Ordinal));
        Assert.IsTrue(help.Message.Contains("set-amp-limit", StringComparison.Ordinal));

        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);

        var write = await dispatcher.DispatchAsync("lock --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedScope, write.Status);
        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task CliRefreshUsesTheHostDelegateAndNeverTouchesTheCommandPath()
    {
        var verifier = new CountingVerifier();
        var transport = new CountingTransport();
        var refreshes = 0;
        var dispatcher = new CliDispatcher(new CommandAuthority(), verifier, transport, null,
            new CliHostState(
                [VehicleReport()],
                null,
                _ =>
                {
                    refreshes++;
                    return Task.FromResult(new CliHostRefresh(
                        [VehicleReport("VIN-1", "Refreshed model")], "live"));
                }));

        var list = await dispatcher.DispatchAsync("list --refresh");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, list.Status);
        Assert.AreEqual(1, refreshes);
        Assert.IsTrue(list.Message.Contains("Refreshed model", StringComparison.Ordinal));

        var refresh = await dispatcher.DispatchAsync("refresh");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, refresh.Status);
        Assert.AreEqual(2, refreshes);
        Assert.IsTrue(refresh.Message.Contains("refreshed", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public void OwnerVerificationNeverTreatsAnUnavailableDeviceAsVerified()
    {
        var unavailable = OwnerVerificationPolicy.FromAvailability(false, "device-not-present");
        Assert.AreEqual(OwnerVerificationState.Unavailable, unavailable.State);
        Assert.IsFalse(unavailable.Success);
        Assert.IsTrue(unavailable.Message.Contains("unavailable", StringComparison.OrdinalIgnoreCase));

        // Availability alone is not verification; only a true challenge answer succeeds.
        var available = OwnerVerificationPolicy.FromAvailability(true, "available");
        Assert.IsFalse(available.Success);
        Assert.IsTrue(OwnerVerificationPolicy.FromChallenge(true, false).Success);
        Assert.IsFalse(OwnerVerificationPolicy.FromChallenge(true, true).Success);
        Assert.IsFalse(OwnerVerificationPolicy.FromChallenge(false, false).Success);
        Assert.AreEqual(OwnerVerificationState.Error, OwnerVerificationPolicy.Failed("probe-failed").State);
        Assert.IsFalse(OwnerVerificationPolicy.Failed("probe-failed").Success);
    }

    private static CliVehicleReport VehicleReport(string vin = "VIN-1", string name = "Model") =>
        new(vin, name, "Volvo", false, "cached");

    private static IReadOnlyDictionary<string, string> Values(params (string Key, string Value)[] pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            values[key] = value;
        }

        return values;
    }

    private static bool Yes(TripHistoryScope scope, CommandCase command) => true;

    private static bool WriteOnly(TripHistoryScope scope, CredentialGrant grant) =>
        grant == CredentialGrant.Write;

    private sealed class CountingVerifier : IOwnerVerifier
    {
        public int Calls { get; private set; }

        public Task<bool> VerifyAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }

    private sealed class CountingTransport : ICommandTransport
    {
        public int Calls { get; private set; }

        public Task<bool> SendAsync(
            CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }
}
