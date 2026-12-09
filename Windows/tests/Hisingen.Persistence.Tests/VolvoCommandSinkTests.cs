using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VolvoCommandSinkTests
{
    private static readonly TripHistoryScope Scope = new("volvo", "default", "YSMVSEDE6PL147228");

    [TestMethod]
    public void OnlyPathsInTheGivenTableAreAllowed()
    {
        var table = new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("unlock"),
            [CommandCase.Unlock] = new("lock")
        };

        Assert.IsTrue(VolvoCommandSink.AllowedEndpoint("unlock", table));
        Assert.IsTrue(VolvoCommandSink.AllowedEndpoint("LOCK", table));
        Assert.IsFalse(VolvoCommandSink.AllowedEndpoint("unlock", VolvoCommandSink.SupportedEndpoints));
        Assert.IsFalse(VolvoCommandSink.AllowedEndpoint("/unlock", table));
        Assert.IsFalse(VolvoCommandSink.AllowedEndpoint("", table));
        Assert.IsFalse(VolvoCommandSink.AllowedEndpoint("   ", table));
    }

    [TestMethod]
    public async Task TheShippedSinkRefusesEveryCaseWithoutPosting()
    {
        var sink = new VolvoCommandSink();
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var delivery = await sink.SendAsync(
                command, Scope, new Dictionary<string, string>(), CredentialGrant.Write, CancellationToken.None);
            Assert.IsFalse(delivery.Accepted, command.ToString());
            Assert.IsNull(delivery.RemoteReceipt, command.ToString());
            StringAssert.StartsWith(delivery.Error!, "unsupported:volvo", command.ToString());
            StringAssert.Contains(delivery.Error!, command.ToString(), command.ToString());
        }
    }

    [TestMethod]
    public void TheShippedTableIsEmpty()
    {
        Assert.AreEqual(0, VolvoCommandSink.SupportedEndpoints.Count);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            Assert.IsFalse(VolvoCommandSink.Supports(command));
        }
    }

    [TestMethod]
    public async Task ReadGrantCannotReachTheCommandTransport()
    {
        var calls = 0;
        var sink = new VolvoCommandSink(new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("lock")
        }, (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new ProviderDelivery(true, "receipt", null));
        });

        var result = await sink.SendAsync(CommandCase.Lock, Scope, new Dictionary<string, string>(),
            CredentialGrant.Read, CancellationToken.None);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("write_grant_required", result.Error);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task ClimateAcceptsTheReadGrantWhileALockStillNeedsWrite()
    {
        var calls = 0;
        var sink = new VolvoCommandSink(new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.StartClimate] = new("climatization-start"),
            [CommandCase.Lock] = new("lock")
        }, (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new ProviderDelivery(true, "receipt", null));
        });

        var climate = await sink.SendAsync(CommandCase.StartClimate, Scope,
            new Dictionary<string, string>(), CredentialGrant.Read, CancellationToken.None);
        Assert.IsTrue(climate.Accepted);
        Assert.AreEqual(1, calls);

        var lockWithRead = await sink.SendAsync(CommandCase.Lock, Scope,
            new Dictionary<string, string>(), CredentialGrant.Read, CancellationToken.None);
        Assert.IsFalse(lockWithRead.Accepted);
        Assert.IsNull(lockWithRead.RemoteReceipt);
        Assert.AreEqual("write_grant_required", lockWithRead.Error);
        Assert.AreEqual(1, calls);

        var lockWithWrite = await sink.SendAsync(CommandCase.Lock, Scope,
            new Dictionary<string, string>(), CredentialGrant.Write, CancellationToken.None);
        Assert.IsTrue(lockWithWrite.Accepted);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task UnknownTransportOutcomeIsNotReportedAsARefusal()
    {
        var sink = new VolvoCommandSink(new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("lock")
        }, (_, _, _, _) => Task.FromException<ProviderDelivery>(
            new CommandOutcomeUnknownException("not settled")));

        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() => sink.SendAsync(
            CommandCase.Lock, Scope, new Dictionary<string, string>(), CredentialGrant.Write, CancellationToken.None));
    }

    [TestMethod]
    public async Task ExplicitProviderRefusalStaysARefusal()
    {
        var sink = new VolvoCommandSink(new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("lock")
        }, (_, _, _, _) => Task.FromResult(new ProviderDelivery(false, null, "rejected")));

        var result = await sink.SendAsync(CommandCase.Lock, Scope, new Dictionary<string, string>(),
            CredentialGrant.Write, CancellationToken.None);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("transport_failed", result.Error);
    }

    [TestMethod]
    public async Task UnknownVolvoSendIsHeldAgainstImmediateRetryByTheRouter()
    {
        var calls = 0;
        var sink = new VolvoCommandSink(new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("lock")
        }, (_, _, _, _) =>
        {
            calls++;
            return Task.FromException<ProviderDelivery>(new HttpRequestException("connection closed"));
        });
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var authority = new CommandAuthority(() => now);
        authority.Select(Scope.Provider, Scope.AccountId, Scope.Vin);
        authority.SetOptIn("remoteCommands", true);
        authority.SetCapability(Scope, CommandCase.Lock.ToString(), true);
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope(Scope.Provider, Scope.AccountId, CredentialGrant.Write), "fixture");
        var router = new CommandRouter(authority, credentials, () => now);
        var request = new CommandRequest(CommandCase.Lock, Scope, new Dictionary<string, string>(),
            "remoteCommands", CommandCase.Lock.ToString(), true);

        var first = await router.DispatchAsync(request, new Approve(), sink);
        var retry = await router.DispatchAsync(request, new Approve(), sink);

        Assert.AreEqual(CommandStatus.UnknownOutcome, first.Status);
        Assert.AreEqual(CommandStatus.DeniedCooldown, retry.Status);
        Assert.AreEqual(1, calls);
    }

    private sealed class Approve : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
