using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Regression coverage for the library seams behind the newly wired Windows command, CLI,
/// automation and notification entry points. The WinUI adapters themselves (CliEntryPoint,
/// ProviderCommandSink, ProviderCommandTransport, WindowsHelloOwnerVerifier and
/// NativeNotificationPublisher) live in Hisingen.App and cannot be referenced from this net10.0
/// project. Each test below exercises the library decision that adapter delegates to, with local
/// fakes, an injected clock, and no process, network, OS prompt or notification manager.
/// </summary>
[TestClass]
public sealed class CommandEntryPointTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    // ---------------------------------------------------------------- CLI dispatcher

    [TestMethod]
    public async Task ReadOnlyCommandsReturnWithoutVerifyingOrSending()
    {
        var dispatcher = Dispatcher(out var verifier, out var transport);

        foreach (var commandLine in new[] { "help", "list", "status", "refresh" })
        {
            var result = await dispatcher.DispatchAsync(commandLine);
            Assert.AreEqual(CliDispatchStatus.ReadOnly, result.Status, commandLine);
            Assert.AreEqual(string.Empty, result.ReceiptId, commandLine);
        }

        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ConfirmedWriteWithOptInCapabilityAndScopeIsDeliveredOnce()
    {
        var dispatcher = Dispatcher(out var verifier, out var transport);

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
    public async Task AuthorityRefusalsAreReturnedWithoutAnyTransportSend()
    {
        var cases = new[]
        {
            (Name: "remote commands off", OptIn: false, Capability: true, Account: "account-1",
                Expected: CliDispatchStatus.DeniedOptIn),
            (Name: "command not allowed", OptIn: true, Capability: false, Account: "account-1",
                Expected: CliDispatchStatus.DeniedCapability),
            (Name: "selected vehicle changed", OptIn: true, Capability: true, Account: "account-2",
                Expected: CliDispatchStatus.DeniedScope)
        };

        foreach (var item in cases)
        {
            var dispatcher = Dispatcher(out var verifier, out var transport,
                optIn: item.OptIn, capability: item.Capability, authorityAccount: item.Account);

            var result = await dispatcher.DispatchAsync("lock --confirm");

            Assert.AreEqual(item.Expected, result.Status, item.Name);
            Assert.AreEqual(string.Empty, result.ReceiptId, item.Name);
            Assert.AreEqual(0, verifier.Calls, item.Name);
            Assert.AreEqual(0, transport.Calls, item.Name);
        }
    }

    [TestMethod]
    public async Task ADeclinedOwnerCheckNeverReachesTransport()
    {
        var dispatcher = Dispatcher(out var verifier, out var transport, approved: false);

        var result = await dispatcher.DispatchAsync("lock --confirm");

        Assert.AreEqual(CliDispatchStatus.DeniedConfirmation, result.Status);
        Assert.AreEqual(string.Empty, result.ReceiptId);
        Assert.AreEqual(1, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ATransportRefusalIsNotReportedAsDelivered()
    {
        var dispatcher = Dispatcher(out _, out var transport, accepted: false);

        var result = await dispatcher.DispatchAsync("lock --confirm");

        Assert.AreEqual(CliDispatchStatus.TransportFailed, result.Status);
        Assert.AreEqual(string.Empty, result.ReceiptId);
        Assert.AreEqual(1, transport.Calls);
    }

    // ------------------------------------------------------------- command router

    [TestMethod]
    public async Task RefusingProviderSinkYieldsNoDeliveryAndNoReceipt()
    {
        // A refused dispatch returns no receipt id; the router owns no receipt store and a host may
        // only file a receipt on delivery, so there is nothing to persist here.
        var router = Router(out var sink);

        var result = await router.DispatchAsync(
            Request(CommandCase.Lock), new ApprovingVerifier(), sink);

        Assert.AreEqual(CommandStatus.TransportFailed, result.Status);
        Assert.AreEqual(string.Empty, result.ReceiptId);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(CommandCase.Lock, sink.LastCommand);
        Assert.AreEqual(CredentialGrant.Write, sink.LastGrant);
    }

    [TestMethod]
    public async Task AcceptingProviderSinkAndAuthorityDeliverOneReceipt()
    {
        var router = Router(out var sink);
        sink.Accepted = true;
        var request = Request(CommandCase.Lock);
        var binding = ProviderCommandCatalog.Binding(CommandCase.Lock);

        var result = await router.DispatchAsync(request, new ApprovingVerifier(), sink);

        Assert.AreEqual(33, ProviderCommandCatalog.Count);
        Assert.IsNotNull(binding);
        Assert.AreEqual(binding!.Value.Capability, request.Capability);
        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.IsFalse(string.IsNullOrEmpty(result.ReceiptId));
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(CommandCase.Lock, sink.LastCommand);
        Assert.AreEqual(CredentialGrant.Write, sink.LastGrant);
    }

    [TestMethod]
    public async Task DeliveryStaysPendingUntilAnExplicitObservationIsConfirmed()
    {
        var path = NewReceiptPath();
        try
        {
            var receipts = new CommandReceiptStore(path, () => Now);
            var router = Router(out var sink);
            sink.Accepted = true;
            var delivered = await router.DispatchAsync(
                Request(CommandCase.Lock), new ApprovingVerifier(), sink);

            Assert.AreEqual(CommandStatus.Delivered, delivered.Status);
            Assert.IsTrue(receipts.Save(Vehicle, delivered, CommandCase.Lock));
            Assert.AreEqual(CommandReceiptStatus.Pending, receipts.Read(delivered.ReceiptId)!.State);

            // Delivery never implies observation: the stamp must be supplied by the caller, must
            // be fresh and must not predate the send.
            Assert.AreEqual(CommandStatus.TransportFailed,
                router.ConfirmObserved(delivered.ReceiptId, Now.AddSeconds(-1)));
            Assert.AreEqual(CommandStatus.TransportFailed,
                router.ConfirmObserved(delivered.ReceiptId, Now, fresh: false));
            Assert.AreEqual(CommandStatus.Observed, router.ConfirmObserved(delivered.ReceiptId, Now));

            Assert.IsTrue(receipts.ConfirmObserved(delivered.ReceiptId, Now));
            Assert.AreEqual(CommandReceiptStatus.Confirmed, receipts.Read(delivered.ReceiptId)!.State);
            Assert.AreEqual<DateTimeOffset?>(Now, receipts.Read(delivered.ReceiptId)!.ObservedAt);
        }
        finally
        {
            DeleteReceiptFiles(path);
        }
    }

    // ------------------------------------------------------------- automation host

    [TestMethod]
    public void AuthorizedRoutineClaimsOccurrenceBeforeTheSingleProviderSend()
    {
        var ledger = new InMemoryAutomationOccurrenceLedger();
        var host = Host(out var sink, ledger);
        sink.Accepted = true;

        var routine = new Routine
        {
            Name = "leave",
            Steps = [new RoutineStep(CommandCase.StartClimate, true)]
        };
        var dispatch = new AutomationDispatch("leave", CommandCase.StartClimate, Now, "routine step 1");
        var key = AutomationHost.OccurrenceKey(dispatch);
        var claimedAtSend = false;
        sink.OnSend = () => claimedAtSend = ledger.Contains(key);

        var report = host.RunRoutine(routine, Now);

        Assert.AreEqual(RoutineOutcome.Completed, report.Outcome);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(CommandCase.StartClimate, sink.Commands[0]);
        Assert.HasCount(1, report.SentSteps);
        Assert.IsTrue(claimedAtSend);
        Assert.IsTrue(ledger.Contains(key));
        Assert.HasCount(1, host.Outcomes);
        Assert.AreEqual(CommandStatus.Delivered, host.Outcomes[0].Status);
        Assert.IsTrue(host.Outcomes[0].Sent);
        Assert.AreEqual(key, host.Outcomes[0].OccurrenceKey);
    }

    [TestMethod]
    public void ProviderRefusalStopsLaterRoutineSteps()
    {
        var host = Host(out var sink);
        sink.Accepted = true;
        sink.Refuse = command => command == CommandCase.StopClimate;

        var routine = new Routine
        {
            Name = "leave",
            Steps =
            [
                new RoutineStep(CommandCase.StartClimate, true),
                new RoutineStep(CommandCase.StopClimate, true),
                new RoutineStep(CommandCase.Lock, true)
            ]
        };

        host.RunRoutine(routine, Now);

        // The third step was handed to the host but never reached a provider sink.
        CollectionAssert.AreEqual(
            new[] { CommandCase.StartClimate, CommandCase.StopClimate }, sink.Commands.ToArray());
        Assert.IsTrue(host.IsStopped);
        Assert.HasCount(3, host.Outcomes);
        Assert.IsTrue(host.Outcomes[0].Sent);
        Assert.AreEqual(CommandStatus.TransportFailed, host.Outcomes[1].Status);
        Assert.IsFalse(host.Outcomes[1].Sent);
        Assert.AreEqual(CommandStatus.Cancelled, host.Outcomes[2].Status);
        Assert.IsTrue(host.Outcomes[2].Suppressed);
    }

    [TestMethod]
    public void UnauthorizedContextDispatchesNothing()
    {
        var host = Host(out var sink);
        sink.Accepted = true;
        var rule = new AutomationRule
        {
            Id = "morning",
            Trigger = ScheduleTrigger.Create(9, 0),
            Command = CommandCase.Lock
        };
        var context = new AutomationContext
        {
            Authorized = false,
            Capabilities = new HashSet<string>(new[] { "Lock" }, StringComparer.Ordinal),
            GrantedCommands = new HashSet<CommandCase> { CommandCase.Lock }
        };

        var report = host.Evaluate(new AutomationHostEvaluation([rule], context, Now));

        Assert.IsEmpty(report.Due);
        Assert.IsEmpty(report.Outcomes);
        Assert.AreEqual(0, sink.Calls);
        Assert.IsFalse(host.IsStopped);
        Assert.IsNull(rule.LastFiredDay);
    }

    // --------------------------------------------------------- notification policy

    private const string DetailedBody =
        "Car YV123456789 at 57.7089, 11.9746 (latitude=57.7089 longitude=11.9746). "
        + "Address: 12 Vasagatan Street. Session token eyJhbGciOiJIUzI1NiJ9abcdefghij.";

    private static readonly DateTimeOffset Quiet = new(2026, 9, 1, 23, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void PrivateDetailsAreRedactedBeforeABannerMayPost()
    {
        var draft = new NotificationDraft(
            NotificationKind.ChargingStarted, "Charging started near home", DetailedBody,
            IsUrgent: false, "YV123456789");
        var intent = new PublishIntent(draft, string.Empty, Confirmed: false);

        var decision = new NotificationPublishPolicy().Evaluate(intent, new NotificationPolicy(), Now);

        Assert.AreEqual(ActivationStatus.Allowed, decision.Status);
        Assert.IsTrue(decision.ShouldPost);
        Assert.AreEqual(draft.Title, decision.Title);
        // Private details replace the whole body with the generic sentence, not a masked copy.
        Assert.AreEqual(new NotificationPolicy().PrivateDetailsBody, decision.Body);
        Assert.IsFalse(decision.Body.Contains("YV123456789", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("57.7089", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("11.9746", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("Vasagatan", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("eyJhbGciOiJIUzI1NiJ9abcdefghij", StringComparison.Ordinal));
        Assert.IsFalse(decision.Body.Contains("****6789", StringComparison.Ordinal));

        // Opting into detailed copy keeps the vehicle label but never a location or a token.
        var detailed = new NotificationPublishPolicy().Evaluate(
            intent, new NotificationPolicy { PrivateDetails = false }, Now);
        Assert.AreEqual(ActivationStatus.Allowed, detailed.Status);
        Assert.IsTrue(detailed.Body.Contains("YV123456789", StringComparison.Ordinal));
        Assert.IsFalse(detailed.Body.Contains("57.7089", StringComparison.Ordinal));
        Assert.IsFalse(detailed.Body.Contains("eyJhbGciOiJIUzI1NiJ9abcdefghij", StringComparison.Ordinal));
    }

    [TestMethod]
    public void QuietHoursDeferARoutineDraftWithoutSpendingTheDailyClaim()
    {
        var policy = new NotificationPublishPolicy();
        var settings = new NotificationPolicy { QuietHours = true };
        var draft = new NotificationDraft(
            NotificationKind.ChargingStarted, "Charging started", "Charging near home",
            IsUrgent: false, "VIN-1");
        var intent = new PublishIntent(draft, string.Empty, Confirmed: false);

        var deferred = policy.Evaluate(intent, settings, Quiet);

        Assert.AreEqual(ActivationStatus.Deferred, deferred.Status);
        Assert.IsFalse(deferred.ShouldPost);
        Assert.IsNull(deferred.Activation);
        Assert.AreEqual(ActivationStatus.Allowed, policy.Evaluate(intent, settings, Now).Status);
    }

    [TestMethod]
    public void AnUrgentDraftBypassesQuietHours()
    {
        var draft = new NotificationDraft(
            NotificationKind.VehicleWarning, "Vehicle warning", "Check the car",
            IsUrgent: true, "VIN-2");
        var policy = new NotificationPublishPolicy();

        var decision = policy.Evaluate(
            new PublishIntent(draft, string.Empty, Confirmed: false),
            new NotificationPolicy { QuietHours = true }, Quiet);

        Assert.AreEqual(ActivationStatus.Allowed, decision.Status);
        Assert.IsTrue(decision.ShouldPost);
        Assert.AreEqual(NotificationKind.VehicleWarning, decision.Kind);
        Assert.IsNotNull(decision.Activation);
        Assert.AreEqual(draft.VehicleId, decision.Activation!.Value.VehicleId);
    }

    // ------------------------------------------------------------------- fixtures

    private static CliDispatcher Dispatcher(
        out OwnerVerifier verifier,
        out CommandTransport transport,
        bool approved = true,
        bool accepted = true,
        bool optIn = true,
        bool capability = true,
        string authorityAccount = "account-1")
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", authorityAccount, "VIN-1");
        authority.SetOptIn("remoteCommands", optIn);
        authority.SetCapability(Vehicle, CommandCase.Lock.ToString(), capability);

        verifier = new OwnerVerifier(approved);
        transport = new CommandTransport(accepted);
        return new CliDispatcher(authority, verifier, transport, Vehicle);
    }

    private static CommandRouter Router(out RecordingSink sink)
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Vehicle, command.ToString(), true);
        }

        sink = new RecordingSink { Accepted = false };
        return new CommandRouter(authority, WriteGrant(), () => Now);
    }

    private static AutomationHost Host(out RecordingSink sink, IAutomationOccurrenceLedger? ledger = null)
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Vehicle, command.ToString(), true);
        }

        // The production host passes CommandRouter.DispatchAsync itself, so delivery here is
        // still gated by the same authority, write grant and provider acceptance.
        var router = new CommandRouter(authority, WriteGrant(), () => Now);
        sink = new RecordingSink { Accepted = false };
        return new AutomationHost(
            router.DispatchAsync, Vehicle, new ApprovingVerifier(), sink,
            occurrences: ledger, now: () => Now);
    }

    private static CommandRequest Request(CommandCase command) =>
        new(command, Vehicle, new Dictionary<string, string>(), "remoteCommands",
            ProviderCommandCatalog.Binding(command)?.Capability ?? command.ToString(), true);

    private static InMemoryCredentialStore WriteGrant()
    {
        var credentials = new InMemoryCredentialStore();
        // A fully authorized account holds both slots. Volvo climate rides the read grant;
        // restricted commands still need the command write grant.
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Read), "fixture-read-token");
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "fixture-token");
        return credentials;
    }

    private static string NewReceiptPath() =>
        Path.Combine(Path.GetTempPath(), $"hisingen-command-entry-{Guid.NewGuid():N}.sqlite3");

    private static void DeleteReceiptFiles(string path)
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            File.Delete(path + suffix);
        }
    }

    private sealed class OwnerVerifier(bool approved) : IOwnerVerifier
    {
        public int Calls { get; private set; }

        public Task<bool> VerifyAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(approved);
        }
    }

    private sealed class CommandTransport(bool accepted) : ICommandTransport
    {
        public int Calls { get; private set; }
        public bool Accepted { get; set; } = accepted;
        public CommandRequest? LastRequest { get; private set; }
        public string? LastReceipt { get; private set; }

        public Task<bool> SendAsync(
            CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            LastReceipt = receiptId;
            return Task.FromResult(Accepted);
        }
    }

    private sealed class ApprovingVerifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class RecordingSink : IProviderCommandSink
    {
        public bool Accepted { get; set; } = true;
        public Func<CommandCase, bool>? Refuse { get; set; }
        public Action? OnSend { get; set; }
        public List<CommandCase> Commands { get; } = [];
        public int Calls => Commands.Count;
        public CommandCase LastCommand => Commands[^1];
        public CredentialGrant? LastGrant { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, "volvo", StringComparison.OrdinalIgnoreCase)
            && command is CommandCase.Lock or CommandCase.StartClimate or CommandCase.StopClimate;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Commands.Add(command);
            LastGrant = grant;
            OnSend?.Invoke();
            var accepted = Accepted && Refuse?.Invoke(command) != true;
            return Task.FromResult(accepted
                ? new ProviderDelivery(true, "remote-receipt", null)
                : new ProviderDelivery(false, null, "provider refused"));
        }
    }
}
