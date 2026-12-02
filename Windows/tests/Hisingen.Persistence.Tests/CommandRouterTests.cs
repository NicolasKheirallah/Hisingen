using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandRouterTests
{
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AllThirtyThreeCasesMapToACapabilityAndGrant()
    {
        Assert.AreEqual(33, ProviderCommandCatalog.Count);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var binding = ProviderCommandCatalog.Binding(command);
            Assert.IsNotNull(binding, command.ToString());
            Assert.IsFalse(string.IsNullOrEmpty(binding!.Value.Capability), command.ToString());
            Assert.AreEqual(CredentialGrant.Write, binding.Value.Grant,
                $"{command} is a vehicle write and must require the write grant");
        }
    }

    [TestMethod]
    public async Task AWriteRequiresAWriteGrantNotAReadGrant()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Read), "read-token");
        var router = Router(credentials, out var sink);
        var result = await router.DispatchAsync(Request(CommandCase.Lock), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.DeniedCapability, result.Status);
        Assert.AreEqual(0, sink.Calls);

        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "write-token");
        result = await router.DispatchAsync(Request(CommandCase.Lock), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(CredentialGrant.Write, sink.LastGrant);
    }

    [TestMethod]
    public void MissingGrantExplainsWhyCapabilitiesAreUnavailable()
    {
        var credentials = new InMemoryCredentialStore();
        var authority = new CommandAuthority(() => Now);
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        var router = new CommandRouter(authority, credentials, () => Now);

        var missing = router.Describe(Request(CommandCase.Lock));
        Assert.IsFalse(missing.GrantAvailable);
        Assert.AreEqual(CommandStatus.DeniedCapability, missing.BlockingStatus);
        StringAssert.Contains(missing.Reason!, "grant is required");

        credentials.Write(new CredentialScope(Vehicle.Provider, Vehicle.AccountId, CredentialGrant.Write), "fixture");
        var unsupported = router.Describe(Request(CommandCase.Lock));
        Assert.IsTrue(unsupported.GrantAvailable);
        Assert.AreEqual(CommandStatus.DeniedCapability, unsupported.BlockingStatus);
        Assert.AreNotEqual(missing.Reason, unsupported.Reason);
    }

    [TestMethod]
    public async Task UnsupportedVariantsAndProviderRefusalsAreNotObserved()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "token");
        var router = Router(credentials, out var sink);
        var request = Request(CommandCase.Lock);

        var unsupported = await router.DispatchAsync(request, new Verifier(true), sink, _ => false);
        Assert.AreEqual(CommandStatus.DeniedCapability, unsupported.Status);
        Assert.AreEqual(0, sink.Calls);

        sink.Accepted = false;
        var refused = await router.DispatchAsync(request, new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.TransportFailed, refused.Status);
        Assert.AreEqual(CommandStatus.TransportFailed, router.ConfirmObserved("anything", Now));
    }

    [TestMethod]
    public async Task ObservationRequiresADeliveredReceiptAndIsOneTime()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "token");
        var router = Router(credentials, out var sink);
        var delivered = await router.DispatchAsync(Request(CommandCase.Lock), new Verifier(true), sink);

        Assert.AreEqual(CommandStatus.TransportFailed, router.ConfirmObserved(delivered.ReceiptId, Now.AddMinutes(-1)));
        Assert.AreEqual(CommandStatus.Observed, router.ConfirmObserved(delivered.ReceiptId, Now));
        Assert.AreEqual(CommandStatus.Observed, router.ConfirmObserved(delivered.ReceiptId, Now.AddMinutes(1)));
    }

    [TestMethod]
    public async Task ACancelledProviderSendDoesNotLeaveAReceipt()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "token");
        var router = Router(credentials, out var sink);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = await router.DispatchAsync(Request(CommandCase.Unlock), new Verifier(true), sink,
            cancellationToken: cancellation.Token);
        Assert.AreEqual(CommandStatus.Cancelled, result.Status);
        Assert.AreEqual(0, sink.Calls);
    }

    private static CommandRouter Router(InMemoryCredentialStore credentials, out Sink sink)
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Vehicle, command.ToString(), true);
        }

        sink = new Sink();
        return new CommandRouter(authority, credentials, () => Now);
    }

    private static CommandRequest Request(CommandCase command) =>
        new(command, Vehicle, new Dictionary<string, string>(), "remoteCommands", command.ToString(), true);

    private sealed class Verifier : IOwnerVerifier
    {
        private readonly bool result;
        public Verifier(bool result) => this.result = result;
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class Sink : IProviderCommandSink
    {
        public bool Accepted { get; set; } = true;
        public int Calls { get; private set; }
        public CredentialGrant? LastGrant { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, "volvo", StringComparison.OrdinalIgnoreCase)
            && command is CommandCase.Lock or CommandCase.Unlock;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope, IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant, CancellationToken cancellationToken)
        {
            Calls++;
            LastGrant = grant;
            return Task.FromResult(new ProviderDelivery(Accepted, "remote-receipt", null));
        }
    }
}
