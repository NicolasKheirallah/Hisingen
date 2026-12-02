using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleAccountConnectionTests
{
    // The Volvo ID realm behind VolvoAuthorization.AuthorizationEndpointFor("vid-...") .
    private const string VolvoIssuer = "https://auth.volvocars.com/realms/volvocars";

    [TestMethod]
    public async Task VolvoBrowserBridgeStartsAReadOnlySessionAndADisconnectedAccountStaysDisconnected()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"hisingen-account-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var preferencePath = Path.Combine(directory, "preferences.sqlite3");
            var preferences = new PreferencesStore(preferencePath);
            var credentials = new InMemoryCredentialStore();
            var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
            var transport = new FixtureVolvoTransport();
            var provider = new VolvoProvider(transport, credentials, tokens, () => DateTimeOffset.UtcNow, fixtureMode: true,
                options: new VolvoProviderOptions { CallbackIssuer = VolvoIssuer });
            var connection = new VehicleAccountConnection(preferences, credentials, provider, null);
            var registry = new ProviderRegistry(new VehicleRefreshCoordinator(), new[] { new VolvoProviderAdapter(provider) });
            var trips = new TripHistoryStore(Path.Combine(directory, "trips.sqlite3"));
            var history = new VehicleHistoryStore(Path.Combine(directory, "history.sqlite3"));
            var host = new VehicleSessionHost(registry, new TelemetryRecorder(trips, history, preferences),
                history, trips, preferences, new HistoryRetentionPolicy(),
                new CommandReceiptStore(Path.Combine(directory, "receipts.sqlite3")));

            var launch = connection.Begin("volvo", "default");
            Assert.IsNull((await connection.CompleteAsync(new Uri(
                $"hisingen://other/volvo/callback?state={launch.State}&code=fixture-code"))).Account);
            Assert.AreEqual(0, transport.Exchanges);

            var bridge = $"hisingen://oauth/volvo/callback?state={launch.State}&session_state=fixture-session";
            Assert.IsNull((await connection.CompleteAsync(new Uri(
                bridge + "&iss=https%3A%2F%2Fissuer.invalid&code=fixture-code"))).Account);
            Assert.AreEqual(0, transport.Exchanges);

            var issuer = Uri.EscapeDataString(VolvoIssuer);
            var completed = await connection.CompleteAsync(new Uri(bridge + $"&iss={issuer}&code=fixture-code"));
            Assert.IsNotNull(completed.Account);
            Assert.AreEqual(1, transport.Exchanges);
            Assert.IsTrue(host.Select(
                completed.Account.Provider, completed.Account.AccountId, "YV1FIXTURE0000001"));
            var result = await host.RefreshSelectedAsync();
            Assert.AreEqual(68d, VehicleReadouts.From(result).BatteryPercentage);
            Assert.AreEqual(210d, VehicleReadouts.From(result).RangeKilometers);

            var reopened = new VehicleAccountConnection(new PreferencesStore(preferencePath), credentials, provider, null);
            Assert.AreEqual(completed.Account, reopened.Account);
            Assert.IsTrue(reopened.CanRestore(completed.Account));
            Assert.IsNull(credentials.Read(new CredentialScope("volvo", "default", CredentialGrant.Write)));

            reopened.MarkDisconnected(completed.Account);
            registry.SignOut("volvo", "default");
            Assert.IsNull(connection.Account);
            Assert.IsFalse(connection.CanRestore(completed.Account));
            Assert.IsNull(registry.SelectedScope);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FixtureVolvoTransport : IVolvoTransport
    {
        private const string Vin = "YV1FIXTURE0000001";

        public int Exchanges { get; private set; }

        public Task<VolvoHttpResponse> SendAsync(string path, IReadOnlyDictionary<string, string> headers,
            string? body, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (path == VolvoProviderOptions.FixtureTokenPath)
            {
                Exchanges++;
                return Task.FromResult(new VolvoHttpResponse(200, """
                    {"access_token":"fixture-access","refresh_token":"fixture-refresh","expires_in":3600}
                    """));
            }

            var response = path switch
            {
                "/vehicles" => """{"data":[{"vin":"YV1FIXTURE0000001"}]}""",
                "/vehicles/" + Vin => """{"data":{"vin":"YV1FIXTURE0000001","descriptions":{"model":"EX30"}}}""",
                "/energy" => """{"data":{"batteryChargeLevel":{"value":68},"electricRange":{"value":210,"unit":"km"}}}""",
                "/status" => """{"data":{}}""",
                _ => throw new InvalidOperationException($"Unexpected fixture route: {path}")
            };
            return Task.FromResult(new VolvoHttpResponse(200, response));
        }
    }

    [TestMethod]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&code=sample", true)]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&code=sample&session_state=session", true)]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&code=sample&iss=https%3A%2F%2Fauth.volvocars.com%2Frealms%2Fvolvocars", true)]
    [DataRow("https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html?state=fixture&code=sample", true)]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&code=sample&iss=https%3A%2F%2Fother.invalid", false)]
    [DataRow("hisingen://other/volvo/callback?state=fixture&code=sample", false)]
    [DataRow("hisingen://oauth/other/callback?state=fixture&code=sample", false)]
    [DataRow("hisingen://oauth:444/volvo/callback?state=fixture&code=sample", false)]
    [DataRow("https://nicolaskheirallah.github.io/Hisingen/other.html?state=fixture&code=sample", false)]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&code=sample#fragment", false)]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&state=again&code=sample", false)]
    [DataRow("hisingen://oauth/volvo/callback?code=sample", false)]
    public void VolvoNormalizationIsFailClosed(string url, bool accepted)
    {
        Assert.AreEqual(accepted, ProtocolActivationParser.NormalizeVolvoCallback(
            new Uri(url), new Uri(VolvoHttpTransport.DefaultRedirectUri), VolvoIssuer) is not null);
    }

    [TestMethod]
    public void VolvoNormalizationReturnsTheRegisteredRedirectWithTheSameQuery()
    {
        var callback = new Uri("hisingen://oauth/volvo/callback?state=fixture&code=sample");
        var normalized = ProtocolActivationParser.NormalizeVolvoCallback(
            callback, new Uri(VolvoHttpTransport.DefaultRedirectUri), VolvoIssuer);
        Assert.IsNotNull(normalized);
        Assert.AreEqual(VolvoHttpTransport.DefaultRedirectUri, normalized.GetLeftPart(UriPartial.Path));
        Assert.AreEqual("?state=fixture&code=sample", normalized.Query);
    }

    [TestMethod]
    public void VolvoNormalizationRefusesAnUnverifiableIssuerClaim()
    {
        var callback = new Uri("hisingen://oauth/volvo/callback?state=fixture&code=sample"
            + "&iss=https%3A%2F%2Fauth.volvocars.com%2Frealms%2Fvolvocars");
        Assert.IsNull(ProtocolActivationParser.NormalizeVolvoCallback(
            callback, new Uri(VolvoHttpTransport.DefaultRedirectUri), null));
    }

    [TestMethod]
    public void CancelSignInDropsOnlyTheNamedFlow()
    {
        var credentials = new InMemoryCredentialStore();
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        var provider = new VolvoProvider(new FixtureVolvoTransport(), credentials, tokens,
            () => DateTimeOffset.UtcNow, fixtureMode: true);
        var first = provider.BeginSignIn("first", VolvoHttpTransport.DefaultRedirectUri);
        var second = provider.BeginSignIn("second", VolvoHttpTransport.DefaultRedirectUri);
        Assert.AreEqual(2, provider.PendingSignInCount);

        provider.CancelSignIn(first.State);
        Assert.IsFalse(provider.IsSignInPending(first.State));
        Assert.IsTrue(provider.IsSignInPending(second.State));
        Assert.AreEqual(1, provider.PendingSignInCount);

        provider.CancelSignIn(string.Empty);
        Assert.IsTrue(provider.IsSignInPending(second.State));
    }
}
