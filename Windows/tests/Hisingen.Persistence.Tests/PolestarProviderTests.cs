using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PolestarProviderTests
{
    private const string Account = "account-1";
    private const string Vin = "YSMTEST0000000001";
    private const string ReadRedirect = "https://www.polestar.com/sign-in-callback";
    private const string CommandRedirect = "https://www.polestar.com/command-callback";
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TokenLifecycle.Policy Policy = new(_ => 60, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new(PolestarProvider.ProviderName, Account, Vin);
    private static readonly CredentialScope ReadScope = new(PolestarProvider.ProviderName, Account, CredentialGrant.Read);
    private static readonly CredentialScope WriteScope = new(PolestarProvider.ProviderName, Account, CredentialGrant.Write);

    [TestMethod]
    public async Task SignInKeepsReadAndWriteGrantsSeparateAndSignOutPurgesBoth()
    {
        var store = new InMemoryCredentialStore();
        var transport = new FakeTransport((uri, body) => CommandIdentityResponse(uri) ?? TokenResponse(uri, body));
        var provider = Create(transport, store, new TokenLifecycle(Policy));

        var readRequest = provider.BeginSignIn(PolestarMode.Consumer, Account, ReadRedirect, CredentialGrant.Read);
        Assert.AreEqual(PolestarFlows.WebClientId, Query(readRequest.Url)["client_id"]);
        Assert.AreEqual(PolestarFlows.WebRedirectUri, Query(readRequest.Url)["redirect_uri"]);
        var readResult = await provider.CompleteSignIn(readRequest, Callback(readRequest, "code-read"));
        Assert.IsTrue(readResult.Accepted);
        Assert.AreEqual("refresh-code-read", store.Read(ReadScope));
        Assert.IsNull(store.Read(WriteScope));

        // A replayed callback must not mint a second grant under either slot.
        Assert.IsFalse((await provider.CompleteSignIn(readRequest, Callback(readRequest, "code-read"))).Accepted);
        Assert.AreEqual("refresh-code-read", store.Read(ReadScope));

        var commandRequest = provider.BeginSignIn(PolestarMode.Consumer, Account, CommandRedirect, CredentialGrant.Write);
        Assert.AreEqual(PolestarFlows.CommandClientId, Query(commandRequest.Url)["client_id"]);
        var commandResult = await provider.CompleteSignIn(commandRequest, Callback(commandRequest, "code-write"));
        Assert.IsTrue(commandResult.Accepted);
        Assert.AreEqual("refresh-code-read", store.Read(ReadScope));
        Assert.AreEqual("refresh-code-write", store.Read(WriteScope));
        Assert.AreEqual(0, provider.PendingSignInCount);

        provider.SignOut(Account);
        Assert.IsNull(store.Read(ReadScope));
        Assert.IsNull(store.Read(WriteScope));
        Assert.AreEqual(2, transport.Calls.Count(uri => uri.AbsolutePath == "/idp/userinfo.openid"));
    }

    [TestMethod]
    public async Task AReadOnlySignInCanUseChargeCommandsButNotInvocationCommands()
    {
        var store = new InMemoryCredentialStore();
        var transport = new FakeTransport((uri, body) => CommandIdentityResponse(uri) ?? TokenResponse(uri, body));
        var provider = Create(transport, store, new TokenLifecycle(Policy));
        var readRequest = provider.BeginSignIn(PolestarMode.Consumer, Account, ReadRedirect, CredentialGrant.Read);
        Assert.IsTrue((await provider.CompleteSignIn(readRequest, Callback(readRequest, "code-read"))).Accepted);
        Assert.IsNull(store.Read(WriteScope));

        var tokens = await provider.CommandTokensAsync(Account, needsCommandClient: false);

        Assert.IsFalse(string.IsNullOrWhiteSpace(tokens.AccessToken));
        Assert.IsNull(tokens.CommandToken,
            "Charging, timers and OTA use the ordinary session token.");
        await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            () => provider.CommandTokensAsync(Account, needsCommandClient: true));
    }

    [TestMethod]
    public async Task ACommandSignInForAnotherAccountDoesNotReplaceTheExistingGrant()
    {
        var store = new InMemoryCredentialStore();
        string[] subjects = ["same", "same", "same", "different"];
        int identity = 0;
        var transport = new FakeTransport((uri, body) =>
            CommandIdentityResponse(uri, uri.AbsolutePath == "/idp/userinfo.openid" ? subjects[identity++] : "unused")
            ?? TokenResponse(uri, body));
        var provider = Create(transport, store, new TokenLifecycle(Policy));
        var read = provider.BeginSignIn(PolestarMode.Consumer, Account, ReadRedirect, CredentialGrant.Read);
        Assert.IsTrue((await provider.CompleteSignIn(read, Callback(read, "read"))).Accepted);
        var first = provider.BeginSignIn(PolestarMode.Consumer, Account, CommandRedirect, CredentialGrant.Write);
        Assert.IsTrue((await provider.CompleteSignIn(first, Callback(first, "first"))).Accepted);
        var second = provider.BeginSignIn(PolestarMode.Consumer, Account, CommandRedirect, CredentialGrant.Write);

        var result = await provider.CompleteSignIn(second, Callback(second, "second"));

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("command-account-mismatch", result.Reason);
        Assert.AreEqual("refresh-first", store.Read(WriteScope));
        Assert.AreEqual("access-first", (await provider.CommandTokensAsync(Account, true)).CommandToken);
    }

    [TestMethod]
    public async Task AnAugmentedDiscoveryMarksConsumerCarsAsCachedWhenThePortalIsPrimary()
    {
        var transport = new FakeTransport((uri, _) =>
            CommandIdentityResponse(uri) ??
            (uri.AbsolutePath.EndsWith("/v1/vehicles", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, PortalVehiclesJson)
                : uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                    ? PolestarHttpResponse.Json(200, ConsumerCarsJson)
                    : throw new InvalidOperationException("Unmapped URI; live calls are disabled.")));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(), PolestarMode.Augmented);

        var discovery = await provider.DiscoverAsync(Vehicle);

        Assert.AreEqual(2, discovery.Cars.Count);
        var primary = discovery.Cars.Single(car => car.Vin.Value == Vin);
        Assert.AreEqual(ReadingProvenance.Observed, primary.Vin.Provenance);
        Assert.AreEqual("Polestar 2 Portal", primary.ModelName.Value);
        Assert.AreEqual(ReadingProvenance.Cached, primary.ModelName.Provenance);
        Assert.AreEqual(ReadingProvenance.Cached, discovery.Provenance["YSMTEST0000000002"]);
        Assert.IsNull(discovery.OwnerFirstName);
        // Portal list, consumer list, then the best-effort userinfo name read.
        Assert.AreEqual(4, transport.Calls.Count);
    }

    [TestMethod]
    public async Task DiscoveryCarriesGivenNameFromUserinfoToTheAdapterFleetVehicle()
    {
        var transport = new FakeTransport((uri, _) =>
            UserinfoResponse(uri, """{"sub":"fixture-account","given_name":"Anna","firstname":"Wrong"}""") ??
            (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerCarsJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled.")));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var discovery = await provider.DiscoverAsync(Vehicle);

        Assert.AreEqual("Anna", discovery.OwnerFirstName);

        var vehicles = await new PolestarProviderAdapter(provider).DiscoverAsync(Account, CancellationToken.None);
        Assert.AreEqual(2, vehicles.Count);
        Assert.IsTrue(vehicles.All(vehicle => vehicle.OwnerFirstName == "Anna"));
    }

    [TestMethod]
    public async Task DiscoveryFallsBackToFirstnameWhenGivenNameIsAbsent()
    {
        var transport = new FakeTransport((uri, _) =>
            UserinfoResponse(uri, """{"sub":"fixture-account","firstname":"Freya"}""") ??
            (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerCarsJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled.")));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var discovery = await provider.DiscoverAsync(Vehicle);

        Assert.AreEqual("Freya", discovery.OwnerFirstName);
    }

    [TestMethod]
    public async Task DiscoveryOwnerFirstNameStaysNullWhenUserinfoReportsNoName()
    {
        var transport = new FakeTransport((uri, _) =>
            CommandIdentityResponse(uri) ??
            (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerCarsJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled.")));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var discovery = await provider.DiscoverAsync(Vehicle);
        var vehicles = await new PolestarProviderAdapter(provider).DiscoverAsync(Account, CancellationToken.None);

        Assert.IsNull(discovery.OwnerFirstName);
        Assert.IsTrue(vehicles.All(vehicle => vehicle.OwnerFirstName is null));
    }

    [TestMethod]
    public async Task ConsumerTelemetryDecodesGraphQLWithoutAnyInventedGrpcCall()
    {
        var transport = new FakeTransport((uri, _) =>
            uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerTelemetryJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled."));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var result = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(340d, result.Values["range"]);
        Assert.AreEqual(42_150.8d, result.Values["odometer"]);
        CollectionAssert.Contains(result.Missing.ToArray(), "targetSoc");
        Assert.AreEqual(ReadingProvenance.Observed, result.Provenance["battery"]);
        Assert.IsFalse(result.QuotaExhausted);
        Assert.AreEqual(1, transport.Calls.Count);
        Assert.IsFalse(transport.Calls.Any(uri => uri.AbsolutePath.Contains("grpc", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task PortalTelemetryUsesThePortalChannelAsObserved()
    {
        var transport = new FakeTransport((uri, _) => PortalResponse(uri));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(), PolestarMode.DataPortal);

        var result = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(42_150.8d, result.Values["odometer"]);
        Assert.AreEqual(ReadingProvenance.Observed, result.Provenance["battery"]);
        Assert.AreEqual(ReadingProvenance.Observed, result.Provenance["odometer"]);
        CollectionAssert.DoesNotContain(result.Missing.ToArray(), "battery");
        Assert.AreEqual(2, transport.Calls.Count);
    }

    [TestMethod]
    public async Task AugmentedTelemetryKeepsPortalValuesObservedAndConsumerOverlaysCached()
    {
        var transport = new FakeTransport((uri, _) =>
        {
            if (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, ConsumerOverlayTelemetryJson);
            }

            if (uri.AbsolutePath.Contains("/data-portal/", StringComparison.Ordinal))
            {
                return PortalResponse(uri);
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        });
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(), PolestarMode.Augmented);

        var result = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(ReadingProvenance.Observed, result.Provenance["battery"]);
        Assert.AreEqual(48_500d, result.Values["chargingPowerWatts"]);
        CollectionAssert.Contains(result.Missing.ToArray(), "targetSoc");
        Assert.IsFalse(transport.Calls.Any(uri => uri.AbsolutePath.Contains("grpc", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AQuotaExhaustedResponsePreservesPreviouslyObservedValues()
    {
        var quotaExhausted = false;
        var transport = new FakeTransport((uri, _) => quotaExhausted
            ? PolestarHttpResponse.Json(429, "{\"error\":\"quota\"}")
            : PortalResponse(uri));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(), PolestarMode.DataPortal);

        var first = await provider.ReadTelemetryAsync(Vehicle);
        Assert.IsFalse(first.QuotaExhausted);

        quotaExhausted = true;
        var second = await provider.ReadTelemetryAsync(Vehicle);
        Assert.IsTrue(second.QuotaExhausted);
        Assert.AreEqual(first.Values["battery"], second.Values["battery"]);
        Assert.AreEqual(first.Values["odometer"], second.Values["odometer"]);
        Assert.AreEqual(first.FetchedAt, second.FetchedAt);
        Assert.AreEqual(ReadingProvenance.Observed, second.Provenance["battery"]);
        CollectionAssert.AreEqual(first.Missing.ToArray(), second.Missing.ToArray());

        quotaExhausted = false;
        var recovered = await provider.ReadTelemetryAsync(Vehicle);
        Assert.IsFalse(recovered.QuotaExhausted);
        Assert.AreEqual(78.5d, recovered.Values["battery"]);
    }

    [TestMethod]
    public async Task AnErrorResponseThrowsInsteadOfPublishingValues()
    {
        var transport = new FakeTransport((_, _) => PolestarHttpResponse.Json(500, "{\"error\":\"server\"}"));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(), PolestarMode.DataPortal);

        await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            async () => await provider.ReadTelemetryAsync(Vehicle));
        Assert.AreEqual(2, transport.Calls.Count, "Both core requests are already in flight when the first fails.");
    }

    [TestMethod]
    public async Task AnOversizedGrpcBodyCannotFailGraphQLTelemetry()
    {
        // No gRPC request is made any more (the former path was invented), so nothing can reject
        // the frame and the GraphQL result is published.
        var transport = new FakeTransport((uri, _) =>
            uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerTelemetryJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled."));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var result = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, result.Values["battery"]);
        Assert.AreEqual(1, transport.Calls.Count);
    }

    [TestMethod]
    public async Task ASignOutDuringTheTokenExchangeCannotRestoreTheGrants()
    {
        var store = new InMemoryCredentialStore();
        var tokens = new TokenLifecycle(Policy);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<PolestarHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new FakeTransport(async (uri, _) =>
        {
            if (!uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
            }

            entered.TrySetResult(true);
            return await release.Task.ConfigureAwait(false);
        });
        var provider = Create(transport, store, tokens);
        var request = provider.BeginSignIn(PolestarMode.Consumer, Account, ReadRedirect, CredentialGrant.Read);

        var completing = provider.CompleteSignInAsync(request, Callback(request, "code-race"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        provider.SignOut(Account);
        release.SetResult(PolestarHttpResponse.Json(200, JsonSerializer.Serialize(new
        {
            access_token = "access-race",
            refresh_token = "refresh-race",
            expires_in = 3600
        })));

        var result = await completing;
        Assert.IsFalse(result.Accepted);
        Assert.IsNull(store.Read(ReadScope));
        Assert.IsNull(store.Read(WriteScope));
        Assert.IsNull(tokens.AccessToken);
    }

    [TestMethod]
    public void BeginSignInAcceptsTheRealCommandRedirectWithItsApprovedHost()
    {
        var transport = new FakeTransport((_, _) => PolestarHttpResponse.Json(200, "{}"));
        var provider = Create(transport, new InMemoryCredentialStore(), new TokenLifecycle(Policy));

        var request = provider.BeginSignIn(
            PolestarMode.Consumer, Account, PolestarFlows.CommandRedirectUri, CredentialGrant.Write);

        Assert.AreEqual(PolestarFlows.CommandClientId, Query(request.Url)["client_id"]);
        Assert.AreEqual(PolestarFlows.CommandRedirectUri, Query(request.Url)["redirect_uri"]);
        Assert.AreEqual(CredentialGrant.Write, request.Request.Grant);
        Assert.AreEqual(0, transport.Calls.Count);
    }

    [TestMethod]
    public async Task ReadAndWriteGrantsStayIsolatedAcrossLifecyclesAndStorage()
    {
        var store = new InMemoryCredentialStore();
        var readTokens = new TokenLifecycle(Policy);
        var writeTokens = new TokenLifecycle(Policy);
        var transport = new FakeTransport((uri, body) => CommandIdentityResponse(uri) ??
            (uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)
                ? TokenResponse(uri, body)
                : PortalResponse(uri)));
        var provider = Create(transport, store, readTokens, PolestarMode.DataPortal, writeTokens);

        var readRequest = provider.BeginSignIn(PolestarMode.Consumer, Account, ReadRedirect, CredentialGrant.Read);
        Assert.IsTrue((await provider.CompleteSignIn(readRequest, Callback(readRequest, "code-read"))).Accepted);
        var commandRequest = provider.BeginSignIn(PolestarMode.Consumer, Account, CommandRedirect, CredentialGrant.Write);
        Assert.IsTrue((await provider.CompleteSignIn(commandRequest, Callback(commandRequest, "code-write"))).Accepted);

        Assert.AreEqual("access-code-read", readTokens.AccessToken);
        Assert.AreEqual("access-code-write", writeTokens.AccessToken);
        Assert.AreEqual("refresh-code-read", readTokens.RefreshToken);
        Assert.AreEqual("refresh-code-write", writeTokens.RefreshToken);
        Assert.AreEqual("refresh-code-read", store.Read(ReadScope));
        Assert.AreEqual("refresh-code-write", store.Read(WriteScope));

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);
        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual("Bearer access-code-read", transport.Headers.Last()["Authorization"]);
    }

    [TestMethod]
    public async Task AnExpiredReadTokenIsRenewedBeforeTelemetryIsRead()
    {
        var clock = Now;
        var store = new InMemoryCredentialStore();
        var readTokens = new TokenLifecycle(Policy);
        readTokens.Adopt(new TokenLifecycle.Grant("expired-access", "refresh-expired", 1), Now);
        var transport = new FakeTransport((uri, body) =>
            uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)
                ? TokenResponse(uri, body)
                : PortalResponse(uri));
        var provider = Create(transport, store, readTokens, PolestarMode.DataPortal, clock: () => clock);
        clock = Now.AddMinutes(2);

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual("refreshed-refresh-expired", readTokens.AccessToken);
        Assert.AreEqual(1, transport.Calls.Count(uri => uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)));
        Assert.AreEqual("Bearer refreshed-refresh-expired", transport.Headers.Last()["Authorization"]);
    }

    [TestMethod]
    public async Task ARefusedReadTokenIsRenewedAndTheTelemetryReadIsRetried()
    {
        var store = new InMemoryCredentialStore();
        var readTokens = new TokenLifecycle(Policy);
        readTokens.Adopt(new TokenLifecycle.Grant("stale-access", "refresh-stale", 3600), Now);
        var firstBattery = true;
        var transport = new FakeTransport((uri, body) =>
        {
            if (uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
            {
                return TokenResponse(uri, body);
            }

            if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal) && firstBattery)
            {
                firstBattery = false;
                return PolestarHttpResponse.Json(401, "{\"error\":\"invalid_token\"}");
            }

            return PortalResponse(uri);
        });
        var provider = Create(transport, store, readTokens, PolestarMode.DataPortal);

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual("refreshed-refresh-stale", readTokens.AccessToken);
        Assert.AreEqual(1, transport.Calls.Count(uri => uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)));
        Assert.IsTrue(transport.Headers.Any(headers =>
            headers.TryGetValue("Authorization", out var value) && value == "Bearer stale-access"));
        Assert.AreEqual("Bearer refreshed-refresh-stale", transport.Headers.Last()["Authorization"]);
    }

    [TestMethod]
    public async Task AForbiddenPortalReadRenewsTheTokenAndReplaysTheRead()
    {
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant("stale-forbidden", "refresh-forbidden", 3600), Now);
        var firstBattery = true;
        var transport = new FakeTransport((uri, body) =>
        {
            if (uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
            {
                return TokenResponse(uri, body);
            }

            if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal) && firstBattery)
            {
                firstBattery = false;
                return PolestarHttpResponse.Json(403, "{\"error\":\"forbidden\"}");
            }

            return PortalResponse(uri);
        });
        var provider = Create(transport, new InMemoryCredentialStore(), tokens, PolestarMode.DataPortal);

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual("refreshed-refresh-forbidden", tokens.AccessToken);
        Assert.AreEqual(1, transport.Calls.Count(uri => uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)));
        Assert.AreEqual(2, transport.Calls.Count(uri => uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ASecondForbiddenPortalReadFailsWith403()
    {
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant("stale-forbidden", "refresh-forbidden", 3600), Now);
        var transport = new FakeTransport((uri, body) => uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal)
            ? TokenResponse(uri, body)
            : PolestarHttpResponse.Json(403, "{\"error\":\"forbidden\"}"));
        var provider = Create(transport, new InMemoryCredentialStore(), tokens, PolestarMode.DataPortal);

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            async () => await provider.ReadTelemetryAsync(Vehicle));

        Assert.AreEqual(403, failure.StatusCode);
        Assert.AreEqual("refreshed-refresh-forbidden", tokens.AccessToken);
    }

    [TestMethod]
    public async Task AForbiddenGraphQLReadRenewsTheTokenAndReplaysTheRead()
    {
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant("stale-graphql", "refresh-graphql", 3600), Now);
        var challenged = false;
        var transport = new FakeTransport((uri, body) =>
        {
            if (uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
            {
                return TokenResponse(uri, body);
            }

            if (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal))
            {
                if (!challenged)
                {
                    challenged = true;
                    return PolestarHttpResponse.Json(403, "{\"error\":\"forbidden\"}");
                }

                return PolestarHttpResponse.Json(200, ConsumerTelemetryJson);
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        });
        var provider = Create(transport, new InMemoryCredentialStore(), tokens);

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual("refreshed-refresh-graphql", tokens.AccessToken);
        Assert.AreEqual(2, transport.Calls.Count(uri =>
            uri.AbsolutePath.EndsWith("/mystar-v2/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AForbiddenConsumerDiscoveryRenewsTheTokenAndReplaysTheList()
    {
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant("stale-discovery", "refresh-discovery", 3600), Now);
        var challenged = false;
        var transport = new FakeTransport((uri, body) =>
        {
            if (uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
            {
                return TokenResponse(uri, body);
            }

            if (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal))
            {
                if (!challenged)
                {
                    challenged = true;
                    return PolestarHttpResponse.Json(403, "{\"error\":\"forbidden\"}");
                }

                return PolestarHttpResponse.Json(200, ConsumerCarsJson);
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        });
        var provider = Create(transport, new InMemoryCredentialStore(), tokens);

        var discovery = await provider.DiscoverAsync(Vehicle);

        Assert.AreEqual(2, discovery.Cars.Count);
        Assert.AreEqual("refreshed-refresh-discovery", tokens.AccessToken);
        Assert.AreEqual(2, transport.Calls.Count(uri =>
            uri.AbsolutePath.EndsWith("/mystar-v2/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task DataPortalFeaturePlanSkipsDomainsNoEnabledFeatureUses()
    {
        var transport = new FakeTransport((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith("/telemetry/location", StringComparison.Ordinal)
                || uri.AbsolutePath.EndsWith("/charging/charge-locations", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, "{\"data\":{\"vin\":\"YSMTEST0000000001\"}}");
            }

            throw new InvalidOperationException("The feature plan should skip this domain.");
        });
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(), PolestarMode.DataPortal);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleLocation) };

        await provider.ReadTelemetryAsync(Vehicle, default, features);

        // A location read also serves the saved charge locations, matching the macOS bundle.
        Assert.AreEqual(2, transport.Calls.Count);
        Assert.IsTrue(transport.Calls.Any(uri => uri.AbsolutePath.EndsWith("/telemetry/location", StringComparison.Ordinal)));
        Assert.IsTrue(transport.Calls.Any(uri => uri.AbsolutePath.EndsWith("/charging/charge-locations", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ThePortalQuotaSnapshotSurvivesANewProviderInstance()
    {
        PolestarQuotaBudgetState? saved = null;
        var quota = new PolestarQuotaBudget();
        var transport = new FakeTransport((uri, _) => PortalResponse(uri));
        var provider = new PolestarProvider(
            transport, new InMemoryCredentialStore(), AdoptedTokens(), () => Now,
            PolestarMode.DataPortal, quota: quota, persistQuota: state => saved = state);

        await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(2, quota.UsedCalls);
        Assert.IsNotNull(saved);
        Assert.AreEqual(2, saved!.Value.UsedCalls);

        var restored = new PolestarQuotaBudget(saved.Value);
        var restarted = new PolestarProvider(
            transport, new InMemoryCredentialStore(), AdoptedTokens(), () => Now,
            PolestarMode.DataPortal, quota: restored);
        await restarted.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(4, restored.UsedCalls, "The restarted provider continues the day's spend.");
    }

    [TestMethod]
    public async Task A429OnOneDomainAppliesOtherDomainsAndPreservesTheBlockedValue()
    {
        var clock = Now;
        var quota = new PolestarQuotaBudget();
        var odometerMeters = 42_150_800;
        var throttleBattery = false;
        var transport = new FakeTransport((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return throttleBattery
                    ? PolestarHttpResponse.Json(429, "{\"error\":\"quota\"}", 30)
                    : PolestarHttpResponse.Json(200, PortalBatteryJson);
            }

            if (uri.AbsolutePath.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                return PolestarHttpResponse.Json(200, JsonSerializer.Serialize(
                    new { data = new { vin = Vin, odometerMeters } }));
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        });
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens(),
            PolestarMode.DataPortal, clock: () => clock, quota: quota);

        var first = await provider.ReadTelemetryAsync(Vehicle);
        Assert.AreEqual(78.5d, first.Values["battery"]);
        Assert.AreEqual(42_150.8d, first.Values["odometer"]);

        throttleBattery = true;
        odometerMeters = 42_200_000;
        var second = await provider.ReadTelemetryAsync(Vehicle);
        Assert.IsTrue(second.QuotaExhausted);
        Assert.AreEqual(78.5d, second.Values["battery"], "A blocked domain keeps its previous reading.");
        Assert.AreEqual(ReadingProvenance.Observed, second.Provenance["battery"]);
        Assert.AreEqual(42_200d, second.Values["odometer"], "The answering domain still applies.");
        Assert.IsNotNull(quota.RetryAfterUntil);

        var callsBeforeBlocked = transport.Calls.Count;
        var blocked = await provider.ReadTelemetryAsync(Vehicle);
        Assert.IsTrue(blocked.QuotaExhausted);
        Assert.AreEqual(callsBeforeBlocked, transport.Calls.Count, "A captured Retry-After stops the hard limit.");
        Assert.AreEqual(78.5d, blocked.Values["battery"]);

        clock = Now.AddSeconds(31);
        throttleBattery = false;
        var recovered = await provider.ReadTelemetryAsync(Vehicle);
        Assert.IsFalse(recovered.QuotaExhausted);
        Assert.AreEqual(78.5d, recovered.Values["battery"]);
    }

    [TestMethod]
    public async Task GraphQLPartialErrorsPublishDecodedFieldsAndAWarning()
    {
        var transport = new FakeTransport((uri, _) =>
            uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerTelemetryPartialJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled."));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual(ReadingProvenance.Observed, snapshot.Provenance["battery"]);
        Assert.IsTrue(snapshot.Warnings.Any(warning =>
            warning.StartsWith("partial:", StringComparison.Ordinal)
            && warning.Contains("FORBIDDEN", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ARootGraphQLAuthErrorRenewsTheTokenOnceAndReplaysTheRead()
    {
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant("stale-auth", "refresh-auth", 3600), Now);
        var challenged = false;
        var transport = new FakeTransport((uri, body) =>
        {
            if (uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
            {
                return TokenResponse(uri, body);
            }

            if (uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal))
            {
                if (!challenged)
                {
                    challenged = true;
                    return PolestarHttpResponse.Json(200, RootAuthErrorJson);
                }

                return PolestarHttpResponse.Json(200, ConsumerTelemetryJson);
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        });
        var provider = Create(transport, new InMemoryCredentialStore(), tokens);

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual("refreshed-refresh-auth", tokens.AccessToken);
        Assert.AreEqual(2, transport.Calls.Count(uri =>
            uri.AbsolutePath.EndsWith("/mystar-v2/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task GrpcStatusFramesAreNeverRequestedSoTheyCannotFailTelemetry()
    {
        // The former gRPC trailer checks ran against an invented endpoint. With that call removed,
        // no gRPC status can reach the telemetry path, and GraphQL alone decides the result.
        var transport = new FakeTransport((uri, _) =>
            uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, ConsumerTelemetryJson)
                : throw new InvalidOperationException("Unmapped URI; live calls are disabled."));
        var provider = Create(transport, new InMemoryCredentialStore(), AdoptedTokens());

        var snapshot = await provider.ReadTelemetryAsync(Vehicle);

        Assert.AreEqual(78.5d, snapshot.Values["battery"]);
        Assert.AreEqual(1, transport.Calls.Count);
    }

    [TestMethod]
    public async Task EveryRotationIsStoredAndTheNextRefreshPresentsIt()
    {
        var store = new InMemoryCredentialStore();
        store.Write(ReadScope, "refresh-0");
        var presented = new List<string>();
        var clock = Now;
        var provider = Create(RotatingTransport(presented), store, new TokenLifecycle(Policy), clock: () => clock);

        await provider.ReadTelemetryAsync(Vehicle);
        Assert.AreEqual("refresh-1", store.Read(ReadScope));
        clock = clock.AddHours(2);
        await provider.ReadTelemetryAsync(Vehicle);

        CollectionAssert.AreEqual(new[] { "refresh-0", "refresh-1" }, presented);
        Assert.AreEqual("refresh-2", store.Read(ReadScope));
    }

    [TestMethod]
    public async Task ARestartPresentsTheRotatedToken()
    {
        var store = new InMemoryCredentialStore();
        store.Write(ReadScope, "refresh-0");
        var presented = new List<string>();
        var transport = RotatingTransport(presented);

        await Create(transport, store, new TokenLifecycle(Policy)).ReadTelemetryAsync(Vehicle);
        await Create(transport, store, new TokenLifecycle(Policy)).ReadTelemetryAsync(Vehicle);

        CollectionAssert.AreEqual(new[] { "refresh-0", "refresh-1" }, presented);
    }

    [TestMethod]
    public async Task ARotationThatCannotBeStoredIsStillPresentedNext()
    {
        var store = new FailingStore();
        store.Write(ReadScope, "refresh-0");
        store.FailWrites = true;
        var presented = new List<string>();
        var clock = Now;
        var provider = Create(RotatingTransport(presented), store, new TokenLifecycle(Policy), clock: () => clock);

        await provider.ReadTelemetryAsync(Vehicle);
        store.FailWrites = false;
        clock = clock.AddHours(2);
        await provider.ReadTelemetryAsync(Vehicle);

        CollectionAssert.AreEqual(new[] { "refresh-0", "refresh-1" }, presented);
        Assert.AreEqual("refresh-2", store.Read(ReadScope));
    }

    [TestMethod]
    public async Task ASignOutDuringARefreshDoesNotStoreTheRotatedToken()
    {
        var store = new InMemoryCredentialStore();
        store.Write(ReadScope, "refresh-0");
        PolestarProvider? provider = null;
        var transport = new FakeTransport((uri, body) =>
        {
            provider!.SignOut(Account);
            return TokenResponse(uri, body);
        });
        provider = Create(transport, store, new TokenLifecycle(Policy));

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.ReadTelemetryAsync(Vehicle));

        Assert.IsNull(store.Read(ReadScope));
    }

    private static FakeTransport RotatingTransport(List<string> presented) => new((uri, body) =>
    {
        if (!uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, ConsumerTelemetryJson);
        }

        presented.Add(Field(body, "refresh_token")!);
        return PolestarHttpResponse.Json(200, JsonSerializer.Serialize(new
        {
            access_token = $"access-{presented.Count}",
            refresh_token = $"refresh-{presented.Count}",
            expires_in = 3600
        }));
    });

    private sealed class FailingStore : IProtectedCredentialStore
    {
        private readonly InMemoryCredentialStore inner = new();

        public bool FailWrites { get; set; }

        public void Write(CredentialScope scope, string secret)
        {
            if (FailWrites)
            {
                throw new IOException("store unavailable");
            }

            inner.Write(scope, secret);
        }

        public string? Read(CredentialScope scope) => inner.Read(scope);

        public bool Delete(CredentialScope scope) => inner.Delete(scope);

        public int DeleteAccount(string provider, string accountId) => inner.DeleteAccount(provider, accountId);
    }

    private static PolestarProvider Create(
        FakeTransport transport,
        IProtectedCredentialStore store,
        TokenLifecycle tokens,
        PolestarMode mode = PolestarMode.Consumer,
        TokenLifecycle? commandTokens = null,
        Func<DateTimeOffset>? clock = null,
        PolestarQuotaBudget? quota = null) =>
        new(transport, store, tokens, clock ?? (() => Now), mode,
            commandTokens: commandTokens, quota: quota);

    private static TokenLifecycle AdoptedTokens()
    {
        var tokens = new TokenLifecycle(Policy);
        tokens.Adopt(new TokenLifecycle.Grant("access-1", null, 3600), Now);
        return tokens;
    }

    private static PolestarHttpResponse? CommandIdentityResponse(Uri uri, string subject = "fixture-account") =>
        uri.AbsolutePath switch
        {
            "/.well-known/openid-configuration" => PolestarHttpResponse.Json(200,
                """{"userinfo_endpoint":"https://polestarid.eu.polestar.com/idp/userinfo.openid"}"""),
            "/idp/userinfo.openid" => PolestarHttpResponse.Json(200, JsonSerializer.Serialize(new { sub = subject })),
            _ => null
        };

    private static PolestarHttpResponse? UserinfoResponse(Uri uri, string userinfoJson) =>
        uri.AbsolutePath switch
        {
            "/.well-known/openid-configuration" => PolestarHttpResponse.Json(200,
                """{"userinfo_endpoint":"https://polestarid.eu.polestar.com/idp/userinfo.openid"}"""),
            "/idp/userinfo.openid" => PolestarHttpResponse.Json(200, userinfoJson),
            _ => null
        };

    private static PolestarHttpResponse TokenResponse(Uri uri, string? body)
    {
        if (!uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        }

        var code = Field(body, "code");
        var refresh = Field(body, "refresh_token");
        var access = code is null ? $"refreshed-{refresh}" : $"access-{code}";
        var rotated = code is null ? refresh : $"refresh-{code}";
        return PolestarHttpResponse.Json(200, JsonSerializer.Serialize(new
        {
            access_token = access,
            refresh_token = rotated,
            expires_in = 3600
        }));
    }

    private static PolestarHttpResponse PortalResponse(Uri uri)
    {
        if (uri.AbsolutePath.EndsWith("/telemetry/battery", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, PortalBatteryJson);
        }

        if (uri.AbsolutePath.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
        {
            return PolestarHttpResponse.Json(200, PortalOdometerJson);
        }

        throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
    }

    private static string? Field(string? body, string key)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        foreach (var segment in body.Split('&'))
        {
            var pair = segment.Split('=', 2);
            if (pair.Length == 2 && pair[0] == key)
            {
                return Uri.UnescapeDataString(pair[1]);
            }
        }

        return null;
    }

    private static Uri Callback(PolestarSignInRequest request, string code) =>
        new($"{request.Request.RedirectUri}?code={code}&state={Uri.EscapeDataString(request.Request.State)}");

    private static System.Collections.Specialized.NameValueCollection Query(Uri uri) =>
        System.Web.HttpUtility.ParseQueryString(uri.Query);

    private static byte[] Frame(string json)
    {
        var message = Encoding.UTF8.GetBytes(json);
        var frame = new byte[GrpcFrameDecoder.PrefixLength + message.Length];
        frame[0] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(frame, GrpcFrameDecoder.PrefixLength);
        return frame;
    }

    private static byte[] Frame(byte flags, byte[] message)
    {
        var frame = new byte[GrpcFrameDecoder.PrefixLength + message.Length];
        frame[0] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(frame, GrpcFrameDecoder.PrefixLength);
        return frame;
    }

    private static byte[] Joined(params byte[][] parts)
    {
        var joined = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(joined, offset);
            offset += part.Length;
        }

        return joined;
    }

    private static byte[] OversizedFrame()
    {
        var frame = new byte[GrpcFrameDecoder.PrefixLength];
        frame[0] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), GrpcFrameDecoder.MaxFrameBytes + 1);
        return frame;
    }

    // Only the portal-owned VIN is listed here; the second VIN exists solely in the consumer
    // discovery response so the augmented merge has a genuinely cached-only car to assert.
    private const string PortalVehiclesJson = """
        {"data":["YSMTEST0000000001"],"meta":{"count":1}}
        """;

    private const string ConsumerCarsJson = """
        {"data":{"getConsumerCarsV2":[
          {"vin":"YSMTEST0000000001","internalVehicleIdentifier":"internal-1",
           "modelName":"Polestar 2 Portal","modelYear":2024,"registrationNo":"ABC123",
           "pno34":"pno-1","structureWeek":"202418"},
          {"vin":"YSMTEST0000000002","internalVehicleIdentifier":"internal-2",
           "modelName":"Polestar 3 Consumer","modelYear":2025,"registrationNo":null,
           "pno34":null,"structureWeek":null}
        ]}}
        """;

    private const string ConsumerTelemetryJson = """
        {"data":{"carTelematicsV2":[{"vin":"YSMTEST0000000001",
          "battery":[{"vin":"YSMTEST0000000001","batteryChargeLevelPercentage":78.5,
                      "estimatedDistanceToEmptyKm":340,"chargingPowerWatts":9000}],
          "odometer":[{"vin":"YSMTEST0000000001","odometerMeters":42150800}]}]}}
        """;

    private const string ConsumerOverlayTelemetryJson = """
        {"data":{"carTelematicsV2":[{"vin":"YSMTEST0000000001",
          "battery":[{"vin":"YSMTEST0000000001","batteryChargeLevelPercentage":10,
                      "estimatedDistanceToEmptyKm":50,"chargingPowerWatts":9000}],
          "odometer":[{"vin":"YSMTEST0000000001","odometerMeters":1000}]}]}}
        """;

    private const string ConsumerTelemetryPartialJson = """
        {"data":{"carTelematicsV2":[{"vin":"YSMTEST0000000001",
          "battery":[{"vin":"YSMTEST0000000001","batteryChargeLevelPercentage":78.5,
                      "estimatedDistanceToEmptyKm":340,"chargingPowerWatts":9000}],
          "odometer":[{"vin":"YSMTEST0000000001","odometerMeters":42150800}]}]},
         "errors":[{"message":"field restricted","path":["battery"],"code":"FORBIDDEN"}]}
        """;

    private const string RootAuthErrorJson = """
        {"errors":[{"message":"invalid token","extensions":{"code":"UNAUTHENTICATED"}}]}
        """;

    // The gRPC message is a sanitized JSON document so the bounded frame can be checked in a
    // deterministic test without a protobuf runtime or a wire connection.
    private const string GrpcTelemetryJson = """
        {"targetSocPercentage":80}
        """;

    private const string PortalBatteryJson = """
        {"data":{"vin":"YSMTEST0000000001","batteryChargeLevelPercentage":78.5,
                 "estimatedDistanceToEmptyKm":340,"chargingPowerWatts":48500,
                 "chargingStatusV2":"FAST_CHARGING"},
         "meta":{"vin":"YSMTEST0000000001","domain":"battery"}}
        """;

    private const string PortalOdometerJson = """
        {"data":{"vin":"YSMTEST0000000001","odometerMeters":42150800},
         "meta":{"vin":"YSMTEST0000000001","domain":"odometer"}}
        """;

    private sealed class FakeTransport : IPolestarTransport
    {
        private readonly Func<Uri, string?, Task<PolestarHttpResponse>> respond;

        public FakeTransport(Func<Uri, string?, PolestarHttpResponse> respond)
            : this((uri, body) => Task.FromResult(respond(uri, body)))
        {
        }

        public FakeTransport(Func<Uri, string?, Task<PolestarHttpResponse>> respond)
        {
            this.respond = respond ?? throw new ArgumentNullException(nameof(respond));
        }

        public List<Uri> Calls { get; } = [];

        public List<IReadOnlyDictionary<string, string>> Headers { get; } = [];

        public async Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(uri);
            Headers.Add(headers);
            return await respond(uri, body).ConfigureAwait(false);
        }
    }
}
