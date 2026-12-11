using System.Text.Json;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Regression coverage for the sign-in and provider review. Every transport is a local fake; no
/// provider endpoint is contacted and no real credential is used.
/// </summary>
[TestClass]
public sealed class SignInReviewTests
{
    private const string Vin = "YSMVSEDE6PL147228";
    private const string Redirect = "http://127.0.0.1:49152/callback";
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task ARejectedTokenExchangeLeavesTheNextSignInUsable()
    {
        var reject = true;
        var provider = Polestar(new InMemoryCredentialStore(), (uri, body) =>
        {
            if (!reject)
            {
                return TokenResponse("access", "refresh");
            }

            reject = false;
            return PolestarHttpResponse.Json(400, "{\"error\":\"invalid_request\"}");
        });
        var host = new InteractiveSignInHost(provider, () => Now);
        var first = host.Begin("account-1");

        Assert.IsFalse((await host.CompleteAsync(Callback(first, "code-1"))).Accepted);
        var second = host.Begin("account-1");

        Assert.AreNotEqual(first.Request.State, second.Request.State);
        Assert.IsTrue((await host.CompleteAsync(Callback(second, "code-2"))).Accepted);
    }

    [TestMethod]
    public async Task AnUnreadableDiscoveryAnswerIsAProviderError()
    {
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-1"), "refresh-0");
        var provider = Polestar(store, (uri, _) => IsToken(uri)
            ? TokenResponse("access", "refresh-1")
            : PolestarHttpResponse.Json(200, "<html>maintenance</html>"));

        await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            () => provider.DiscoverAsync(new TripHistoryScope("polestar", "account-1", Vin)));
    }

    [TestMethod]
    public async Task OneAccountNeverReadsWithAnotherAccountsToken()
    {
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-a"), "refresh-a");
        store.Write(PolestarSlot("account-b"), "refresh-b");
        var bearers = new List<string>();
        var provider = Polestar(store, (uri, body) => IsToken(uri)
                ? TokenResponse(body!.Contains("refresh-a", StringComparison.Ordinal) ? "access-a" : "access-b",
                    body.Contains("refresh-a", StringComparison.Ordinal) ? "refresh-a" : "refresh-b")
                : PolestarHttpResponse.Json(200, "{\"data\":{\"getConsumerCarsV2\":[]}}"),
            bearers);

        await provider.DiscoverAsync(new TripHistoryScope("polestar", "account-a", Vin));
        await provider.DiscoverAsync(new TripHistoryScope("polestar", "account-b", Vin));

        CollectionAssert.AreEqual(new[] { "Bearer access-a", "Bearer access-b" }, bearers);
    }

    [TestMethod]
    [DataRow("session_state")]
    [DataRow("iss")]
    public void TheKeycloakResponseParametersAreAcceptedAsInert(string name)
    {
        var authority = new OAuthCallbackAuthority(() => Now);
        authority.RegisterRedirect("volvo", Redirect, Array.Empty<string>());
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        var callback = new Uri($"{Redirect}?code=c&state={request.State}&{name}=value");

        Assert.IsTrue(ProtocolActivationParser.Parse(callback).IsWellFormed);
        Assert.IsTrue(authority.Complete("volvo", "account-1", callback, verifier).Accepted);
    }

    [TestMethod]
    public async Task VolvoStoresOnlyTheRefreshToken()
    {
        var store = new InMemoryCredentialStore();
        var transport = new VolvoFake { Token = VolvoTokenJson("access-secret", "refresh-secret") };
        var provider = Volvo(store, transport);
        var request = provider.BeginSignIn("account-1", Redirect);

        await provider.CompleteSignIn($"{Redirect}?code=c&state={request.State}", request.Verifier);

        Assert.AreEqual("refresh-secret", store.Read(VolvoSlot));
    }

    [TestMethod]
    public async Task AVolvoSignOutDuringTheExchangeIsNotUndone()
    {
        var store = new InMemoryCredentialStore();
        var transport = new VolvoFake { Token = VolvoTokenJson("late-access", "late-refresh") };
        var provider = Volvo(store, transport);
        transport.OnToken = () => provider.SignOut("account-1");
        var request = provider.BeginSignIn("account-1", Redirect);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => provider.CompleteSignIn($"{Redirect}?code=c&state={request.State}", request.Verifier));

        Assert.IsNull(store.Read(VolvoSlot));
    }

    [TestMethod]
    public async Task AFailedEnergyReadKeepsTheStatusReadings()
    {
        var transport = new VolvoFake
        {
            Energy = new VolvoHttpResponse(404, null, null, "http_error"),
            Status = new VolvoHttpResponse(200, "{\"odometer\":{\"value\":1200,\"unit\":\"km\"}}")
        };
        var provider = Volvo(new InMemoryCredentialStore(), transport);

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope("account-1", Vin));

        Assert.AreEqual(1200d, read.Snapshot.Values[VolvoProvider.OdometerKey]);
        Assert.AreEqual(Hisingen.Domain.VolvoTelemetryCompleteness.Partial, read.Completeness);
    }

    [TestMethod]
    [DataRow("refresh-0")]
    [DataRow("{\"access_token\":\"old\",\"refresh_token\":\"refresh-0\",\"expires_in\":3600}")]
    public async Task ARestartedVolvoSessionRenewsFromTheStoredGrant(string stored)
    {
        var store = new InMemoryCredentialStore();
        store.Write(VolvoSlot, stored);
        var transport = new VolvoFake { Token = VolvoTokenJson("access-1", "refresh-1") };

        await Volvo(store, transport).ReadTelemetryAsync(new VolvoRequestScope("account-1", Vin));

        StringAssert.Contains(transport.TokenBodies.Single(), "refresh_token=refresh-0");
        Assert.AreEqual("refresh-1", store.Read(VolvoSlot));
        Assert.IsTrue(transport.Bearers.Count > 0);
        Assert.IsTrue(transport.Bearers.All(bearer => bearer == "Bearer access-1"));
    }

    [TestMethod]
    public async Task ARetiredVolvoGrantIsRemovedAndAsksForSignIn()
    {
        var store = new InMemoryCredentialStore();
        store.Write(VolvoSlot, "refresh-0");
        var transport = new VolvoFake { TokenStatus = 400, Token = "{\"error\":\"invalid_grant\"}" };

        await Assert.ThrowsExactlyAsync<VolvoSignInRequiredException>(() =>
            Volvo(store, transport).ReadTelemetryAsync(new VolvoRequestScope("account-1", Vin)));

        Assert.IsNull(store.Read(VolvoSlot));
    }

    [TestMethod]
    public async Task ARetiredPolestarGrantIsRemovedAndAsksForSignIn()
    {
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-1"), "refresh-0");
        var provider = Polestar(store,
            (_, _) => PolestarHttpResponse.Json(400, "{\"error\":\"invalid_grant\"}"));

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            () => provider.DiscoverAsync("account-1"));

        Assert.IsTrue(failure.RequiresSignIn);
        Assert.IsNull(store.Read(PolestarSlot("account-1")));
    }

    [TestMethod]
    public async Task APurgedPolestarGrantReportsTheOAuthCodeOnly()
    {
        var reports = new List<Exception>();
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-1"), "refresh-0-secret-marker");
        var provider = Polestar(store,
            (_, _) => PolestarHttpResponse.Json(400,
                "{\"error\":\"invalid_grant\",\"error_description\":\"secret-body-marker\"}"),
            report: reports.Add);

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            () => provider.DiscoverAsync("account-1"));

        Assert.IsTrue(failure.RequiresSignIn);
        Assert.IsNull(store.Read(PolestarSlot("account-1")));
        Assert.AreEqual(1, reports.Count);
        StringAssert.Contains(reports[0].Message, "polestar-dead-grant");
        StringAssert.Contains(reports[0].Message, "oauth:invalid_grant");
        Assert.IsFalse(
            reports[0].Message.Contains("refresh-0-secret-marker", StringComparison.Ordinal),
            "The purge report must never carry the stored token value.");
        Assert.IsFalse(
            reports[0].Message.Contains("secret-body-marker", StringComparison.Ordinal),
            "The purge report must never carry the error body beyond the validated code.");
    }

    [TestMethod]
    public async Task PolestarErrorDescriptionMentioningInvalidGrantDoesNotPurgeTheGrant()
    {
        var reports = new List<Exception>();
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-1"), "refresh-0");
        var provider = Polestar(store,
            (_, _) => PolestarHttpResponse.Json(400,
                "{\"error\":\"temporarily_unavailable\",\"error_description\":\"invalid_grant mentioned\"}"),
            report: reports.Add);

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            () => provider.DiscoverAsync("account-1"));

        Assert.IsFalse(failure.RequiresSignIn);
        Assert.AreEqual("refresh-0", store.Read(PolestarSlot("account-1")),
            "Only the OAuth error field decides a dead grant; a substring in the description must not purge.");
        Assert.AreEqual(0, reports.Count);
    }

    [TestMethod]
    public async Task AnOtherPolestarTokenFailureKeepsTheGrant()
    {
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-1"), "refresh-0");
        var provider = Polestar(store,
            (_, _) => PolestarHttpResponse.Json(503, "{\"error\":\"temporarily_unavailable\"}"));

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            () => provider.DiscoverAsync("account-1"));

        Assert.IsFalse(failure.RequiresSignIn);
        Assert.AreEqual("refresh-0", store.Read(PolestarSlot("account-1")));
    }

    [TestMethod]
    [DataRow("{\"error\":\"invalid_grant\",\"error_description\":\"detail\"}", "{\"error\":\"invalid_grant\"}")]
    [DataRow("{\"error\":\"Secret Value 123\"}", "{\"error\":\"http\"}")]
    [DataRow("<html>no</html>", "{\"error\":\"http\"}")]
    public async Task TheTransportKeepsOnlyAWellFormedErrorCode(string body, string expected)
    {
        using var transport = new PolestarHttpTransport(
            new Refusing(body), TimeSpan.FromSeconds(5), PolestarLiveOptions.FromEnvironment());

        var response = await transport.SendAsync(
            new Uri(PolestarEndpoints.Token), new Dictionary<string, string>(),
            "grant_type=refresh_token", CancellationToken.None);

        Assert.AreEqual(expected, response.Body);
    }

    [TestMethod]
    public async Task TheVolvoTransportSendsTheProvidersBearer()
    {
        var handler = new Recording();
        using var transport = new VolvoHttpTransport(
            handler, TimeSpan.FromSeconds(5), "client", "secret", "key");

        await transport.SendAsync(VolvoHttpTransport.VehiclesPath,
            new Dictionary<string, string> { ["authorization"] = "Bearer from-provider" },
            null, CancellationToken.None);

        Assert.AreEqual("Bearer from-provider", handler.Authorization);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TheVolvoHostCompletesTheHostedAndTheAppCallback(bool app)
    {
        var store = new InMemoryCredentialStore();
        var transport = new VolvoFake { Token = VolvoTokenJson("access", "refresh") };
        var host = new VolvoSignInHost(Volvo(store, transport), Redirect, () => Now);
        var state = StateOf(host.Begin("account-1"));
        var address = app ? VolvoSignInHost.AppCallback.AbsoluteUri : Redirect;

        var result = await host.CompleteAsync(new Uri($"{address}?code=c&state={state}"));

        Assert.IsTrue(result.Accepted, result.Reason);
        Assert.AreEqual("refresh", store.Read(VolvoSlot));
        Assert.IsFalse(host.HasPending);
    }

    [TestMethod]
    public void AValidVolvoCallbackShapeDoesNotMatchWithoutAPendingFlow()
    {
        var host = new VolvoSignInHost(
            Volvo(new InMemoryCredentialStore(), new VolvoFake()), Redirect, () => Now);
        var callback = new Uri($"{Redirect}?code=c&state=state-without-a-flow");

        Assert.IsTrue(host.Handles(callback));
        Assert.IsFalse(host.HasPending);
        Assert.IsFalse(host.MatchesPendingCallback(callback));
    }

    [TestMethod]
    public void AWrongVolvoStateDoesNotMatchThePendingFlow()
    {
        var host = new VolvoSignInHost(
            Volvo(new InMemoryCredentialStore(), new VolvoFake()), Redirect, () => Now);
        _ = host.Begin("account-1");

        var callback = new Uri($"{Redirect}?code=c&state=another-session");

        Assert.IsTrue(host.Handles(callback));
        Assert.IsTrue(host.HasPending);
        Assert.IsFalse(host.MatchesPendingCallback(callback));
    }

    [TestMethod]
    public void TheExactLiveVolvoStateMatchesWithoutBeingConsumed()
    {
        var host = new VolvoSignInHost(
            Volvo(new InMemoryCredentialStore(), new VolvoFake()), Redirect, () => Now);
        var state = StateOf(host.Begin("account-1"));
        var callback = new Uri(
            $"{VolvoSignInHost.AppCallback.AbsoluteUri}?code=c&state={Uri.EscapeDataString(state)}");

        Assert.IsTrue(host.MatchesPendingCallback(callback));
        Assert.IsTrue(host.MatchesPendingCallback(callback));
        Assert.IsTrue(host.HasPending);
    }

    [TestMethod]
    public async Task ACompletedVolvoCallbackCannotMatchAgainAsAReplay()
    {
        var transport = new VolvoFake { Token = VolvoTokenJson("access", "refresh") };
        var host = new VolvoSignInHost(
            Volvo(new InMemoryCredentialStore(), transport), Redirect, () => Now);
        var state = StateOf(host.Begin("account-1"));
        var callback = new Uri(
            $"{VolvoSignInHost.AppCallback.AbsoluteUri}?code=c&state={Uri.EscapeDataString(state)}");
        Assert.IsTrue(host.MatchesPendingCallback(callback));

        var result = await host.CompleteAsync(callback);

        Assert.IsTrue(result.Accepted, result.Reason);
        Assert.IsFalse(host.HasPending);
        Assert.IsFalse(host.MatchesPendingCallback(callback));
        Assert.AreEqual(1, transport.TokenBodies.Count);
    }

    [TestMethod]
    [DataRow("hisingen://oauth/polestar/callback")]
    [DataRow("hisingen://other/volvo/callback")]
    [DataRow("https://example.com/callback")]
    public async Task TheVolvoHostRefusesAnotherAddressAndKeepsTheFlow(string address)
    {
        var transport = new VolvoFake { Token = VolvoTokenJson("access", "refresh") };
        var host = new VolvoSignInHost(Volvo(new InMemoryCredentialStore(), transport), Redirect, () => Now);
        var state = StateOf(host.Begin("account-1"));

        var result = await host.CompleteAsync(new Uri($"{address}?code=c&state={state}"));

        Assert.IsFalse(result.Accepted);
        Assert.IsTrue(host.HasPending);
        Assert.AreEqual(0, transport.TokenBodies.Count);
    }

    [TestMethod]
    public async Task ARefusedVolvoScopeOffersTheNarrowerSignIn()
    {
        var transport = new VolvoFake { TokenStatus = 400, Token = "{\"error\":\"invalid_scope\"}" };
        var host = new VolvoSignInHost(Volvo(new InMemoryCredentialStore(), transport), Redirect, () => Now);
        var first = host.Begin("account-1");

        var result = await host.CompleteAsync(new Uri($"{Redirect}?code=c&state={StateOf(first)}"));

        Assert.IsFalse(result.Accepted);
        Assert.IsNotNull(result.RetryUrl);
        Assert.AreNotEqual(StateOf(first), StateOf(result.RetryUrl!));
        Assert.IsTrue(host.HasPending);
    }

    private static string StateOf(Uri url) =>
        System.Web.HttpUtility.ParseQueryString(url.Query)["state"]!;

    private sealed class Refusing(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
            {
                Content = new StringContent(body)
            });
    }

    private sealed class Recording : HttpMessageHandler
    {
        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.TryGetValues("authorization", out var values)
                ? string.Join(",", values) : null;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{}")
            });
        }
    }

    [TestMethod]
    [DataRow("\"CHARGING_STATUS_CHARGING\"", 1d)]
    [DataRow("\"CHARGING_STATUS_IDLE\"", 0d)]
    [DataRow("6", 1d)]
    public async Task TheTelemetryRequestNamesTheCarAndReadsTheChargingState(string status, double charging)
    {
        var store = new InMemoryCredentialStore();
        store.Write(PolestarSlot("account-1"), "refresh-0");
        string? asked = null;
        var provider = Polestar(store, (uri, body) =>
        {
            if (IsToken(uri))
            {
                return TokenResponse("access", "refresh-1");
            }

            asked = body;
            return PolestarHttpResponse.Json(200,
                "{\"data\":{\"carTelematicsV2\":{\"battery\":[{\"vin\":\"" + Vin
                + "\",\"batteryChargeLevelPercentage\":61,\"estimatedDistanceToEmptyKm\":290,"
                + "\"chargingStatusV2\":" + status + "}],\"odometer\":[]}}}");
        });
        var adapter = new Hisingen.Persistence.Refresh.PolestarProviderAdapter(provider);

        var snapshot = await adapter.ReadTelemetryAsync(
            new TripHistoryScope("polestar", "account-1", Vin), CancellationToken.None);

        using var request = JsonDocument.Parse(asked!);
        Assert.AreEqual(Vin,
            request.RootElement.GetProperty("variables").GetProperty("vins")[0].GetString());
        Assert.IsFalse(asked!.Contains("chargingPowerWatts", StringComparison.Ordinal));
        Assert.AreEqual(61d, snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.AreEqual(290d, snapshot.Values[VolvoProvider.ElectricRangeKey]);
        Assert.AreEqual(charging, snapshot.Values["isCharging"]);
    }

    private static CredentialScope PolestarSlot(string account) =>
        new(PolestarProvider.ProviderName, account, CredentialGrant.Read);

    private static CredentialScope VolvoSlot => new("volvo", "account-1", CredentialGrant.Read);

    private static bool IsToken(Uri uri) => uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal);

    private static Uri Callback(PolestarSignInRequest request, string code) =>
        new($"{request.Request.RedirectUri}?code={code}&state={Uri.EscapeDataString(request.Request.State)}");

    private static PolestarHttpResponse TokenResponse(string access, string refresh) =>
        PolestarHttpResponse.Json(200, JsonSerializer.Serialize(
            new { access_token = access, refresh_token = refresh, expires_in = 3600 }));

    private static PolestarProvider Polestar(
        IProtectedCredentialStore store,
        Func<Uri, string?, PolestarHttpResponse> respond,
        List<string>? bearers = null,
        Action<Exception>? report = null) =>
        new(new PolestarFake(respond, bearers), store,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero)), () => Now,
            callbacks: new OAuthCallbackAuthority(() => Now), report: report);

    private static string VolvoTokenJson(string access, string refresh) => JsonSerializer.Serialize(
        new { access_token = access, refresh_token = refresh, expires_in = 3600 });

    private static VolvoProvider Volvo(IProtectedCredentialStore store, VolvoFake transport) =>
        new(transport, store, new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
            () => Now, fixtureMode: true);

    private sealed class PolestarFake(
        Func<Uri, string?, PolestarHttpResponse> respond, List<string>? bearers) : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken)
        {
            if (headers.TryGetValue("Authorization", out var bearer))
            {
                bearers?.Add(bearer);
            }

            return Task.FromResult(respond(uri, body));
        }
    }

    private sealed class VolvoFake : IVolvoTransport
    {
        public string Token { get; set; } = "{}";
        public VolvoHttpResponse Energy { get; set; } = new(200, "{}");
        public VolvoHttpResponse Status { get; set; } = new(200, "{}");
        public Action? OnToken { get; set; }
        public int TokenStatus { get; set; } = 200;
        public List<string> TokenBodies { get; } = [];
        public List<string> Bearers { get; } = [];

        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            if (path == VolvoProviderOptions.FixtureTokenPath)
            {
                TokenBodies.Add(body ?? string.Empty);
                OnToken?.Invoke();
                return Task.FromResult(new VolvoHttpResponse(TokenStatus, Token));
            }

            if (headers.TryGetValue("authorization", out var bearer))
            {
                Bearers.Add(bearer);
            }

            return Task.FromResult(path == VolvoProvider.EnergyPath ? Energy : Status);
        }
    }
}
