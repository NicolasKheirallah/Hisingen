using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ProviderCommandSinkTests
{
    private static readonly CommandCase[] Cases = Enum.GetValues<CommandCase>();
    private static readonly TripHistoryScope Volvo = new("volvo", "account-1", "VIN-1");
    private static readonly TripHistoryScope Polestar = new("polestar", "account-1", "VIN-1");
    private static readonly IReadOnlyDictionary<string, string> NoParameters = new Dictionary<string, string>();
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void EveryCaseIsMappedToAnEndpointOrExplicitUnsupported()
    {
        Assert.AreEqual(33, Cases.Length);
        Assert.AreEqual(33, ProviderCommandCatalog.Count);

        AssertMapping(VolvoCommandSink.SupportedEndpoints, VolvoCommandSink.Supports,
            endpoint => endpoint.Path);
        AssertMapping(PolestarCommandSink.SupportedEndpoints, PolestarCommandSink.Supports,
            endpoint => endpoint.Path);
    }

    [TestMethod]
    public async Task BothProvidersCoverAllCasesWithNoSilentSuccess()
    {
        // Concrete finding: neither Windows transport has a command POST. Both shipped endpoint
        // tables are empty, and the injected delegates below would accept anything they received.
        // A missing case or a silently accepted case fails this test.
        Assert.AreEqual(0, VolvoCommandSink.SupportedEndpoints.Count);
        Assert.AreEqual(0, PolestarCommandSink.SupportedEndpoints.Count);

        var volvoCalls = 0;
        var polestarCalls = 0;
        (IProviderCommandSink Sink, TripHistoryScope Scope, Func<int> Calls)[] sinks =
        [
            (new VolvoCommandSink(VolvoCommandSink.SupportedEndpoints, (_, _, _, _) =>
            {
                volvoCalls++;
                return Task.FromResult(new ProviderDelivery(true, "fabricated-receipt", null));
            }), Volvo, () => volvoCalls),
            (new PolestarCommandSink(PolestarCommandSink.SupportedEndpoints, (_, _, _, _) =>
            {
                polestarCalls++;
                return Task.FromResult(new ProviderDelivery(true, "fabricated-receipt", null));
            }), Polestar, () => polestarCalls)
        ];

        foreach (var command in Cases)
        {
            foreach (var (sink, scope, _) in sinks)
            {
                var delivery = await sink.SendAsync(
                    command, scope, NoParameters, CredentialGrant.Write, CancellationToken.None);
                ExpectUnsupported(delivery, command, scope.Provider);
            }
        }

        Assert.AreEqual(0, volvoCalls);
        Assert.AreEqual(0, polestarCalls);
    }

    [TestMethod]
    public async Task NeitherGrantTurnsAnUnsupportedCaseIntoAnAcceptedDelivery()
    {
        (IProviderCommandSink Sink, TripHistoryScope Scope)[] sinks =
        [
            (new VolvoCommandSink(), Volvo),
            (new PolestarCommandSink(), Polestar)
        ];

        foreach (var (sink, scope) in sinks)
        {
            foreach (var grant in Enum.GetValues<CredentialGrant>())
            {
                var delivery = await sink.SendAsync(
                    CommandCase.Lock, scope, NoParameters, grant, CancellationToken.None);
                ExpectUnsupported(delivery, CommandCase.Lock, scope.Provider);
            }
        }
    }

    [TestMethod]
    public async Task PolestarChargingAcceptsTheReadGrantWhileAnInvocationStillNeedsWrite()
    {
        var calls = 0;
        var endpoints = new Dictionary<CommandCase, PolestarCommandEndpoint>
        {
            [CommandCase.SetChargeTarget] = new("fixture/polestar/target"),
            [CommandCase.Lock] = new("fixture/polestar/lock")
        };
        var sink = new PolestarCommandSink(endpoints, (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new ProviderDelivery(true, "remote-receipt", null));
        });
        var values = new Dictionary<string, string> { ["percent"] = "80" };

        var charging = await sink.SendAsync(
            CommandCase.SetChargeTarget, Polestar, values, CredentialGrant.Read, CancellationToken.None);
        Assert.IsTrue(charging.Accepted);
        Assert.IsFalse(string.IsNullOrWhiteSpace(charging.RemoteReceipt));
        Assert.AreEqual(1, calls);

        var invocation = await sink.SendAsync(
            CommandCase.Lock, Polestar, NoParameters, CredentialGrant.Read, CancellationToken.None);
        Assert.IsFalse(invocation.Accepted);
        Assert.IsNull(invocation.RemoteReceipt);
        Assert.AreEqual("write_grant_required", invocation.Error);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task RouterKeepsTheWriteGrantGateAndFilesNoReceiptFromAnUnsupportedSink()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Read), "read-token");
        var router = new CommandRouter(Authority(), credentials, () => Now);
        var sink = new CountingSink(new VolvoCommandSink());
        var request = Request(CommandCase.Lock);

        var denied = await router.DispatchAsync(request, new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.DeniedCapability, denied.Status);
        Assert.AreEqual(0, sink.Calls);

        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "write-token");
        var failed = await router.DispatchAsync(request, new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.TransportFailed, failed.Status);
        Assert.AreEqual(string.Empty, failed.ReceiptId);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(CommandStatus.TransportFailed, router.ConfirmObserved("anything", Now));
    }

    [TestMethod]
    public async Task RouterRefusesAMissingCapabilityWithoutCallingTheSink()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Write), "write-token");
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        var router = new CommandRouter(authority, credentials, () => Now);
        var sink = new CountingSink(new VolvoCommandSink());

        var denied = await router.DispatchAsync(Request(CommandCase.Lock), new Verifier(true), sink);
        Assert.AreEqual(CommandStatus.DeniedCapability, denied.Status);
        Assert.AreEqual(0, sink.Calls);
    }

    [TestMethod]
    public async Task TransportFailuresProduceFailureDeliveriesWithoutReceipts()
    {
        var volvoEndpoints = new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("fixture/volvo/lock")
        };
        var volvoCalls = 0;
        var volvo = new VolvoCommandSink(volvoEndpoints, (_, _, _, _) =>
        {
            volvoCalls++;
            return Task.FromException<ProviderDelivery>(new HttpRequestException("network"));
        });

        var polestarEndpoints = new Dictionary<CommandCase, PolestarCommandEndpoint>
        {
            [CommandCase.Lock] = new("fixture/polestar/lock")
        };
        var polestarCalls = 0;
        var polestar = new PolestarCommandSink(polestarEndpoints, (_, _, _, _) =>
        {
            polestarCalls++;
            return Task.FromResult(new ProviderDelivery(false, "remote-receipt", "remote-rejected"));
        });

        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() => volvo.SendAsync(
            CommandCase.Lock, Volvo, NoParameters, CredentialGrant.Write, CancellationToken.None));
        Assert.AreEqual(1, volvoCalls);

        var polestarDelivery = await polestar.SendAsync(
            CommandCase.Lock, Polestar, NoParameters, CredentialGrant.Write, CancellationToken.None);
        AssertTransportFailure(polestarDelivery);
        Assert.AreEqual(1, polestarCalls);
    }

    [TestMethod]
    public async Task AnAcceptedReplyWithoutARemoteReceiptIsNeverReportedAsDelivered()
    {
        var volvoEndpoints = new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("fixture/volvo/lock")
        };
        var volvo = new VolvoCommandSink(volvoEndpoints, (_, _, _, _) =>
            Task.FromResult(new ProviderDelivery(true, null, null)));

        var polestarEndpoints = new Dictionary<CommandCase, PolestarCommandEndpoint>
        {
            [CommandCase.Lock] = new("fixture/polestar/lock")
        };
        var polestar = new PolestarCommandSink(polestarEndpoints, (_, _, _, _) =>
            Task.FromResult(new ProviderDelivery(true, "  ", null)));

        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() => volvo.SendAsync(
            CommandCase.Lock, Volvo, NoParameters, CredentialGrant.Write, CancellationToken.None));
        AssertTransportFailure(await polestar.SendAsync(
            CommandCase.Lock, Polestar, NoParameters, CredentialGrant.Write, CancellationToken.None));
    }

    [TestMethod]
    public async Task CancellationIsNeverTurnedIntoAnAcceptedDelivery()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        foreach (var command in Cases)
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
                new VolvoCommandSink().SendAsync(
                    command, Volvo, NoParameters, CredentialGrant.Write, cancellation.Token));
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
                new PolestarCommandSink().SendAsync(
                    command, Polestar, NoParameters, CredentialGrant.Write, cancellation.Token));
        }
    }

    [TestMethod]
    public async Task ASinkNeverAcceptsACommandAddressedToTheOtherProvider()
    {
        var volvo = await new VolvoCommandSink().SendAsync(
            CommandCase.Lock, Polestar, NoParameters, CredentialGrant.Write, CancellationToken.None);
        var polestar = await new PolestarCommandSink().SendAsync(
            CommandCase.Lock, Volvo, NoParameters, CredentialGrant.Write, CancellationToken.None);

        Assert.IsFalse(volvo.Accepted);
        Assert.IsNull(volvo.RemoteReceipt);
        Assert.AreEqual("wrong_provider", volvo.Error);
        Assert.IsFalse(polestar.Accepted);
        Assert.IsNull(polestar.RemoteReceipt);
        Assert.AreEqual("wrong_provider", polestar.Error);
    }

    private static void AssertMapping<T>(
        IReadOnlyDictionary<CommandCase, T> endpoints, Func<CommandCase, bool> supports, Func<T, string> path)
    {
        foreach (var command in Cases)
        {
            var mapped = endpoints.TryGetValue(command, out var endpoint);
            Assert.AreEqual(mapped, supports(command), command.ToString());
            if (mapped)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(path(endpoint!)), command.ToString());
            }
        }
    }

    private static void ExpectUnsupported(ProviderDelivery delivery, CommandCase command, string provider)
    {
        Assert.IsFalse(delivery.Accepted, command.ToString());
        Assert.IsNull(delivery.RemoteReceipt, command.ToString());
        Assert.IsNotNull(delivery.Error, command.ToString());
        StringAssert.StartsWith(delivery.Error!, "unsupported:", command.ToString());
        StringAssert.Contains(delivery.Error!, provider, command.ToString());
        StringAssert.Contains(delivery.Error!, command.ToString(), command.ToString());
    }

    private static void AssertTransportFailure(ProviderDelivery delivery)
    {
        Assert.IsFalse(delivery.Accepted);
        Assert.IsNull(delivery.RemoteReceipt);
        Assert.IsNotNull(delivery.Error);
        StringAssert.StartsWith(delivery.Error!, "transport_failed");
    }

    private static CommandAuthority Authority()
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Cases)
        {
            authority.SetCapability(Volvo, command.ToString(), true);
        }

        return authority;
    }

    private static CommandRequest Request(CommandCase command) =>
        new(command, Volvo, NoParameters, "remoteCommands", command.ToString(), true);

    private sealed class Verifier(bool result = true) : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class CountingSink(IProviderCommandSink inner) : IProviderCommandSink
    {
        public int Calls { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, "volvo", StringComparison.OrdinalIgnoreCase)
            && command == CommandCase.Lock;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Calls++;
            return inner.SendAsync(command, scope, parameters, grant, cancellationToken);
        }
    }
}
