using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandRouterTests
{
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private static readonly TripHistoryScope PolestarVehicle = new("polestar", "account-1", "VIN-1");
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);

    // The macOS RemoteCommand matrix, written out rather than derived from the provider, so a
    // drift in either direction fails this test.
    private static readonly HashSet<CommandCase> PolestarInvocationCases =
    [
        CommandCase.StartClimate, CommandCase.StopClimate, CommandCase.StartPreCleaning,
        CommandCase.StopPreCleaning, CommandCase.Lock, CommandCase.Unlock, CommandCase.UnlockTrunk,
        CommandCase.OpenTailgate, CommandCase.CloseTailgate, CommandCase.OpenWindows,
        CommandCase.CloseWindows, CommandCase.FlashLights, CommandCase.HonkAndFlash,
        CommandCase.HonkHorn
    ];

    private static readonly HashSet<CommandCase> VolvoReadCases =
        [CommandCase.StartClimate, CommandCase.StopClimate];

    [TestMethod]
    public void AllThirtyThreeCasesMapToACapabilityAndGrant()
    {
        Assert.AreEqual(33, ProviderCommandCatalog.Count);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var binding = ProviderCommandCatalog.Binding(command);
            Assert.IsNotNull(binding, command.ToString());
            Assert.IsFalse(string.IsNullOrEmpty(binding!.Value.Capability), command.ToString());
            // The no-provider view stays conservative: an unknown provider always needs a write.
            Assert.AreEqual(CredentialGrant.Write, binding.Value.Grant,
                $"{command} must keep the write grant when the provider is unknown");
        }
    }

    [TestMethod]
    public void ProviderGrantsMatchTheMacCommandMatrix()
    {
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var fallback = ProviderCommandCatalog.Binding(command)!.Value;
            var polestar = ProviderCommandCatalog.Binding(PolestarProvider.ProviderName, command);
            var volvo = ProviderCommandCatalog.Binding(VolvoCommandSink.ProviderName, command);
            var unknown = ProviderCommandCatalog.Binding("another-provider", command);

            Assert.IsNotNull(polestar, command.ToString());
            Assert.IsNotNull(volvo, command.ToString());
            Assert.IsNotNull(unknown, command.ToString());
            Assert.AreEqual(
                PolestarInvocationCases.Contains(command)
                    ? CredentialGrant.Write
                    : CredentialGrant.Read,
                polestar!.Value.Grant, $"Polestar {command}");
            // The client's token requirement must stay in sync with the catalogued matrix.
            Assert.AreEqual(PolestarInvocationCases.Contains(command),
                PolestarCommandClient.NeedsCommandToken(command), $"Polestar token {command}");
            Assert.AreEqual(
                VolvoReadCases.Contains(command)
                    ? CredentialGrant.Read
                    : CredentialGrant.Write,
                volvo!.Value.Grant, $"Volvo {command}");
            Assert.AreEqual(CredentialGrant.Write, unknown!.Value.Grant, $"Unknown {command}");
            Assert.AreEqual(fallback.Capability, polestar.Value.Capability, command.ToString());
            Assert.AreEqual(fallback.HasReversal, polestar.Value.HasReversal, command.ToString());
        }
    }

    [TestMethod]
    public async Task AReadSlotAdmitsPolestarChargingTimersAndOtaButNotInvocation()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(
            new CredentialScope(PolestarVehicle.Provider, PolestarVehicle.AccountId, CredentialGrant.Read),
            "read-token");
        var authority = Authority(PolestarVehicle,
            CommandCase.SetChargeTarget, CommandCase.SetGlobalChargeTimer,
            CommandCase.InstallOtaNow, CommandCase.Lock);
        var router = new CommandRouter(authority, credentials, () => Now);
        var sink = new GrantSink(PolestarVehicle.Provider,
            CommandCase.SetChargeTarget, CommandCase.SetGlobalChargeTimer,
            CommandCase.InstallOtaNow, CommandCase.Lock);

        foreach (var command in new[]
                 {
                     CommandCase.SetChargeTarget, CommandCase.SetGlobalChargeTimer,
                     CommandCase.InstallOtaNow
                 })
        {
            var result = await router.DispatchAsync(
                Request(command, PolestarVehicle), new Verifier(true), sink);
            Assert.AreEqual(CommandStatus.Delivered, result.Status, command.ToString());
        }

        Assert.AreEqual(3, sink.Calls);
        Assert.IsTrue(sink.Grants.All(grant => grant == CredentialGrant.Read),
            "Charging, timer and OTA sends must carry the read grant");
        var described = router.Describe(Request(CommandCase.InstallOtaNow, PolestarVehicle));
        Assert.AreEqual(CredentialGrant.Read, described.RequiredGrant);
        Assert.IsTrue(described.GrantAvailable);
        Assert.IsFalse(described.Blocked);
        var all = router.DescribeAll();
        var chargeTarget = all.Single(item => item.Case == CommandCase.SetChargeTarget);
        Assert.AreEqual(CredentialGrant.Read, chargeTarget.RequiredGrant);
        Assert.IsTrue(chargeTarget.GrantAvailable);
        Assert.AreEqual(CredentialGrant.Write, all.Single(item => item.Case == CommandCase.Lock).RequiredGrant);

        var denied = await router.DispatchAsync(
            Request(CommandCase.Lock, PolestarVehicle), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.DeniedCapability, denied.Status);
        Assert.AreEqual(3, sink.Calls);
        var lockBinding = router.Describe(Request(CommandCase.Lock, PolestarVehicle));
        Assert.AreEqual(CredentialGrant.Write, lockBinding.RequiredGrant);
        Assert.IsFalse(lockBinding.GrantAvailable);

        // The command-client authorization is still what admits an invocation.
        credentials.Write(
            new CredentialScope(PolestarVehicle.Provider, PolestarVehicle.AccountId, CredentialGrant.Write),
            "write-token");
        var delivered = await router.DispatchAsync(
            Request(CommandCase.Lock, PolestarVehicle), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.Delivered, delivered.Status);
        Assert.AreEqual(CredentialGrant.Write, sink.Grants[^1]);
    }

    [TestMethod]
    public async Task VolvoClimateUsesTheReadGrantWhileLocksStillNeedWrite()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope(Vehicle.Provider, Vehicle.AccountId, CredentialGrant.Read),
            "read-token");
        var authority = Authority(Vehicle, CommandCase.StartClimate, CommandCase.Lock);
        var router = new CommandRouter(authority, credentials, () => Now);
        var sink = new GrantSink(Vehicle.Provider, CommandCase.StartClimate, CommandCase.Lock);
        var climateBinding = router.Describe(Request(CommandCase.StartClimate, Vehicle));
        Assert.AreEqual(CredentialGrant.Read, climateBinding.RequiredGrant);
        Assert.IsTrue(climateBinding.GrantAvailable);
        Assert.IsFalse(climateBinding.Blocked);

        var climate = await router.DispatchAsync(
            Request(CommandCase.StartClimate, Vehicle), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.Delivered, climate.Status);
        Assert.AreEqual(CredentialGrant.Read, sink.Grants.Single());

        var denied = await router.DispatchAsync(
            Request(CommandCase.Lock, Vehicle), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.DeniedCapability, denied.Status);
        Assert.AreEqual(1, sink.Calls);
        var lockBinding = router.Describe(Request(CommandCase.Lock, Vehicle));
        Assert.AreEqual(CredentialGrant.Write, lockBinding.RequiredGrant);
        Assert.IsFalse(lockBinding.GrantAvailable);

        credentials.Write(new CredentialScope(Vehicle.Provider, Vehicle.AccountId, CredentialGrant.Write),
            "write-token");
        var delivered = await router.DispatchAsync(
            Request(CommandCase.Lock, Vehicle), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.Delivered, delivered.Status);
        Assert.AreEqual(CredentialGrant.Write, sink.Grants[^1]);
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

    private static CommandAuthority Authority(TripHistoryScope scope, params CommandCase[] capabilities)
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select(scope.Provider, scope.AccountId, scope.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        foreach (var command in capabilities)
        {
            authority.SetCapability(scope, command.ToString(), true);
        }

        return authority;
    }

    private static CommandRequest Request(CommandCase command) => Request(command, Vehicle);

    private static CommandRequest Request(CommandCase command, TripHistoryScope scope) =>
        new(command, scope, CommandParameters.DefaultsFor(command), "remoteCommands",
            command.ToString(), true);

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

    private sealed class GrantSink(string provider, params CommandCase[] supported) : IProviderCommandSink
    {
        public int Calls { get; private set; }
        public List<CredentialGrant> Grants { get; } = [];

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, provider, StringComparison.OrdinalIgnoreCase)
            && supported.Contains(command);

        public Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope, IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant, CancellationToken cancellationToken)
        {
            Calls++;
            Grants.Add(grant);
            return Task.FromResult(new ProviderDelivery(true, "remote-receipt", null));
        }
    }
}
