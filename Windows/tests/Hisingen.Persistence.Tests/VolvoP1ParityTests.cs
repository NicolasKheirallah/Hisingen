using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VolvoP1ParityTests
{
    private const string Account = "account-1";
    private const string Vin = "YV1TESTVIN0000001";
    private const string Redirect = "https://example.invalid/oauth-callback";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task ReadScopeRecordSurvivesARelaunchWithRequestedGrantedTierAndTime()
    {
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        var scopeStore = new InMemoryVolvoScopeStore();
        var provider = NewProvider(transport, credentials, scopeStore);
        var signIn = provider.BeginSignIn(Account, Redirect, tier: VolvoScopeTier.Standard);
        transport.Set("/oauth/token", Ok("""
            {"access_token":"access","refresh_token":"refresh","expires_in":3600,
             "scope":"openid conve:lock conve:unlock"}
            """));

        var account = await provider.CompleteSignIn(
            $"{Redirect}?code=code&state={signIn.State}", signIn.Verifier);

        Assert.IsTrue(account.GrantedScopes.Contains("conve:lock"));
        var record = provider.ScopeRecord(Account);
        Assert.IsNotNull(record);
        CollectionAssert.AreEquivalent(
            new[] { "openid", "conve:lock", "conve:unlock" }, record!.GrantedScopes.ToArray());
        Assert.IsTrue(record.RequestedScopes.Count > 0);
        Assert.AreEqual(VolvoScopeTier.Standard, record.Tier);
        Assert.AreEqual(Now, record.GrantedAt);

        var restarted = NewProvider(new FakeVolvoTransport(), credentials, scopeStore);
        var reloaded = restarted.ScopeRecord(Account);
        Assert.IsNotNull(reloaded);
        CollectionAssert.AreEquivalent(record.GrantedScopes.ToArray(), reloaded!.GrantedScopes.ToArray());
        Assert.AreEqual(record.Tier, reloaded.Tier);
        Assert.AreEqual(record.GrantedAt, reloaded.GrantedAt);
    }

    [TestMethod]
    public async Task AppSchemeCallbackCompletesThroughTheHostAndPreservesCommandScopes()
    {
        // The embedded browser captures either the hosted redirect navigation or the app-scheme
        // forward; the host rewrites the app form to the registered hosted redirect and the
        // exchange repeats that exact redirect_uri with the PKCE verifier.
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        var provider = NewProvider(transport, credentials, new InMemoryVolvoScopeStore());
        var host = new VolvoSignInHost(provider);
        var url = host.Begin(Account);
        transport.Set("/oauth/token", Ok("""
            {"access_token":"access","refresh_token":"refresh-1","expires_in":3600,
             "scope":"openid conve:commands conve:climatization_start_stop"}
            """));

        var result = await host.CompleteAsync(
            new Uri($"hisingen://oauth/volvo/callback?code=code-1&state={StateOf(url)}"));

        Assert.IsTrue(result.Accepted, result.Reason);
        Assert.AreEqual("refresh-1",
            credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        var record = provider.ScopeRecord(Account);
        Assert.IsNotNull(record);
        // P0-16: a plain read sign-in still asks for the command-adjacent scopes (Standard
        // tier), so a later command authorization does not start from a stripped grant.
        CollectionAssert.Contains(record!.RequestedScopes.ToArray(), "conve:commands");
        CollectionAssert.Contains(record.GrantedScopes.ToArray(), "conve:commands");
        Assert.AreEqual(VolvoScopeTier.Standard, record.Tier);
        Assert.IsFalse(host.HasPending);

        var exchange = transport.Calls.Single(call => call.Path == "/oauth/token");
        StringAssert.Contains(exchange.Body!,
            "redirect_uri=" + Uri.EscapeDataString(VolvoHttpTransport.DefaultRedirectUri));
        StringAssert.Contains(exchange.Body!, "code_verifier=");
        StringAssert.Contains(exchange.Body!, "code=code-1");
    }

    [TestMethod]
    public async Task AReadReSignInPreservesTheCommandGrantAndIdentity()
    {
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        var provider = NewProvider(transport, credentials, new InMemoryVolvoScopeStore());
        await AuthorizeCommandsAsync(provider, transport);
        var writeBefore = credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write));
        Assert.IsNotNull(writeBefore);

        transport.Set("/oauth/token", Ok("""
            {"access_token":"read-access-2","refresh_token":"read-refresh-2","expires_in":3600,
             "scope":"openid conve:commands conve:lock"}
            """));
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));
        var host = new VolvoSignInHost(provider);
        var url = host.Begin(Account);

        var result = await host.CompleteAsync(
            new Uri($"hisingen://oauth/volvo/callback?code=code-2&state={StateOf(url)}"));

        Assert.IsTrue(result.Accepted, result.Reason);
        Assert.AreEqual("read-refresh-2",
            credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        // The separately authorized command grant and the identity it is bound to survive an
        // ordinary read sign-in untouched.
        Assert.AreEqual(writeBefore,
            credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.AreEqual("subject-one",
            credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));
    }

    [TestMethod]
    public async Task AHostStateMismatchKeepsThePendingFlowForTheGenuineCallback()
    {
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        var provider = NewProvider(transport, credentials, new InMemoryVolvoScopeStore());
        var host = new VolvoSignInHost(provider);
        var url = host.Begin(Account);
        transport.Set("/oauth/token", Ok("""
            {"access_token":"access","refresh_token":"refresh","expires_in":3600}
            """));

        var forged = await host.CompleteAsync(
            new Uri("hisingen://oauth/volvo/callback?code=evil&state=bogus-state"));
        Assert.IsFalse(forged.Accepted);
        Assert.AreEqual("state-mismatch", forged.Reason);
        Assert.IsTrue(host.HasPending);

        var genuine = await host.CompleteAsync(
            new Uri($"hisingen://oauth/volvo/callback?code=code&state={StateOf(url)}"));
        Assert.IsTrue(genuine.Accepted, genuine.Reason);
        Assert.IsFalse(host.HasPending);
        Assert.AreEqual(1, transport.Calls.Count(call => call.Path == "/oauth/token"),
            "Only the genuine callback may reach the token endpoint.");
    }

    [TestMethod]
    public async Task AnExpiredHostFlowIsRefusedAndTheNextBeginPrunesIt()
    {
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        var clock = Now;
        var authority = new OAuthCallbackAuthority(() => clock);
        var provider = new VolvoProvider(
            transport, credentials,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.FromSeconds(10))),
            () => clock, fixtureMode: true, authority: authority,
            scopeStore: new InMemoryVolvoScopeStore());
        var host = new VolvoSignInHost(provider, now: () => clock);
        var url = host.Begin(Account);
        var state = StateOf(url);

        clock = clock.AddMinutes(11);
        var expired = await host.CompleteAsync(
            new Uri($"hisingen://oauth/volvo/callback?code=code&state={state}"));
        Assert.IsFalse(expired.Accepted);
        Assert.AreEqual("expired-sign-in", expired.Reason);
        Assert.IsFalse(host.HasPending);
        Assert.AreEqual(0, transport.Calls.Count);

        // Agent 3's prune runs inside the authority's Begin: the fresh request drops the
        // expired flow (and its verifier) instead of colliding with it.
        _ = host.Begin(Account);
        Assert.AreEqual(1, provider.PendingSignInCount);
        Assert.IsFalse(provider.IsSignInPending(state));
    }

    private static string StateOf(Uri url)
    {
        var value = url.Query.TrimStart('?').Split('&')
            .FirstOrDefault(part => part.StartsWith("state=", StringComparison.Ordinal));
        Assert.IsNotNull(value);
        return Uri.UnescapeDataString(value!["state=".Length..]);
    }

    [TestMethod]
    public async Task AReadSignInCannotReplaceAnotherAuthorizedIdentity()
    {
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        credentials.Write(new CredentialScope("volvo", Account, CredentialGrant.Identity), "subject-one");
        var provider = NewProvider(transport, credentials, new InMemoryVolvoScopeStore());
        var signIn = provider.BeginSignIn(Account, Redirect);
        transport.Set("/oauth/token", Ok("""
            {"access_token":"access","refresh_token":"refresh","expires_in":3600}
            """));
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-two"}"""));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            provider.CompleteSignIn($"{Redirect}?code=code&state={signIn.State}", signIn.Verifier));

        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.AreEqual("subject-one",
            credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));
    }

    [TestMethod]
    public async Task TwoPendingSignInsWithDifferentRedirectsDoNotCollide()
    {
        var transport = new FakeVolvoTransport();
        var provider = NewProvider(transport, new InMemoryCredentialStore(), new InMemoryVolvoScopeStore());
        transport.Set("/oauth/token", Ok("""
            {"access_token":"access","refresh_token":"refresh","expires_in":3600}
            """));
        const string secondRedirect = "https://example.invalid/another-callback";
        var first = provider.BeginSignIn(Account, Redirect);
        var second = provider.BeginSignIn(Account, secondRedirect);

        await provider.CompleteSignIn($"{Redirect}?code=one&state={first.State}", first.Verifier);
        await provider.CompleteSignIn($"{secondRedirect}?code=two&state={second.State}", second.Verifier);

        Assert.IsTrue(provider.ScopeRecord(Account) is not null);
    }

    [TestMethod]
    public async Task CommandListIsReusedForFifteenMinutesAndAFailureKeepsTheLastKnownNames()
    {
        var transport = new FakeVolvoTransport();
        var clock = Now;
        var provider = NewProvider(transport, new InMemoryCredentialStore(), new InMemoryVolvoScopeStore(),
            () => clock);
        var scope = new VolvoRequestScope(Account, Vin);
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"}]}"""));

        var first = await provider.DiscoverCommandsAsync(scope);
        CollectionAssert.AreEquivalent(new[] { CommandCase.Lock }, first.ToArray());

        clock = clock.AddMinutes(5);
        transport.Set("/command-list", new VolvoHttpResponse(500, null));
        var cached = await provider.DiscoverCommandsAsync(scope);
        CollectionAssert.AreEquivalent(new[] { CommandCase.Lock }, cached.ToArray());
        Assert.AreEqual(1, transport.Calls.Count(call => call.Path == "/command-list"));

        clock = clock.AddMinutes(12);
        transport.Set("/command-list", new VolvoHttpResponse(500, null));
        var stale = await provider.DiscoverCommandsAsync(scope);
        CollectionAssert.AreEquivalent(new[] { CommandCase.Lock }, stale.ToArray());
        Assert.AreEqual(2, transport.Calls.Count(call => call.Path == "/command-list"));
        Assert.IsTrue(provider.CommandListIsStale(Vin));

        transport.Set("/command-list", Ok("""{"data":[{"command":"UNLOCK"}]}"""));
        clock = clock.AddMinutes(16);
        var refreshed = await provider.DiscoverCommandsAsync(scope);
        CollectionAssert.AreEquivalent(new[] { CommandCase.Unlock }, refreshed.ToArray());
        Assert.IsFalse(provider.CommandListIsStale(Vin));
    }

    [TestMethod]
    public async Task VolvoDetailsCarryUpholsteryWeightSeatsDoorsAndProviderImages()
    {
        var transport = new FakeVolvoTransport();
        var provider = NewProvider(transport, new InMemoryCredentialStore(), new InMemoryVolvoScopeStore());
        transport.Set("/vehicles", Ok($$"""
            {"data":[{"vin":"{{Vin}}"}]}
            """));
        transport.Set($"/vehicles/{Vin}", Ok("""
            {
              "data": {
                "vin": "YV1TESTVIN0000001",
                "modelYear": 2025,
                "fuelType": "PHEV",
                "descriptions": {"model": "XC60", "upholstery": "Charcoal", "steering": "LEFT"},
                "specifications": {"driveType": "AWD", "grossWeightKg": 2450,
                                   "numberOfSeats": 5, "numberOfDoors": 5, "enginePowerKw": 145},
                "images": {
                  "exteriorImageUrl": "https://example.invalid/exterior.jpg",
                  "interiorImageUrl": "https://example.invalid/interior.jpg"
                }
              }
            }
            """));

        var cars = await provider.DiscoverAsync(new VolvoRequestScope(Account));

        var car = cars.Single();
        Assert.AreEqual("Charcoal", car.Upholstery);
        Assert.AreEqual(2450d, car.GrossWeightKg);
        Assert.AreEqual(5, car.NumberOfSeats);
        Assert.AreEqual(5, car.NumberOfDoors);
        Assert.AreEqual("LEFT", car.SteeringOrientation);
        Assert.AreEqual("https://example.invalid/exterior.jpg", car.ExteriorImageUrl);
        Assert.AreEqual("https://example.invalid/interior.jpg", car.InteriorImageUrl);

        var fleet = await new VolvoProviderAdapter(provider).DiscoverAsync(Account, CancellationToken.None);
        var registered = fleet.Single();
        Assert.AreEqual("Charcoal", registered.Build!.Upholstery);
        Assert.AreEqual(2450d, registered.Build.GrossWeightKg);
        Assert.AreEqual(5, registered.Build.NumberOfSeats);
        Assert.AreEqual(5, registered.NumberOfDoors);
        Assert.AreEqual(new Uri("https://example.invalid/exterior.jpg"), registered.ExteriorImageUri);
        Assert.AreEqual(new Uri("https://example.invalid/interior.jpg"), registered.InteriorImageUri);
    }

    [TestMethod]
    public async Task PremiumSubscriptionIsReadOnlyForPhevAndUsesItsOwnTtl()
    {
        var clock = Now;
        var transport = new FakeVolvoTransport();
        var provider = NewProvider(transport, new InMemoryCredentialStore(), new InMemoryVolvoScopeStore(),
            () => clock);
        transport.Set("/vehicles", Ok($$"""
            {"data":[{"vin":"{{Vin}}"}]}
            """));
        transport.Set($"/vehicles/{Vin}", Ok("""
            {"data":{"vin":"YV1TESTVIN0000001","fuelType":"PHEV"}}
            """));
        transport.Set("/energy", Ok("""{"data":{"batteryChargeLevel":{"value":55}}}"""));
        transport.Set("/status", Ok("""{"data":{"odometer":{"value":1234}}}"""));
        transport.Set("/voc-subscription", Ok("""{"data":{"hasPremiumSubscription":true}}"""));

        await provider.DiscoverAsync(new VolvoRequestScope(Account));
        var first = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, Vin), features: new HashSet<string>());
        Assert.AreEqual(1d, first.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey]);
        Assert.AreEqual(1, transport.Calls.Count(call => call.Path == "/voc-subscription"));

        clock = clock.AddMinutes(30);
        var second = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, Vin), features: new HashSet<string>());
        Assert.AreEqual(1d, second.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey]);
        Assert.AreEqual(1, transport.Calls.Count(call => call.Path == "/voc-subscription"),
            "A one-hour subscription TTL must not re-ask after thirty minutes.");
    }

    [TestMethod]
    public async Task NestedVocSubscriptionShapeReadsPremiumAndNonPremium()
    {
        var premium = await ReadSubscriptionAsync(
            """{"vocSubscription":{"hasPremiumSubscription":true}}""");
        Assert.AreEqual(1d, premium.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey]);

        var plain = await ReadSubscriptionAsync(
            """{"vocSubscription":{"hasPremiumSubscription":false}}""");
        Assert.AreEqual(0d, plain.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey]);
    }

    [TestMethod]
    public async Task FlatVocSubscriptionShapesReadAndFlatWinsOverNested()
    {
        var rootFlat = await ReadSubscriptionAsync("""{"hasPremiumSubscription":true}""");
        Assert.AreEqual(1d, rootFlat.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey]);

        var dataNested = await ReadSubscriptionAsync(
            """{"data":{"vocSubscription":{"hasPremiumSubscription":true}}}""");
        Assert.AreEqual(1d, dataNested.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey]);

        var both = await ReadSubscriptionAsync(
            """{"hasPremiumSubscription":false,"vocSubscription":{"hasPremiumSubscription":true}}""");
        Assert.AreEqual(0d, both.Snapshot.Values[VolvoProvider.PremiumSubscriptionKey],
            "The flat shape Windows has always read keeps precedence over the nested one.");
    }

    [TestMethod]
    public async Task AbsentVocSubscriptionStaysUnknown()
    {
        foreach (var body in new[]
        {
            """{}""",
            """{"vocSubscription":{}}""",
            """{"data":{"vocSubscription":{}}}"""
        })
        {
            var read = await ReadSubscriptionAsync(body);
            Assert.IsFalse(
                read.Snapshot.Values.TryGetValue(VolvoProvider.PremiumSubscriptionKey, out var value)
                    && value is not null,
                $"No premium flag may be invented for {body}.");
        }
    }

    private static async Task<VolvoTelemetryRead> ReadSubscriptionAsync(string subscriptionJson)
    {
        var transport = new FakeVolvoTransport();
        var provider = NewProvider(transport, new InMemoryCredentialStore(), new InMemoryVolvoScopeStore());
        transport.Set("/vehicles", Ok($$"""
            {"data":[{"vin":"{{Vin}}"}]}
            """));
        transport.Set($"/vehicles/{Vin}", Ok("""
            {"data":{"vin":"YV1TESTVIN0000001","fuelType":"PHEV"}}
            """));
        transport.Set("/energy", Ok("""{"data":{"batteryChargeLevel":{"value":55}}}"""));
        transport.Set("/status", Ok("""{"data":{"odometer":{"value":1234}}}"""));
        transport.Set("/voc-subscription", Ok(subscriptionJson));

        await provider.DiscoverAsync(new VolvoRequestScope(Account));
        return await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, Vin), features: new HashSet<string>());
    }

    [TestMethod]
    public async Task CommandStagesAnd422DetailReachTheReceipt()
    {
        var transport = new FakeVolvoTransport();
        var credentials = new InMemoryCredentialStore();
        var provider = NewProvider(transport, credentials, new InMemoryVolvoScopeStore());
        await AuthorizeCommandsAsync(provider, transport);
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"}]}"""));
        var sink = provider.CreateCommandSink();
        var scope = new TripHistoryScope("volvo", Account, Vin);
        var none = new Dictionary<string, string>();

        transport.Set("/command/lock", Ok("""{"data":{"invokeStatus":"RUNNING"}}"""));
        var accepted = await sink.SendAsync(CommandCase.Lock, scope, none, CredentialGrant.Write,
            CancellationToken.None);
        Assert.IsTrue(accepted.Accepted);
        Assert.AreEqual(ProviderCommandStage.Accepted, accepted.Stage);

        transport.Set("/command/lock", Ok("""{"data":{"invokeStatus":"COMPLETED"}}"""));
        var completed = await sink.SendAsync(CommandCase.Lock, scope, none, CredentialGrant.Write,
            CancellationToken.None);
        Assert.IsTrue(completed.Accepted);
        Assert.AreEqual(ProviderCommandStage.Completed, completed.Stage);

        transport.Set("/command/lock", new VolvoHttpResponse(422,
            """{"message":"The vehicle is busy"}"""));
        var refused = await sink.SendAsync(CommandCase.Lock, scope, none, CredentialGrant.Write,
            CancellationToken.None);
        Assert.IsFalse(refused.Accepted);
        StringAssert.Contains(refused.Error!, "The vehicle is busy");
    }

    private static async Task AuthorizeCommandsAsync(VolvoProvider provider, FakeVolvoTransport transport)
    {
        // BeginCommandSignIn reads the userinfo from the consumer grant, so establish it first.
        var signIn = provider.BeginSignIn(Account, Redirect);
        transport.Set("/oauth/token", Ok("""
            {"access_token":"read-access","refresh_token":"read-refresh","expires_in":3600}
            """));
        await provider.CompleteSignIn($"{Redirect}?code=read&state={signIn.State}", signIn.Verifier);
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));

        var command = await provider.BeginCommandSignInAsync(Account, Redirect, ["conve:lock"]);
        transport.Set("/oauth/token", Ok("""
            {"access_token":"write-access","refresh_token":"write-refresh","expires_in":3600,
             "scope":"openid conve:commands conve:lock"}
            """));
        await provider.CompleteSignIn($"{Redirect}?code=write&state={command.State}", command.Verifier);
    }

    private static VolvoProvider NewProvider(
        FakeVolvoTransport transport,
        InMemoryCredentialStore credentials,
        InMemoryVolvoScopeStore scopeStore,
        Func<DateTimeOffset>? clock = null) =>
        new(transport, credentials,
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.FromSeconds(10))),
            clock ?? (() => Now), fixtureMode: true, scopeStore: scopeStore);

    private static VolvoHttpResponse Ok(string json) => new(200, json);

    private sealed class FakeVolvoTransport : IVolvoTransport
    {
        private readonly Dictionary<string, Func<VolvoHttpResponse>> responses = new(StringComparer.Ordinal);

        public List<(string Path, IReadOnlyDictionary<string, string> Headers, string? Body)> Calls { get; } = [];

        public void Set(string path, VolvoHttpResponse response) =>
            responses[path] = () => response;

        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((path, headers, body));
            return Task.FromResult(responses.TryGetValue(path, out var response)
                ? response()
                : new VolvoHttpResponse(404, null));
        }
    }
}
