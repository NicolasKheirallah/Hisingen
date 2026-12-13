using Hisingen.App.Views.Settings;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The App harness must exercise the host seams and the shared command router, not only the
/// pure projection records. These vectors use the same authority and sink contracts the window
/// injects at startup, without starting a WinUI window.
/// </summary>
[TestClass]
public sealed class SettingsHostAndCommandRoutingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    [TestMethod]
    public void ASettingsHostStartsWithoutClaimingAnAction()
    {
        var context = new SettingsServiceContext();
        var refreshed = 0;
        context.Changed += () => refreshed++;

        Assert.AreEqual(0, context.Accounts.Count);
        Assert.AreEqual(0, context.Vehicles.Count);
        Assert.IsNull(context.ReadRemoteStatus);
        Assert.IsNull(context.DatabaseStatisticsSource);
        Assert.IsFalse(context.UpdateCheckAvailable,
            "A missing updater must keep Check now disabled with a reason.");

        context.Refresh();
        Assert.AreEqual(1, refreshed);
    }

    [TestMethod]
    public async Task CommandRoutingUsesTheSharedAuthorityAndSink()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(
            new CredentialScope(Vehicle.Provider, Vehicle.AccountId, CredentialGrant.Write),
            "write-token");
        var authority = new CommandAuthority(() => Now);
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(Vehicle, CommandCase.Lock.ToString(), true);
        var router = new CommandRouter(authority, credentials, () => Now);
        var sink = new RecordingSink();
        var request = new CommandRequest(
            CommandCase.Lock,
            Vehicle,
            CommandParameters.DefaultsFor(CommandCase.Lock),
            CommandAuthority.RemoteCommandsFeature,
            CommandCase.Lock.ToString(),
            true);

        var result = await router.DispatchAsync(request, new Approve(), sink);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(CredentialGrant.Write, sink.LastGrant);
    }

    private sealed class Approve : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    private sealed class RecordingSink : IProviderCommandSink
    {
        public int Calls { get; private set; }
        public CredentialGrant? LastGrant { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, Vehicle.Provider, StringComparison.OrdinalIgnoreCase)
            && command == CommandCase.Lock;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastGrant = grant;
            return Task.FromResult(new ProviderDelivery(true, "remote-receipt", null));
        }
    }
}
