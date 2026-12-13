using System.Web;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VolvoProviderTests
{
    private const string Account = "account-1";
    private const string Redirect = "http://127.0.0.1:49152/callback";
    private const string FixtureVin = "YV1FIXTURE0000001";

    private const string TokenJson = """
        {
          "access_token": "fixture-access-token-not-real",
          "refresh_token": "fixture-refresh-token-not-real",
          "expires_in": 3600,
          "token_type": "Bearer",
          "scope": "openid conve:vehicle_relation energy:state:read"
        }
        """;

    private const string VehicleListJson = """
        {
          "data": [
            { "vin": "YV1FIXTURE0000001" },
            { "vin": "YV1FIXTURE0000002" },
            { "vin": "YV1FIXTURE0000003" },
            { "vin": "YV1FIXTURE0000004" },
            { "vin": "YV1FIXTURE0000005" }
          ]
        }
        """;

    private const string BevDetailsJson = """
        {
          "data": {
            "vin": "YV1FIXTURE0000001",
            "modelYear": 2024,
            "fuelType": "ELECTRIC",
            "batteryCapacityKWH": 64.0,
            "gearbox": "AUTOMATIC",
            "externalColours": [{ "name": "Fixture Blue" }],
            "specifications": { "enginePowerKw": 200 },
            "descriptions": { "model": "EX30", "upholstery": "Fixture Textile", "steering": "LEFT" },
            "images": {
              "exteriorImageUrl": "https://images.example.invalid/exterior.jpg",
              "interiorImageUrl": "https://images.example.invalid/interior.jpg"
            },
            "capabilities": { "batteryChargeLevel": { "isSupported": true } }
          }
        }
        """;

    private const string PhevDetailsJson = """
        {
          "data": {
            "vin": "YV1FIXTURE0000002",
            "modelYear": 2023,
            "fuelType": "PETROL/ELECTRIC",
            "batteryCapacityKWH": 18.8,
            "descriptions": { "model": "XC60" },
            "capabilities": {
              "batteryChargeLevel": { "isSupported": true },
              "electricRange": { "isSupported": false }
            }
          }
        }
        """;

    private const string IceDetailsJson = """
        {
          "data": {
            "vin": "YV1FIXTURE0000003",
            "modelYear": 2019,
            "fuelType": "DIESEL",
            "descriptions": { "model": "XC90" }
          }
        }
        """;

    private const string PartialDetailsJson = """
        { "vin": "YV1FIXTURE0000004", "modelYear": 2025, "fuelType": "PETROL MHEV" }
        """;

    private const string UnknownDetailsJson = """
        {
          "data": {
            "vin": "YV1FIXTURE0000005",
            "modelYear": 2027,
            "fuelType": "HYDROGEN_FUTURE",
            "descriptions": { "model": "Concept Recharge X", "someNewFieldNotModeledYet": "unrecognized-value" },
            "someTopLevelFieldNotModeledYet": { "nested": true, "array": [1, 2, 3] }
          }
        }
        """;

    private const string EnergyJson = """
        {
          "data": {
            "batteryChargeLevel": { "value": 68.0, "unit": "percentage", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" },
            "electricRange": { "value": 210, "unit": "km", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" },
            "chargingStatus": { "value": "CHARGING", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" },
            "chargingPower": { "value": 7400, "unit": "watts", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" },
            "chargingCurrentLimit": { "value": 16.0, "unit": "ampere", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" },
            "targetBatteryChargeLevel": { "value": 90, "unit": "percentage", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" },
            "estimatedChargingTimeToTargetBatteryChargeLevel": { "value": 95, "unit": "minutes", "status": "OK", "updatedAt": "2026-08-15T09:30:00Z" }
          }
        }
        """;

    private const string PartialEnergyJson = """
        {
          "data": {
            "batteryChargeLevel": { "value": 68.0, "status": "ERROR", "unavailableReason": "not reporting" },
            "chargingStatus": { "value": "CHARGING", "status": "OK" },
            "chargingPower": { "value": 7400, "status": "OK" },
            "chargingCurrentLimit": { "value": 16.0, "status": "OK" },
            "targetBatteryChargeLevel": { "value": 90, "status": "OK" },
            "estimatedChargingTimeToTargetBatteryChargeLevel": { "value": 95, "status": "OK" }
          }
        }
        """;

    private const string StatusJson = """
        {
          "data": {
            "engineStatus": { "value": "STOPPED", "status": "OK" },
            "availabilityStatus": { "value": true, "status": "OK" },
            "odometer": { "value": 42317, "unit": "km", "status": "OK" },
            "fuelLevelPercent": { "value": 42.0, "unit": "percentage", "status": "OK" },
            "speed": { "value": 10, "unit": "mph", "status": "OK" }
          }
        }
        """;

    // The shape of Tests/HisingenTests/Fixtures/volvo-command-accessibility.json.
    private const string RealAvailabilityJson = """
        {
          "data": {
            "availabilityStatus": {
              "value": "UNAVAILABLE",
              "unavailableReason": "POWER_SAVING_MODE",
              "timestamp": "2026-08-15T09:00:00Z"
            }
          }
        }
        """;

    private const string UnitEnergyJson = """
        {
          "data": {
            "batteryChargeLevel": { "value": 68.0, "unit": "percentage", "status": "OK" },
            "electricRange": { "value": 130, "unit": "mi", "status": "OK" },
            "chargingStatus": { "value": "CHARGING", "status": "OK" },
            "chargingPower": { "value": 7.4, "unit": "kW", "status": "OK" },
            "chargingCurrentLimit": { "value": 16.0, "unit": "ampere", "status": "OK" },
            "targetBatteryChargeLevel": { "value": 90, "unit": "percentage", "status": "OK" },
            "estimatedChargingTimeToTargetBatteryChargeLevel": { "value": 95, "unit": "minutes", "status": "OK" }
          }
        }
        """;

    private const string InvalidScopeJson = """{"error":"invalid_scope"}""";

    private static readonly DateTimeOffset Now = new(2026, 8, 15, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void BeginSignInBindsOneTimeStateScopesAndRedirectToTheAuthorizationUrl()
    {
        var provider = NewProvider(out var transport, out _, out _);
        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);
        var query = HttpUtility.ParseQueryString(signIn.AuthorizationUrl.Query);

        Assert.AreEqual(signIn.State, query["state"]);
        Assert.AreEqual("http://127.0.0.1:49152/callback", query["redirect_uri"]);
        Assert.AreEqual("code", query["response_type"]);
        Assert.AreEqual("query", query["response_mode"]);
        Assert.AreEqual("S256", query["code_challenge_method"]);
        Assert.IsFalse(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.IsTrue(query["scope"]?.Contains("energy:state:read", StringComparison.Ordinal) == true);
        Assert.AreEqual(1, provider.PendingSignInCount);
        Assert.IsTrue(provider.IsSignInPending(signIn.State));
        Assert.AreEqual(0, transport.Calls.Count);
    }

    [TestMethod]
    public async Task AWrongVerifierDoesNotBurnTheFlowButAReplayedCallbackIsRejected()
    {
        var provider = NewProvider(out var transport, out _, out _);
        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);
        transport.Set("/oauth/token", Ok(TokenJson));
        var callback = new Uri($"{Redirect}?code=fixture-code&state={signIn.State}");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(callback, "not-the-verifier"));
        Assert.IsTrue(provider.IsSignInPending(signIn.State));

        var account = await provider.CompleteSignIn(callback, signIn.Verifier);
        Assert.AreEqual(Account, account.AccountId);
        Assert.AreEqual(0, provider.PendingSignInCount);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(callback, signIn.Verifier));
    }

    [TestMethod]
    public async Task AnExpiredRejectionForgetsThePendingSignInOnBothSides()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        var clock = Now;
        var authority = new OAuthCallbackAuthority(() => clock);
        var provider = new VolvoProvider(
            transport, credentials, lifecycle, () => clock, fixtureMode: true, authority: authority);
        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);
        Assert.AreEqual(1, provider.PendingSignInCount);

        clock = clock.AddMinutes(11);
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier));

        StringAssert.Contains(failure.Message, "expired");
        Assert.AreEqual(0, provider.PendingSignInCount);
        Assert.IsFalse(provider.IsSignInPending(signIn.State));
        Assert.AreEqual(0, PendingFlowMirrorCount(provider));
        Assert.AreEqual(0, transport.Calls.Count);
    }

    [TestMethod]
    public async Task AnExpiredFlowRejectedForAFragmentForgetsThePendingMirror()
    {
        // P3-2: the authority prunes the expired flow at Complete entry and then refuses the
        // callback for its fragment, never reaching the expiry check. The mirror must follow
        // the authority's eviction whatever the reason, or a retry would be answered from a
        // stale mirror instead of the precise unknown-or-replayed-state.
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        var clock = Now;
        var authority = new OAuthCallbackAuthority(() => clock);
        var provider = new VolvoProvider(
            transport, credentials, lifecycle, () => clock, fixtureMode: true, authority: authority);
        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);

        clock = clock.AddMinutes(11);
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}#fragment", signIn.Verifier));

        StringAssert.Contains(failure.Message, "fragment");
        Assert.AreEqual(0, provider.PendingSignInCount);
        Assert.AreEqual(0, PendingFlowMirrorCount(provider));
        Assert.AreEqual(0, transport.Calls.Count);

        var retry = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier));
        StringAssert.Contains(retry.Message, "unknown-or-replayed-state");
    }

    [TestMethod]
    public async Task ALiveFlowRejectedForAWrongVerifierKeepsTheMirrorForRetry()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        var clock = Now;
        var authority = new OAuthCallbackAuthority(() => clock);
        var provider = new VolvoProvider(
            transport, credentials, lifecycle, () => clock, fixtureMode: true, authority: authority);
        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);

        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}", "not-the-verifier"));

        StringAssert.Contains(failure.Message, "pkce-mismatch");
        Assert.IsTrue(provider.IsSignInPending(signIn.State));
        Assert.AreEqual(1, PendingFlowMirrorCount(provider));

        transport.Set("/oauth/token", new VolvoHttpResponse(200,
            """{"access_token":"access","refresh_token":"refresh","expires_in":3600}"""));
        await provider.CompleteSignIn(
            $"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier);
        Assert.AreEqual("refresh",
            credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.AreEqual(0, PendingFlowMirrorCount(provider));
    }

    /// <summary>The pendingFlows mirror has no public count; read it to prove eviction.</summary>
    private static int PendingFlowMirrorCount(VolvoProvider provider)
    {
        var field = typeof(VolvoProvider).GetField(
            "pendingFlows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.IsNotNull(field);
        return ((System.Collections.IDictionary)field!.GetValue(provider)!).Count;
    }

    [TestMethod]
    public async Task CompleteSignInStoresTheNegotiatedGrantAndAdoptsIt()
    {
        var provider = NewProvider(out var transport, out var store, out var lifecycle);
        var (signIn, account) = await SignInAsync(provider, transport);

        var read = new CredentialScope("volvo", Account, CredentialGrant.Read);
        Assert.AreEqual("fixture-refresh-token-not-real", store.Read(read));
        Assert.AreEqual("fixture-access-token-not-real", lifecycle.AccessToken);
        Assert.AreEqual("fixture-refresh-token-not-real", lifecycle.RefreshToken);
        Assert.AreEqual(Now.AddHours(1), lifecycle.TokenExpiry);
        Assert.IsTrue(signIn.Scopes.Contains("openid", StringComparer.Ordinal));
        Assert.AreEqual(Now.AddHours(1), account.ExpiresAt);
    }

    [TestMethod]
    public async Task AReadOnlyVolvoSignInNeverAuthorizesTheWriteCredentialSlot()
    {
        var provider = NewProvider(out var transport, out var store, out _);
        await SignInAsync(provider, transport);

        Assert.IsNotNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
    }

    [TestMethod]
    public async Task AFailedTokenExchangeConsumesThePendingFlow()
    {
        var provider = NewProvider(out var transport, out var store, out var lifecycle);
        transport.Set("/oauth/token", new VolvoHttpResponse(500, null, null, "server"));
        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);
        var callback = $"{Redirect}?code=fixture-code&state={signIn.State}";

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(callback, signIn.Verifier));

        Assert.AreEqual(0, provider.PendingSignInCount);
        Assert.IsFalse(provider.IsSignInPending(signIn.State));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await provider.CompleteSignIn(callback, signIn.Verifier));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.IsNull(lifecycle.AccessToken);
    }

    [TestMethod]
    public async Task TokenExchangeCarriesTheBoundCodeVerifierOverTheFakeTransport()
    {
        var provider = NewProvider(out var transport, out _, out _);
        await SignInAsync(provider, transport);

        var tokenCall = transport.Calls.Single(call => call.Path == "/oauth/token");
        Assert.IsTrue(tokenCall.Body?.Contains("grant_type=authorization_code", StringComparison.Ordinal) == true);
        Assert.IsTrue(tokenCall.Body?.Contains("code=fixture-code", StringComparison.Ordinal) == true);
        Assert.IsTrue(tokenCall.Body?.Contains("code_verifier=", StringComparison.Ordinal) == true);
        Assert.AreEqual("application/x-www-form-urlencoded", tokenCall.Headers["content-type"]);
        Assert.AreEqual("1", tokenCall.Headers["x-hisingen-fixture"]);
    }

    [TestMethod]
    public async Task InvalidScopeRetriesAtTheNextBoundedTier()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/oauth/token", new VolvoHttpResponse(400, InvalidScopeJson, null, "invalid_scope"));
        var signIn = provider.BeginSignIn(
            Account, Redirect, tier: VolvoScopeTier.Full, restrictedWanted: true);
        var first = HttpUtility.ParseQueryString(signIn.AuthorizationUrl.Query);
        Assert.IsTrue(first["scope"]?.Contains("location:read", StringComparison.Ordinal) == true);

        var retry = await Assert.ThrowsExactlyAsync<VolvoSignInRetryException>(async () =>
            await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier));

        Assert.AreEqual(VolvoScopeTier.Full, retry.NextRequest.Tier);
        Assert.IsTrue(retry.NextRequest.DropsLocation);
        var second = HttpUtility.ParseQueryString(retry.NextRequest.AuthorizationUrl.Query);
        Assert.IsFalse(second["scope"]?.Contains("location:read", StringComparison.Ordinal) == true);
        Assert.IsTrue(second["scope"]?.Contains("conve:lock", StringComparison.Ordinal) == true);
        Assert.IsFalse(provider.IsSignInPending(signIn.State));
        Assert.AreEqual(1, provider.PendingSignInCount);
    }

    [TestMethod]
    public async Task ARetriedNarrowerTierKeepsItsScopesWhenTheExchangeIsAccepted()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/oauth/token", new VolvoHttpResponse(400, InvalidScopeJson, null, "invalid_scope"));
        var first = provider.BeginSignIn(
            Account, Redirect, tier: VolvoScopeTier.Full, restrictedWanted: true);
        var retry = await Assert.ThrowsExactlyAsync<VolvoSignInRetryException>(async () =>
            await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={first.State}", first.Verifier));

        transport.Set("/oauth/token", Ok("""
            {"access_token":"fixture-access-token-not-real","refresh_token":"fixture-refresh-token-not-real","expires_in":3600}
            """));
        var account = await provider.CompleteSignIn(
            $"{Redirect}?code=fixture-code&state={retry.NextRequest.State}", retry.NextRequest.Verifier);

        Assert.IsFalse(account.GrantedScopes.Contains("location:read", StringComparer.Ordinal));
        Assert.IsTrue(account.GrantedScopes.Contains("conve:lock", StringComparer.Ordinal));
        CollectionAssert.AreEqual(retry.NextRequest.Scopes.ToArray(), account.GrantedScopes.ToArray());
    }

    [TestMethod]
    public async Task ExplicitCallerScopesArePreservedAndDoNotEnterTheScopeCascade()
    {
        var provider = NewProvider(out var transport, out _, out _);
        var explicitScopes = new[] { "openid", "energy:state:read" };
        var signIn = provider.BeginSignIn(
            Account, Redirect, explicitScopes, VolvoScopeTier.Full, restrictedWanted: true);
        Assert.IsNull(signIn.Tier);
        var query = HttpUtility.ParseQueryString(signIn.AuthorizationUrl.Query);
        Assert.AreEqual("openid energy:state:read", query["scope"]);

        transport.Set("/oauth/token", new VolvoHttpResponse(400, InvalidScopeJson, null, "invalid_scope"));
        _ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier));
        Assert.AreEqual(0, provider.PendingSignInCount);
    }

    [TestMethod]
    public async Task ACoreTierInvalidScopeHasNoNarrowerStep()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/oauth/token", new VolvoHttpResponse(400, InvalidScopeJson, null, "invalid_scope"));
        var signIn = provider.BeginSignIn(Account, Redirect, tier: VolvoScopeTier.Core);

        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await provider.CompleteSignIn(
                $"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier));

        StringAssert.Contains(failure.Message, "no narrower tier");
        Assert.AreEqual(0, provider.PendingSignInCount);
    }

    [TestMethod]
    public async Task DiscoveryMapsBevPhevIcePartialAndUnknownFieldsWithoutFabricatingValues()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/vehicles", Ok(VehicleListJson));
        transport.Set("/vehicles/YV1FIXTURE0000001", Ok(BevDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000002", Ok(PhevDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000003", Ok(IceDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000004", Ok(PartialDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000005", Ok(UnknownDetailsJson));

        var vehicles = await provider.DiscoverAsync(new VolvoRequestScope(Account));

        Assert.AreEqual(5, vehicles.Count);
        Assert.AreEqual(VolvoDrivetrainKind.Bev, vehicles[0].Drivetrain.Kind);
        Assert.AreEqual("EX30", vehicles[0].Model);
        Assert.AreEqual(2024, vehicles[0].ModelYear);
        Assert.AreEqual(64d, vehicles[0].ReportedBatteryCapacityKwh);
        Assert.AreEqual("Fixture Blue", vehicles[0].ExteriorColour);
        Assert.AreEqual(200d, vehicles[0].EnginePowerKw);
        Assert.AreEqual("AUTOMATIC", vehicles[0].Gearbox);
        Assert.AreEqual("LEFT", vehicles[0].SteeringOrientation);
        Assert.AreEqual("https://images.example.invalid/exterior.jpg",
            vehicles[0].ExteriorImageUrl);
        Assert.AreEqual("https://images.example.invalid/interior.jpg",
            vehicles[0].InteriorImageUrl);
        Assert.AreEqual(VolvoCapabilityStatus.Supported,
            vehicles[0].CapabilityStatus("batteryChargeLevel"));
        Assert.AreEqual(VolvoCapabilityStatus.Unknown,
            vehicles[0].CapabilityStatus("electricRange"));

        Assert.AreEqual(VolvoDrivetrainKind.Phev, vehicles[1].Drivetrain.Kind);
        Assert.AreEqual("XC60", vehicles[1].Model);
        Assert.IsTrue(vehicles[1].Drivetrain.PhevBattery.HasValue);
        Assert.AreEqual(VolvoCapabilityStatus.Unavailable,
            vehicles[1].CapabilityStatus("electricRange"));

        Assert.AreEqual(VolvoDrivetrainKind.Ice, vehicles[2].Drivetrain.Kind);
        Assert.IsFalse(vehicles[2].Drivetrain.HasElectricRange);
        Assert.IsNull(vehicles[2].ReportedBatteryCapacityKwh);

        Assert.AreEqual(VolvoDrivetrainKind.MildHybrid, vehicles[3].Drivetrain.Kind);
        Assert.IsNull(vehicles[3].Model);
        Assert.AreEqual(2025, vehicles[3].ModelYear);
        Assert.AreEqual(VolvoDiscoveredVehicle.UnknownLabel, vehicles[3].BrandOrUnknown);

        Assert.AreEqual(VolvoDrivetrainKind.Unknown, vehicles[4].Drivetrain.Kind);
        Assert.AreEqual("Concept Recharge X", vehicles[4].Model);
        Assert.AreEqual(VolvoCapabilityStatus.Unknown, vehicles[4].CapabilityStatus("chargingStatus"));
    }

    [TestMethod]
    public async Task VolvoAdapterCarriesFuelGearboxSteeringAndHttpsImagesIntoTheFactoryBuild()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/vehicles", Ok(VehicleListJson));
        transport.Set("/vehicles/YV1FIXTURE0000001", Ok(BevDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000002", Ok(PhevDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000003", Ok(IceDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000004", Ok(PartialDetailsJson));
        transport.Set("/vehicles/YV1FIXTURE0000005", Ok(UnknownDetailsJson));
        var adapter = new VolvoProviderAdapter(provider);

        var cars = await adapter.DiscoverAsync(Account, default);

        var bev = cars.Single(car => car.Vin == FixtureVin);
        Assert.AreEqual("ELECTRIC", bev.Build!.FuelType);
        Assert.AreEqual("AUTOMATIC", bev.Build.Gearbox);
        Assert.AreEqual("LEFT", bev.Build.SteeringOrientation);
        Assert.AreEqual("https://images.example.invalid/exterior.jpg",
            bev.ExteriorImageUri!.AbsoluteUri);
        Assert.AreEqual("https://images.example.invalid/interior.jpg",
            bev.InteriorImageUri!.AbsoluteUri);
    }

    [TestMethod]
    public async Task AnInvalidModelYearStaysUnknownInDiscovery()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/vehicles", Ok("""
            { "data": [ { "vin": "YV1FIXTURE0000006" } ] }
            """));
        transport.Set("/vehicles/YV1FIXTURE0000006", Ok("""
            { "data": { "vin": "YV1FIXTURE0000006", "fuelType": "ELECTRIC", "modelYear": "UNKNOWN" } }
            """));

        var vehicles = await provider.DiscoverAsync(new VolvoRequestScope(Account));

        Assert.AreEqual(1, vehicles.Count);
        Assert.AreEqual(VolvoDrivetrainKind.Bev, vehicles[0].Drivetrain.Kind);
        Assert.IsNull(vehicles[0].ModelYear);
        Assert.IsNull(vehicles[0].Model);
    }

    [TestMethod]
    public async Task RateLimitedAndFailedVehicleListsThrowInsteadOfLookingLikeAnEmptyGarage()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/vehicles", new VolvoHttpResponse(429, null, TimeSpan.FromSeconds(30), "rate_limited"));
        var rateLimited = await Assert.ThrowsExactlyAsync<VolvoDiscoveryException>(
            async () => await provider.DiscoverAsync(new VolvoRequestScope(Account)));
        Assert.AreEqual(429, rateLimited.StatusCode);

        transport.Set("/vehicles", new VolvoHttpResponse(500, "{\"error\":\"server\"}", null, "server"));
        var failed = await Assert.ThrowsExactlyAsync<VolvoDiscoveryException>(
            async () => await provider.DiscoverAsync(new VolvoRequestScope(Account)));
        Assert.AreEqual(500, failed.StatusCode);
    }

    [TestMethod]
    public async Task TelemetryDecodesEnergyAndStatusThroughTheFakeTransport()
    {
        var provider = NewProvider(out var transport, out _, out _);
        await SignInAsync(provider, transport);
        transport.Calls.Clear();
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(StatusJson));

        var read = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        var values = read.Snapshot.Values;

        Assert.AreEqual(VolvoTelemetryCompleteness.Complete, read.Completeness);
        Assert.AreEqual(0, read.Snapshot.Missing.Count);
        Assert.AreEqual(68d, values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.AreEqual(210d, values[VolvoProvider.ElectricRangeKey]);
        Assert.AreEqual(7400d, values[VolvoProvider.ChargingPowerKey]);
        Assert.AreEqual(16d, values[VolvoProvider.ChargingCurrentLimitKey]);
        Assert.AreEqual(90d, values[VolvoProvider.TargetChargeLevelKey]);
        Assert.AreEqual(95d, values[VolvoProvider.EstimatedChargingTimeKey]);
        Assert.AreEqual(42317d, values[VolvoProvider.OdometerKey]);
        Assert.AreEqual(42d, values[VolvoProvider.FuelLevelKey]);
        Assert.AreEqual(16.09344, values[VolvoProvider.SpeedKey].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(VolvoChargingStateKind.Charging, read.ChargingState.Kind);
        Assert.AreEqual(true, read.Availability);
        Assert.AreEqual(Now, read.Snapshot.FetchedAt);

        Assert.AreEqual(2, transport.Calls.Count);
        Assert.AreEqual("/energy", transport.Calls[0].Path);
        Assert.AreEqual("/status", transport.Calls[1].Path);
        Assert.AreEqual(FixtureVin, transport.Calls[0].Headers["vin"]);
        Assert.IsTrue(transport.Calls[0].Headers["authorization"].StartsWith("Bearer ", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task NowAdapterUsesOptionalReadsAndKeepsUsableTelemetryWhenOneIsDenied()
    {
        var provider = NewProvider(out var transport, out _, out _);
        await SignInAsync(provider, transport);
        transport.Set("/energy", Ok("""
            {"data":{"batteryChargeLevel":{"value":68},"chargingSystemStatus":{"value":"SCHEDULED"},
            "chargerConnectionStatus":{"value":"PLUGGED_IN"},"chargingPower":{"value":0,"unit":"W"},
            "chargingCurrentLimit":{"value":16},"targetBatteryLevel":{"value":80}}}
            """));
        transport.Set("/status", Ok(StatusJson));
        transport.Set("/now-status/doors", Ok("""{"data":{"centralLock":{"value":"LOCKED"},"tailgate":{"value":"AJAR"}}}"""));
        transport.Set("/now-status/windows", new VolvoHttpResponse(403, null));
        transport.Set("/now-status/tyres", Ok("""{"data":{"frontLeft":{"value":"VERY_LOW_PRESSURE"}}}"""));
        transport.Set("/now-status/diagnostics", Ok("""{"data":{"oilLevelWarning":{"value":"TOO_LOW"}}}"""));
        transport.Set("/now-status/engine-status", Ok("""{"data":{"engineStatus":{"value":"STOPPED"}}}"""));
        var adapter = new VolvoProviderAdapter(provider, () => new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ExteriorStatus), AppFeatures.Id(AppFeature.TyreAndWarnings)
        });

        var snapshot = await adapter.ReadTelemetryAsync(
            new Hisingen.Persistence.Trips.TripHistoryScope("volvo", Account, FixtureVin), default);

        Assert.AreEqual(DomainChargingState.Scheduled, VehicleReadouts.ChargingStateOf(snapshot));
        Assert.AreEqual(true, NowTelemetry.Flag(snapshot, TraySignals.PluggedInKey));
        Assert.AreEqual(true, NowTelemetry.Flag(snapshot, NowTelemetry.Locked));
        Assert.AreEqual(DomainOpeningState.Ajar, NowTelemetry.Opening(snapshot, "tailgate"));
        Assert.AreEqual(DomainOpeningState.Unknown, NowTelemetry.Opening(snapshot, "frontLeftWindow"));
        Assert.AreEqual((double)NowTyreWarning.VeryLow, snapshot.Values[NowTelemetry.TyreWarning("frontLeft")]);
        Assert.AreEqual(true, NowTelemetry.Flag(snapshot, "oilWarning"));
        Assert.AreEqual(false, NowTelemetry.Flag(snapshot, NowTelemetry.EngineRunning));
        Assert.AreEqual(16d, snapshot.Values[VolvoProvider.ChargingCurrentLimitKey]);
        Assert.AreEqual(80d, snapshot.Values[VolvoProvider.TargetChargeLevelKey]);
        Assert.IsFalse(transport.Calls.Any(call => call.Path == "/now-status/location"));
    }

    [TestMethod]
    public async Task OptionalVolvoReadsDecodeStatisticsBrakesWarningsEngineAndEnergyCapabilities()
    {
        var provider = NewProvider(out var transport, out _, out _);
        await SignInAsync(provider, transport);
        transport.Calls.Clear();
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(StatusJson));
        transport.Set("/now-status/statistics", Ok("""
            {"data":{
              "tripMeterManual":{"value":123.4,"unit":"km","status":"OK"},
              "distanceToEmptyBattery":{"value":210,"unit":"km","status":"OK"},
              "averageEnergyConsumption":{"value":185,"unit":"Wh/km","status":"OK"},
              "averageFuelConsumption":{"value":5.2,"unit":"l/100km","status":"OK"},
              "averageSpeed":{"value":25,"unit":"mph","status":"OK"}}}
            """));
        transport.Set("/now-status/brakes", Ok("""
            {"data":{
              "frontBrakePadStatus":{"value":"LOW","status":"OK"},
              "rearBrakePadStatus":{"value":"OK","status":"OK"},
              "parkingBrakeStatus":{"value":"ENGAGED","status":"OK"},
              "brakeFluidLevelWarning":{"value":"NO_WARNING","status":"OK"}}}
            """));
        transport.Set("/now-status/warnings", Ok("""
            {"data":{
              "lowBeamLeftWarning":{"value":"WARNING","status":"OK"},
              "highBeamRightWarning":{"value":"NO_WARNING","status":"OK"}}}
            """));
        transport.Set("/now-status/engine-diagnostics", Ok("""
            {"data":{
              "oilLevelWarning":{"value":"TOO_LOW","status":"OK"},
              "engineCoolantLevelWarning":{"value":"NO_WARNING","status":"OK"},
              "timeToService":{"value":3,"unit":"months","status":"OK"},
              "engineHoursToService":{"value":42,"status":"OK"}}}
            """));
        transport.Set("/now-status/energy-capabilities", Ok("""
            {"data":{"getEnergyState":{
              "batteryChargeLevel":{"isSupported":true},
              "electricRange":{"isSupported":false}}}}
            """));
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.TripMeters),
            AppFeatures.Id(AppFeature.VehicleHealth),
            AppFeatures.Id(AppFeature.BatteryDiagnostics),
            AppFeatures.Id(AppFeature.ChargingDetails)
        };

        var read = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin), default, features);
        var values = read.Snapshot.Values;

        Assert.AreEqual(123.4d, values["tripMeterManualKm"]);
        Assert.AreEqual(210d, values[VolvoProvider.ElectricRangeKey]);
        Assert.AreEqual(18.5d, values["averageEnergyConsumptionKwhPer100Km"].GetValueOrDefault(), 1e-9);
        Assert.AreEqual(40.2336d, values["averageSpeedKmh"].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(1d, values["frontBrakePadStatus"]);
        Assert.AreEqual(0d, values["rearBrakePadStatus"]);
        Assert.AreEqual(1d, values["parkingBrakeEngaged"]);
        Assert.AreEqual(0d, values["brakeFluidWarning"]);
        Assert.AreEqual(1d, values["lowBeamLeftWarning"]);
        Assert.AreEqual(0d, values["highBeamRightWarning"]);
        Assert.AreEqual(1d, values["exteriorLightWarning"]);
        Assert.AreEqual(1d, values["oilWarning"]);
        Assert.AreEqual(0d, values["coolantWarning"]);
        Assert.AreEqual(90d, values["daysToService"]);
        Assert.AreEqual(42d, values["engineHoursToService"]);
        Assert.AreEqual(1d, values["energyCapability.batteryChargeLevel"]);
        Assert.AreEqual(0d, values["energyCapability.electricRange"]);
        foreach (var endpoint in new[]
        {
            "/now-status/statistics", "/now-status/brakes", "/now-status/warnings",
            "/now-status/engine-diagnostics", "/now-status/energy-capabilities"
        })
        {
            Assert.IsTrue(transport.Calls.Any(call => call.Path == endpoint), endpoint);
        }
    }

    [TestMethod]
    public async Task OptionalVolvoReadsUsePerEndpointTtlAndStandDownAfterRefusal()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        var clock = Now;
        var provider = new VolvoProvider(transport, credentials, lifecycle, () => clock, fixtureMode: true);
        await SignInAsync(provider, transport);
        transport.Calls.Clear();
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(StatusJson));
        transport.Set("/now-status/tyres", Ok("""{"data":{"frontLeft":{"value":"NO_WARNING"}}}"""));
        transport.Set("/now-status/diagnostics", Ok("""{"data":{"serviceWarning":{"value":"NO_WARNING"}}}"""));
        transport.Set("/now-status/warnings", Ok("""{"data":{"lowBeamLeftWarning":{"value":"NO_WARNING"}}}"""));
        transport.Set("/now-status/brakes", Ok("""{"data":{"frontBrakePadStatus":{"value":"OK"}}}"""));
        transport.Set("/now-status/engine-diagnostics", Ok("""{"data":{"oilLevelWarning":{"value":"NO_WARNING"}}}"""));
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.TyreAndWarnings) };
        int Calls(string path) => transport.Calls.Count(call => call.Path == path);

        await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin), default, features);
        Assert.AreEqual(1, Calls("/now-status/tyres"));

        // The five-minute tyre TTL and the faster diagnostics TTL both suppress a second read.
        await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin), default, features);
        Assert.AreEqual(1, Calls("/now-status/tyres"));
        Assert.AreEqual(1, Calls("/now-status/diagnostics"));
        Assert.AreEqual(1, Calls("/now-status/warnings"));
        Assert.AreEqual(1, Calls("/now-status/brakes"));
        Assert.AreEqual(1, Calls("/now-status/engine-diagnostics"));

        // A 404 is a settled answer: it stands the endpoint down for an hour.
        clock = clock.AddMinutes(6);
        transport.Set("/now-status/tyres", new VolvoHttpResponse(404, null, null, "not_exposed"));
        await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin), default, features);
        Assert.AreEqual(2, Calls("/now-status/tyres"));

        clock = clock.AddMinutes(6);
        await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin), default, features);
        Assert.AreEqual(2, Calls("/now-status/tyres"), "A stood-down endpoint is not re-probed.");

        clock = clock.AddMinutes(61);
        await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin), default, features);
        Assert.AreEqual(3, Calls("/now-status/tyres"));
    }

    [TestMethod]
    public async Task LocationIsOnlyRequestedWhenTheGrantRecordCarriesLocationRead()
    {
        var without = NewProvider(out var transport, out _, out _);
        await SignInAsync(without, transport);
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(StatusJson));
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleLocation) };

        await without.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin), default, features);

        Assert.IsFalse(transport.Calls.Any(call => call.Path == "/now-status/location"),
            "The recorded grant has no location:read scope.");

        var grantedTransport = new FakeTransport();
        var withProvider = new VolvoProvider(
            grantedTransport, new InMemoryCredentialStore(), new TokenLifecycle(
                new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)), () => Now, fixtureMode: true);
        var granted = withProvider.BeginSignIn(Account, Redirect,
            ["openid", "energy:state:read", "location:read"]);
        grantedTransport.Set("/oauth/token", Ok("""
            {"access_token":"fixture-access-token-not-real","refresh_token":"fixture-refresh-token-not-real",
             "expires_in":3600,"scope":"openid energy:state:read location:read"}
            """));
        await withProvider.CompleteSignIn(
            new Uri($"{Redirect}?code=fixture-code&state={granted.State}"), granted.Verifier);
        grantedTransport.Set("/energy", Ok(EnergyJson));
        grantedTransport.Set("/status", Ok(StatusJson));
        grantedTransport.Set("/now-status/location", Ok(
            """
            {"data":{"properties":{"heading":"123"},
             "geometry":{"coordinates":[11.5,57.5,42.5]},
             "speed":{"value":10,"unit":"mph"}}}
            """));

        var read = await withProvider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin), default, features);

        Assert.AreEqual(1, grantedTransport.Calls.Count(call => call.Path == "/now-status/location"));
        Assert.AreEqual(57.5d, read.Snapshot.Values["latitude"]);
        Assert.AreEqual(11.5d, read.Snapshot.Values["longitude"]);
        Assert.AreEqual(42.5d, read.Snapshot.Values[CarTelemetry.AltitudeKey]);
        Assert.AreEqual(123d, read.Snapshot.Values[CarTelemetry.HeadingKey]);
        Assert.AreEqual(16.09344d, read.Snapshot.Values[CarTelemetry.SpeedKey] ?? double.NaN, 0.00001d);

        // A restored session has no recorded scope list: the read proceeds and the service decides.
        var restartTransport = new FakeTransport();
        var restartLifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        restartLifecycle.Adopt(new TokenLifecycle.Grant("restored-access", "restored-refresh", 3600), Now);
        var restarted = new VolvoProvider(
            restartTransport, new InMemoryCredentialStore(), restartLifecycle, () => Now, fixtureMode: true);
        restartTransport.Set("/energy", Ok(EnergyJson));
        restartTransport.Set("/status", Ok(StatusJson));
        restartTransport.Set("/now-status/location", Ok(
            """{"data":{"geometry":{"coordinates":[11.5,57.5,0]}}}"""));

        var restartedRead = await restarted.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin), default, features);

        Assert.AreEqual(1, restartTransport.Calls.Count(call => call.Path == "/now-status/location"));
        Assert.IsFalse(restartedRead.Snapshot.Values.ContainsKey(CarTelemetry.AltitudeKey),
            "Zero is Volvo's way of saying the altitude is unknown.");
    }

    [TestMethod]
    public async Task TelemetryConvertsMilesMphAndKilowattsIntoCanonicalValues()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok(UnitEnergyJson));
        transport.Set("/status", Ok(StatusJson));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin));
        var values = read.Snapshot.Values;

        Assert.AreEqual(VolvoTelemetryCompleteness.Complete, read.Completeness);
        Assert.AreEqual(209.21472, values[VolvoProvider.ElectricRangeKey].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(7400d, values[VolvoProvider.ChargingPowerKey].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(16.09344, values[VolvoProvider.SpeedKey].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(42317d, values[VolvoProvider.OdometerKey].GetValueOrDefault(), 1e-9);
        Assert.AreEqual(0, read.Snapshot.Missing.Count);
    }

    [TestMethod]
    public async Task AvailabilityStatusDecodesTheRealStringFixtureAndUnknownTokensStayUnknown()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(RealAvailabilityJson));

        var unavailable = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(false, unavailable.Availability);

        transport.Set("/status", Ok("""
            { "data": { "availabilityStatus": { "value": "PARTIAL", "status": "OK" } } }
            """));
        var unknown = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.IsNull(unknown.Availability);

        transport.Set("/status", Ok(StatusJson));
        var boolean = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(true, boolean.Availability);
    }

    [TestMethod]
    public async Task AvailabilityReasonRidesTheSnapshotAlongsideTheBool()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(RealAvailabilityJson));

        var read = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));

        Assert.AreEqual(false, read.Availability);
        Assert.AreEqual("POWER_SAVING_MODE", read.AvailabilityReason);
        Assert.AreEqual(0d, read.Snapshot.Values[NowTelemetry.VehicleAvailable]);
        Assert.AreEqual("POWER_SAVING_MODE",
            read.Snapshot.Reasons[NowTelemetry.AvailabilityStatusField]);
        Assert.AreEqual("POWER_SAVING_MODE", NowTelemetry.AvailabilityReason(read.Snapshot));
        Assert.IsNotNull(read.Snapshot.Values[NowTelemetry.AvailabilityReportedAt]);
    }

    [TestMethod]
    public async Task AvailabilityReasonAbsentUnknownUnspecifiedAndErrorStateKeepTheBool()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok(EnergyJson));

        transport.Set("/status", Ok("""
            { "data": { "availabilityStatus": { "value": "UNAVAILABLE" } } }
            """));
        var absent = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(false, absent.Availability);
        Assert.IsNull(absent.AvailabilityReason);
        Assert.AreEqual(0d, absent.Snapshot.Values[NowTelemetry.VehicleAvailable]);
        Assert.IsFalse(absent.Snapshot.Reasons.ContainsKey(NowTelemetry.AvailabilityStatusField));

        transport.Set("/status", Ok("""
            { "data": { "availabilityStatus": { "value": "UNAVAILABLE", "unavailableReason": "SOME_FUTURE_REASON" } } }
            """));
        var unknown = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(false, unknown.Availability);
        Assert.AreEqual("SOME_FUTURE_REASON", unknown.AvailabilityReason);

        transport.Set("/status", Ok("""
            { "data": { "availabilityStatus": { "value": "UNAVAILABLE", "unavailableReason": "UNSPECIFIED" } } }
            """));
        var unspecified = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(false, unspecified.Availability);
        Assert.IsNull(unspecified.AvailabilityReason);

        // An error-state field's code describes a failed read, not why the car is
        // unavailable, so macOS suppresses it as an availability reason.
        transport.Set("/status", Ok("""
            { "data": { "availabilityStatus": { "value": "UNAVAILABLE", "status": "ERROR", "code": "PROPERTY_NOT_FOUND", "unavailableReason": "POWER_SAVING_MODE" } } }
            """));
        var errorState = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(false, errorState.Availability);
        Assert.IsNull(errorState.AvailabilityReason);

        transport.Set("/status", Ok("""
            { "data": { "availabilityStatus": { "value": "UNAVAILABLE", "unavailableReason": "<script>alert(1)</script>" } } }
            """));
        var unsanitized = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(false, unsanitized.Availability);
        Assert.IsNull(unsanitized.AvailabilityReason);

        transport.Set("/status", Ok(StatusJson));
        var available = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(true, available.Availability);
        Assert.IsNull(available.AvailabilityReason);
        Assert.AreEqual(1d, available.Snapshot.Values[NowTelemetry.VehicleAvailable]);
        Assert.AreEqual(0, available.Snapshot.Reasons.Count);
    }

    [TestMethod]
    public async Task DegradedWrappedFieldsCarryTheirReasonCodesWithoutInventingValues()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok("""
            {
              "data": {
                "batteryChargeLevel": { "status": "ERROR", "code": "PROPERTY_NOT_FOUND" },
                "electricRange": { "value": 210, "unit": "km", "status": "OK" },
                "chargingStatus": { "value": "CHARGING", "status": "OK" },
                "chargingPower": { "status": "ERROR", "code": "IGNORED_CODE", "unavailableReason": "POWER_SAVING_MODE" },
                "chargingCurrentLimit": { "value": 16.0, "unit": "ampere", "status": "OK" },
                "targetBatteryChargeLevel": { "value": 90, "unit": "percentage", "status": "OK" },
                "estimatedChargingTimeToTargetBatteryChargeLevel": { "value": 95, "unit": "minutes", "status": "OK" }
              }
            }
            """));
        transport.Set("/status", Ok("""
            {
              "data": {
                "availabilityStatus": { "value": true, "status": "OK" },
                "odometer": { "status": "ERROR", "code": "PROPERTY_NOT_SUPPORTED" },
                "fuelLevelPercent": { "value": 42.0, "unit": "percentage", "status": "OK" },
                "speed": { "value": 10, "unit": "km/h", "status": "OK" }
              }
            }
            """));

        var read = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));

        Assert.AreEqual(VolvoTelemetryCompleteness.Partial, read.Completeness);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.ChargingPowerKey]);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.OdometerKey]);
        Assert.AreEqual("PROPERTY_NOT_FOUND", read.Snapshot.Reasons["batteryChargeLevel"]);
        Assert.AreEqual("POWER_SAVING_MODE", read.Snapshot.Reasons["chargingPower"]);
        Assert.AreEqual("PROPERTY_NOT_SUPPORTED", read.Snapshot.Reasons["odometer"]);
        Assert.AreEqual(3, read.Snapshot.Reasons.Count);
        Assert.AreEqual(210d, read.Snapshot.Values[VolvoProvider.ElectricRangeKey]);
    }

    [TestMethod]
    public async Task HealthyFieldsCarryNoReasonsAndUntokenisedReasonsAreDropped()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok(EnergyJson));
        transport.Set("/status", Ok(StatusJson));

        var healthy = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.AreEqual(0, healthy.Snapshot.Reasons.Count);
        Assert.AreEqual(true, healthy.Availability);

        transport.Set("/energy", Ok(PartialEnergyJson));
        var read = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope(Account, FixtureVin));
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.IsFalse(read.Snapshot.Reasons.ContainsKey("batteryChargeLevel"),
            "\"not reporting\" is free text, not a reason token, so it is not carried.");
    }

    [TestMethod]
    public async Task AnErroredFieldAndAMissingFieldMakeTelemetryPartialWithoutInventingValues()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", Ok(PartialEnergyJson));
        transport.Set("/status", Ok(StatusJson));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin));

        Assert.AreEqual(VolvoTelemetryCompleteness.Partial, read.Completeness);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.ElectricRangeKey]);
        Assert.IsTrue(read.Snapshot.Missing.Contains(VolvoProvider.BatteryChargeLevelKey));
        Assert.IsTrue(read.Snapshot.Missing.Contains(VolvoProvider.ElectricRangeKey));
        Assert.AreEqual(7400d, read.Snapshot.Values[VolvoProvider.ChargingPowerKey]);
        Assert.IsFalse(read.Snapshot.Values.Values.Any(value => value == 0d));
    }

    [TestMethod]
    public async Task RateLimitedEnergyKeepsSuccessfulStatusReadingsAndCarriesRetryAfter()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", new VolvoHttpResponse(429, null, TimeSpan.FromSeconds(30), "rate_limited"));
        transport.Set("/status", Ok(StatusJson));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin));

        Assert.AreEqual(VolvoTelemetryCompleteness.Partial, read.Completeness);
        Assert.AreEqual(ReadingAcquisition.Degraded, read.Snapshot.Acquisition);
        Assert.AreEqual(TimeSpan.FromSeconds(30), read.RetryAfter);
        Assert.AreEqual("rate_limited", read.ErrorCode);
        Assert.IsNull(read.Snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.IsNotNull(read.Snapshot.Values[VolvoProvider.OdometerKey]);
    }

    [TestMethod]
    public async Task AnErrorPayloadIsUnavailableWithNoValues()
    {
        var provider = NewProvider(out var transport, out _, out _);
        transport.Set("/energy", new VolvoHttpResponse(500, "{\"error\":\"server\"}", null, "server"));
        transport.Set("/status", new VolvoHttpResponse(503, null, null, "unavailable"));

        var read = await provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin));

        Assert.AreEqual(VolvoTelemetryCompleteness.Unavailable, read.Completeness);
        Assert.AreEqual("server", read.ErrorCode);
        Assert.IsTrue(read.Snapshot.Values.Values.All(value => value is null));
        Assert.AreEqual(9, read.Snapshot.Missing.Count);
    }

    [TestMethod]
    public async Task SignOutPurgesEveryStoredGrantAndClearsTheSession()
    {
        var provider = NewProvider(out var transport, out var store, out var lifecycle);
        await SignInAsync(provider, transport);
        var read = new CredentialScope("volvo", Account, CredentialGrant.Read);
        var write = new CredentialScope("volvo", Account, CredentialGrant.Write);
        Assert.IsNotNull(store.Read(read));
        Assert.IsNull(store.Read(write));

        Assert.AreEqual(1, provider.SignOut(Account));

        Assert.IsNull(store.Read(read));
        Assert.IsNull(store.Read(write));
        Assert.IsNull(lifecycle.AccessToken);
        Assert.IsNull(lifecycle.RefreshToken);
    }

    [TestMethod]
    public async Task ExpiredTokenOnRefreshPurgesTheStoredReadGrant()
    {
        var provider = NewProvider(out var transport, out var credentials, out _);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token", new VolvoHttpResponse(400, """{"error":"expired_token"}"""));

        await Assert.ThrowsExactlyAsync<VolvoSignInRequiredException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNull(credentials.Read(readSlot),
            "expired_token is a dead grant, like invalid_grant, and must purge the stored token.");
    }

    [TestMethod]
    public async Task InvalidGrantOnRefreshStillPurgesTheStoredReadGrant()
    {
        var provider = NewProvider(out var transport, out var credentials, out _);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token", new VolvoHttpResponse(400, """{"error":"invalid_grant"}"""));

        await Assert.ThrowsExactlyAsync<VolvoSignInRequiredException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNull(credentials.Read(readSlot));
    }

    [TestMethod]
    public async Task TemporarilyUnavailableOnRefreshKeepsTheStoredReadGrant()
    {
        var provider = NewProvider(out var transport, out var credentials, out _);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token",
            new VolvoHttpResponse(400, """{"error":"temporarily_unavailable"}"""));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNotNull(credentials.Read(readSlot),
            "A transient token error is not a dead grant and must not purge the stored token.");
    }

    [TestMethod]
    public async Task ServerErrorOnRefreshKeepsTheStoredReadGrant()
    {
        var provider = NewProvider(out var transport, out var credentials, out _);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token",
            new VolvoHttpResponse(503, """{"error":"temporarily_unavailable"}""", null, "server_error"));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNotNull(credentials.Read(readSlot));
    }

    [TestMethod]
    public async Task ErrorDescriptionMentioningExpiredTokenDoesNotPurgeTheStoredReadGrant()
    {
        var reports = new List<Exception>();
        var provider = NewProvider(out var transport, out var credentials, out _, reports.Add);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token", new VolvoHttpResponse(400,
            """{"error":"temporarily_unavailable","error_description":"expired_token mentioned here"}"""));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNotNull(credentials.Read(readSlot),
            "Only the OAuth error field decides a dead grant; a substring in the description must not purge.");
        Assert.AreEqual(0, reports.Count);
    }

    [TestMethod]
    public async Task MalformedTokenErrorBodyDoesNotPurgeTheStoredReadGrant()
    {
        var reports = new List<Exception>();
        var provider = NewProvider(out var transport, out var credentials, out _, reports.Add);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token", new VolvoHttpResponse(400, "not json: expired_token"));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNotNull(credentials.Read(readSlot),
            "An unparseable body carries no field-exact dead-grant code and must not purge.");
        Assert.AreEqual(0, reports.Count);
    }

    [TestMethod]
    public async Task ExpiredTokenPurgeReportsTheOAuthCodeOnly()
    {
        var reports = new List<Exception>();
        var provider = NewProvider(out var transport, out var credentials, out _, reports.Add);
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token", new VolvoHttpResponse(400,
            """{"error":"expired_token","error_description":"secret-body-marker"}"""));

        await Assert.ThrowsExactlyAsync<VolvoSignInRequiredException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNull(credentials.Read(readSlot));
        Assert.AreEqual(1, reports.Count);
        StringAssert.Contains(reports[0].Message, "volvo-dead-grant");
        StringAssert.Contains(reports[0].Message, "oauth:expired_token");
        Assert.IsFalse(
            reports[0].Message.Contains("fixture-refresh-token-not-real", StringComparison.Ordinal),
            "The purge report must never carry the stored token value.");
        Assert.IsFalse(
            reports[0].Message.Contains("secret-body-marker", StringComparison.Ordinal),
            "The purge report must never carry the error body beyond the validated code.");
    }

    [TestMethod]
    public async Task ExpiredTokenPurgeStillThrowsSignInRequiredWhenTheReportCallbackThrows()
    {
        var provider = NewProvider(out var transport, out var credentials, out _,
            _ => throw new InvalidOperationException("Diagnostic sink failed."));
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        credentials.Write(readSlot, "fixture-refresh-token-not-real");
        transport.Set("/oauth/token", new VolvoHttpResponse(400, """{"error":"expired_token"}"""));

        await Assert.ThrowsExactlyAsync<VolvoSignInRequiredException>(() =>
            provider.ReadTelemetryDetailedAsync(new VolvoRequestScope(Account, FixtureVin)));

        Assert.IsNull(credentials.Read(readSlot));
    }

    [TestMethod]
    public async Task AReadOnlyVolvoSignInDiscoversAndSendsClimateWithoutACommandGrant()
    {
        var provider = NewProvider(out var transport, out var store, out _);
        await SignInAsync(provider, transport);
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));

        transport.Set("/command-list", Ok("""
            {"data":[{"command":"climatization-start"},{"command":"lock"}]}
            """));
        var commands = await provider.DiscoverAuthorizedCommandsAsync(
            new VolvoRequestScope(Account, FixtureVin));
        CollectionAssert.AreEquivalent(
            new[] { CommandCase.StartClimate },
            commands.ToArray(),
            "Climate rides the standard read scope; lock needs its restricted grant.");

        transport.Set("/command/climatization-start", Ok("""{"data":{"invokeStatus":"COMPLETED"}}"""));
        transport.Set("/command/lock", Ok("""{"data":{"invokeStatus":"COMPLETED"}}"""));
        var sink = provider.CreateCommandSink();
        var scope = new TripHistoryScope("volvo", Account, FixtureVin);
        var climate = await sink.SendAsync(CommandCase.StartClimate, scope,
            new Dictionary<string, string>(), CredentialGrant.Read, CancellationToken.None);
        var locked = await sink.SendAsync(CommandCase.Lock, scope,
            new Dictionary<string, string>(), CredentialGrant.Read, CancellationToken.None);

        Assert.IsTrue(climate.Accepted);
        Assert.IsFalse(locked.Accepted,
            "A restricted lock scope still needs the command grant.");
        StringAssert.Contains(locked.Error!, "write_grant_required");
    }

    [TestMethod]
    public async Task CommandEnrollmentRequiresTheSameAuthenticatedSubjectAndReturnedScopes()
    {
        var provider = NewProvider(out var transport, out var store, out _);
        await SignInAsync(provider, transport);
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"}]}"""));
        var host = new Hisingen.Persistence.Auth.VolvoSignInHost(provider, Redirect);
        var url = await host.BeginCommandsAsync(Account, FixtureVin, default);
        Assert.IsNotNull(url);
        var state = url.Query.TrimStart('?').Split('&').Single(part => part.StartsWith("state=", StringComparison.Ordinal));
        transport.Set("/oauth/token", Ok("""{"access_token":"write-access","refresh_token":"write-refresh","expires_in":3600,"scope":"openid conve:commands conve:lock"}"""));
        var outcome = await host.CompleteAsync(new Uri($"{Redirect}?code=write-code&{state}"));

        Assert.IsTrue(outcome.Accepted);
        Assert.IsTrue(outcome.Account?.GrantedScopes.Contains("conve:lock") == true);
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"},{"command":"UNLOCK"}]}"""));
        var commands = await provider.DiscoverAuthorizedCommandsAsync(new VolvoRequestScope(Account, FixtureVin));
        Assert.IsTrue(commands.SetEquals([Hisingen.Persistence.Commands.CommandCase.Lock]));
        var saved = store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write));
        Assert.IsNotNull(saved);
        StringAssert.Contains(saved, "write-refresh");
        Assert.IsFalse(saved.Contains("write-access", StringComparison.Ordinal));
        Assert.AreEqual("subject-one", store.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));

        transport.Set("/oauth/token", Ok("""{"access_token":"rotated-access","refresh_token":"rotated-refresh","expires_in":3600}"""));
        Assert.AreEqual("rotated-access", await provider.CommandAccessTokenAsync(Account, "conve:lock", default));
        StringAssert.Contains(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write))!, "rotated-refresh");
        Assert.IsNull(await provider.CommandAccessTokenAsync(Account, "conve:unlock", default));

        provider.SignOut(Account);
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));
    }

    [TestMethod]
    public async Task AnOrdinaryReadSignInKeepsTheSeparatelyAuthorizedCommandGrant()
    {
        var provider = NewProvider(out var transport, out var store, out _);
        await SignInAsync(provider, transport);
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"}]}"""));
        transport.Set("/oauth/token", Ok("""
            {"access_token":"write-access","refresh_token":"write-refresh","expires_in":3600,
             "scope":"openid conve:commands conve:lock"}
            """));
        var commandSignIn = await provider.BeginCommandSignInAsync(Account, Redirect, ["conve:lock"]);
        var commandAccount = await provider.CompleteSignIn(
            $"{Redirect}?code=write-code&state={commandSignIn.State}", commandSignIn.Verifier);
        Assert.IsTrue(commandAccount.GrantedScopes.Contains("conve:lock", StringComparer.Ordinal));

        var read = new CredentialScope("volvo", Account, CredentialGrant.Read);
        var write = new CredentialScope("volvo", Account, CredentialGrant.Write);
        var identity = new CredentialScope("volvo", Account, CredentialGrant.Identity);
        Assert.IsNotNull(store.Read(write));
        Assert.AreEqual("subject-one", store.Read(identity));
        Assert.IsTrue(provider.StoredCommandScopes(Account).Contains("conve:lock", StringComparer.Ordinal));

        // A later ordinary read sign-in must not revoke the independent command authorization.
        await SignInAsync(provider, transport);

        Assert.AreEqual("fixture-refresh-token-not-real", store.Read(read));
        Assert.IsNotNull(store.Read(write));
        Assert.AreEqual("subject-one", store.Read(identity));
        Assert.IsTrue(provider.StoredCommandScopes(Account).Contains("conve:lock", StringComparer.Ordinal));

        // The preserved command grant still authorizes a real send after that read sign-in.
        transport.Set("/oauth/token", Ok("""
            {"access_token":"rotated-access","refresh_token":"rotated-refresh","expires_in":3600}
            """));
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"}]}"""));
        transport.Set("/command/lock", Ok("""{"data":{"invokeStatus":"COMPLETED"}}"""));
        var sink = provider.CreateCommandSink();
        var delivery = await sink.SendAsync(
            CommandCase.Lock, new TripHistoryScope("volvo", Account, FixtureVin),
            new Dictionary<string, string>(), CredentialGrant.Write, CancellationToken.None);

        Assert.IsTrue(delivery.Accepted);
        StringAssert.StartsWith(delivery.RemoteReceipt!, "volvo-acknowledged-");
        StringAssert.Contains(store.Read(write)!, "rotated-refresh");
    }

    [TestMethod]
    public async Task SignOutAfterCommandAuthorizationClearsBothGrants()
    {
        var provider = NewProvider(out var transport, out var store, out _);
        await SignInAsync(provider, transport);
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));
        transport.Set("/command-list", Ok("""{"data":[{"command":"LOCK"}]}"""));
        transport.Set("/oauth/token", Ok("""
            {"access_token":"write-access","refresh_token":"write-refresh","expires_in":3600,
             "scope":"openid conve:commands conve:lock"}
            """));
        var commandSignIn = await provider.BeginCommandSignInAsync(Account, Redirect, ["conve:lock"]);
        await provider.CompleteSignIn(
            $"{Redirect}?code=write-code&state={commandSignIn.State}", commandSignIn.Verifier);
        Assert.IsTrue(provider.StoredCommandScopes(Account).Count > 0);

        Assert.AreEqual(3, provider.SignOut(Account));

        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));
        Assert.IsEmpty(provider.StoredCommandScopes(Account));
    }

    [TestMethod]
    public async Task CommandEnrollmentRejectsMissingScopesAndAnotherAccount()
    {
        var provider = NewProvider(out var transport, out var store, out _);
        await SignInAsync(provider, transport);
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-one"}"""));
        var missing = await provider.BeginCommandSignInAsync(Account, Redirect, ["conve:lock"]);
        transport.Set("/oauth/token", Ok("""{"access_token":"write","refresh_token":"refresh","expires_in":3600}"""));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.CompleteSignIn(
            $"{Redirect}?code=one&state={missing.State}", missing.Verifier));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));

        var mismatch = await provider.BeginCommandSignInAsync(Account, Redirect, ["conve:lock"]);
        transport.Set("/oauth/token", Ok("""{"access_token":"write","refresh_token":"refresh","expires_in":3600,"scope":"openid conve:commands conve:lock"}"""));
        transport.Set("/oauth/userinfo", Ok("""{"sub":"subject-two"}"""));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.CompleteSignIn(
            $"{Redirect}?code=two&state={mismatch.State}", mismatch.Verifier));
        Assert.IsNull(store.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
    }

    [TestMethod]
    public void SignInAloneMakesNoTransportCallAndFixtureModeRefusesUnlistedPaths()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        var provider = new VolvoProvider(transport, credentials, lifecycle, () => Now, fixtureMode: true,
            options: new VolvoProviderOptions { TokenPath = "/unlisted-token-endpoint" });

        var signIn = provider.BeginSignIn(Account, Redirect, VolvoScopes.CoreReadScopes);
        Assert.AreEqual(0, transport.Calls.Count);

        transport.Set("/oauth/token", Ok(TokenJson));
        _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
            provider.CompleteSignIn($"{Redirect}?code=fixture-code&state={signIn.State}", signIn.Verifier)
                .GetAwaiter().GetResult());
        Assert.AreEqual(0, transport.Calls.Count);
    }

    private static VolvoProvider NewProvider(
        out FakeTransport transport, out InMemoryCredentialStore credentials, out TokenLifecycle lifecycle,
        Action<Exception>? report = null)
    {
        transport = new FakeTransport();
        credentials = new InMemoryCredentialStore();
        lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        return new VolvoProvider(transport, credentials, lifecycle, () => Now, fixtureMode: true,
            report: report);
    }

    private static async Task<(VolvoSignInRequest SignIn, VolvoAccount Account)> SignInAsync(
        VolvoProvider provider, FakeTransport transport, string accountId = Account)
    {
        var signIn = provider.BeginSignIn(accountId, Redirect, VolvoScopes.CoreReadScopes);
        transport.Set("/oauth/token", Ok(TokenJson));
        var account = await provider.CompleteSignIn(
            new Uri($"{Redirect}?code=fixture-code&state={signIn.State}"), signIn.Verifier);
        Assert.AreEqual(accountId, account.AccountId);
        return (signIn, account);
    }

    private static VolvoHttpResponse Ok(string json) => new(200, json);

    private sealed class FakeTransport : IVolvoTransport
    {
        private readonly Dictionary<string, VolvoHttpResponse> responses = new(StringComparer.Ordinal);

        public List<Call> Calls { get; } = [];

        public void Set(string path, VolvoHttpResponse response) => responses[path] = response;

        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(new Call(path, new Dictionary<string, string>(headers), body));
            return Task.FromResult(responses.TryGetValue(path, out var response)
                ? response
                : new VolvoHttpResponse(404, null, null, "no-fixture-response"));
        }

        public readonly record struct Call(string Path, IReadOnlyDictionary<string, string> Headers, string? Body);
    }
}
