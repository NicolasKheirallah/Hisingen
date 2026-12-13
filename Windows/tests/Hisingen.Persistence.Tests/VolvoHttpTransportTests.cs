using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VolvoHttpTransportTests
{
    private const string ClientId = "vid-live-fixture-client";
    private const string ClientSecret = "fixture-client-secret-not-real";
    private const string ApiKey = "fixture-vcc-api-key-not-real";
    private const string Vin = "YVLIVEFIXTURE000001";
    private const string AccessToken = "fixture-access-token-not-real";
    private const string TokenPath = "/realms/volvocars/protocol/openid-connect/token";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private const string TokenJson = """
        {
          "access_token": "fixture-access-token-not-real",
          "refresh_token": "fixture-refresh-token-not-real",
          "expires_in": 3600,
          "token_type": "Bearer",
          "scope": "openid energy:state:read"
        }
        """;

    private const string VehicleListJson = """
        { "data": [ { "vin": "YVLIVEFIXTURE000001" } ] }
        """;

    private const string DetailJson = """
        {
          "data": {
            "vin": "YVLIVEFIXTURE000001",
            "modelYear": 2025,
            "fuelType": "ELECTRIC",
            "batteryCapacityKWH": 64.0,
            "descriptions": { "model": "EX30" }
          }
        }
        """;

    private const string EnergyJson = """
        {
          "data": {
            "batteryChargeLevel": { "value": 68.0, "status": "OK" },
            "electricRange": { "value": 210, "status": "OK" },
            "chargingStatus": { "value": "CHARGING", "status": "OK" },
            "chargingPower": { "value": 7400, "status": "OK" },
            "chargingCurrentLimit": { "value": 16.0, "status": "OK" },
            "targetBatteryChargeLevel": { "value": 90, "status": "OK" },
            "estimatedChargingTimeToTargetBatteryChargeLevel": { "value": 95, "status": "OK" }
          }
        }
        """;

    private const string OdometerJson = """
        { "data": { "odometer": { "value": 12000, "status": "OK" } } }
        """;

    private const string FuelJson = """
        { "data": { "fuelLevelPercent": { "value": 50.0, "status": "OK" } } }
        """;

    private const string AvailabilityJson = """
        {
          "data": {
            "availabilityStatus": { "value": "UNAVAILABLE", "status": "OK" },
            "speed": { "value": 10, "unit": "mph", "status": "OK" }
          }
        }
        """;

    [TestMethod]
    public async Task AllowLiveVerificationLogsInOnceAndReadsDiscoveryAndTelemetryThroughSourcePaths()
    {
        var handler = NewHandlerWithReadResponses();
        var transport = NewTransport(handler);

        var summary = await LiveVolvoVerifier.VerifyAsync(
            "fixture-code", "fixture-verifier", VolvoHttpTransport.DefaultRedirectUri,
            allowLive: true, transport: transport, vin: Vin, accountId: "live-account");

        Assert.AreEqual(1, summary.LoginCount);
        Assert.AreEqual(1, summary.VehicleCount);
        Assert.AreEqual(1, summary.VehicleDetailRequests);
        Assert.AreEqual(2, summary.TelemetryHttpRequests);
        // Nine numeric readings plus the availability flag the snapshot now carries.
        Assert.AreEqual(10, summary.AnsweredReadingCount);
        Assert.AreEqual(0, summary.MissingReadingCount);
        Assert.AreEqual(VolvoTelemetryCompleteness.Complete, summary.Completeness);
        Assert.IsTrue(summary.IsComplete);
        Assert.IsNull(summary.ErrorCode);

        var reported = summary.ToString();
        Assert.IsFalse(reported.Contains(AccessToken, StringComparison.Ordinal));
        Assert.IsFalse(reported.Contains(ClientSecret, StringComparison.Ordinal));

        var paths = handler.Requests.Select(request => request.RequestUri!.AbsolutePath).ToArray();
        CollectionAssert.Contains(paths, TokenPath);
        CollectionAssert.Contains(paths, "/connected-vehicle/v2/vehicles");
        CollectionAssert.Contains(paths, $"/connected-vehicle/v2/vehicles/{Vin}");
        CollectionAssert.Contains(paths, $"/energy/v2/vehicles/{Vin}/state");
        CollectionAssert.Contains(paths, $"/connected-vehicle/v2/vehicles/{Vin}/odometer");
        CollectionAssert.Contains(paths, $"/connected-vehicle/v2/vehicles/{Vin}/fuel");
        CollectionAssert.Contains(paths, $"/connected-vehicle/v2/vehicles/{Vin}/command-accessibility");

        var tokenIndex = handler.Requests.FindIndex(
            request => request.RequestUri!.AbsolutePath == TokenPath);
        var tokenRequest = handler.Requests[tokenIndex];
        var expectedBasic = "Basic " + Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{ClientId}:{ClientSecret}"));
        Assert.IsTrue(tokenRequest.Headers.TryGetValues("authorization", out var authorization));
        Assert.AreEqual(expectedBasic, authorization.Single());
        StringAssert.Contains(handler.Bodies[tokenIndex], "code_verifier=fixture-verifier");
        StringAssert.Contains(handler.Bodies[tokenIndex], "grant_type=authorization_code");

        var energyRequest = handler.Requests.First(
            request => request.RequestUri!.AbsolutePath == $"/energy/v2/vehicles/{Vin}/state");
        Assert.IsTrue(energyRequest.Headers.TryGetValues("vcc-api-key", out var apiKeyValues));
        Assert.AreEqual(ApiKey, apiKeyValues.Single());
        Assert.IsTrue(energyRequest.Headers.TryGetValues("authorization", out var bearerValues));
        Assert.AreEqual($"Bearer {AccessToken}", bearerValues.Single());
    }

    [TestMethod]
    public async Task OptionalLogicalPathsMapToTheirConnectedVehicleEnergyAndLocationResources()
    {
        var handler = new FakeHandler();
        var transport = NewTransport(handler);
        var headers = new Dictionary<string, string> { ["vin"] = Vin };
        (string Logical, string External)[] paths =
        [
            ("/now-status/statistics", $"/connected-vehicle/v2/vehicles/{Vin}/statistics"),
            ("/now-status/brakes", $"/connected-vehicle/v2/vehicles/{Vin}/brakes"),
            ("/now-status/warnings", $"/connected-vehicle/v2/vehicles/{Vin}/warnings"),
            ("/now-status/engine-diagnostics", $"/connected-vehicle/v2/vehicles/{Vin}/engine"),
            ("/now-status/energy-capabilities", $"/energy/v2/vehicles/{Vin}/capabilities"),
            ("/now-status/location", $"/location/v1/vehicles/{Vin}/location")
        ];

        foreach (var (logical, _) in paths)
        {
            await transport.SendAsync(logical, headers, null, CancellationToken.None);
        }

        CollectionAssert.AreEqual(paths.Select(path => path.External).ToArray(),
            handler.Requests.Select(request => request.RequestUri!.AbsolutePath).ToArray());
    }

    [TestMethod]
    public async Task ARateLimitedGetMapsRetryAfterAndErrorCodeIntoTheResponse()
    {
        var handler = new FakeHandler();
        handler.Set($"/energy/v2/vehicles/{Vin}/state",
            new VolvoHttpResponse(429, null, TimeSpan.FromSeconds(30), "rate_limited"));
        var transport = NewTransport(handler);

        var response = await transport.SendAsync(
            VolvoHttpTransport.EnergyPath,
            new Dictionary<string, string> { ["vin"] = Vin }, null, CancellationToken.None);

        Assert.AreEqual(429, response.StatusCode);
        Assert.AreEqual(TimeSpan.FromSeconds(30), response.RetryAfter);
        Assert.AreEqual("rate_limited", response.ErrorCode);
        Assert.AreEqual($"/energy/v2/vehicles/{Vin}/state", handler.Requests.Single().RequestUri!.AbsolutePath);
    }

    [TestMethod]
    public async Task AnUnauthorizedTokenResponseMapsToUnauthorizedAndNeverEchoesTheSecret()
    {
        var handler = new FakeHandler();
        handler.Set(TokenPath, new VolvoHttpResponse(
            401, $"{{\"error_description\":\"rejected {ClientSecret}\"}}", null, "unauthorized"));
        var transport = NewTransport(handler);

        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => transport.LoginAsync("fixture-code", "fixture-verifier", VolvoHttpTransport.DefaultRedirectUri));
        Assert.IsFalse(failure.Message.Contains(ClientSecret, StringComparison.Ordinal));
        Assert.IsNull(transport.AdoptableGrant);

        var response = await transport.SendAsync(
            VolvoHttpTransport.TokenPath, EmptyHeaders, "grant_type=authorization_code", CancellationToken.None);
        Assert.AreEqual(401, response.StatusCode);
        Assert.AreEqual("unauthorized", response.ErrorCode);
        Assert.IsFalse(response.ToString().Contains(ClientSecret, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task MalformedTokenJsonIsReportedAndStoresNoGrant()
    {
        var handler = new FakeHandler();
        handler.Set(TokenPath, new VolvoHttpResponse(200, "not-json", null, null));
        var transport = NewTransport(handler);

        var response = await transport.SendAsync(
            VolvoHttpTransport.TokenPath, EmptyHeaders, "grant_type=authorization_code", CancellationToken.None);
        Assert.AreEqual(200, response.StatusCode);
        Assert.AreEqual("malformed_json", response.ErrorCode);
        Assert.IsNull(transport.AdoptableGrant);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => transport.LoginAsync("fixture-code", "fixture-verifier", VolvoHttpTransport.DefaultRedirectUri));
    }

    [TestMethod]
    public async Task VerificationWithoutAllowLiveMakesNoRequest()
    {
        var handler = new FakeHandler();
        var transport = NewTransport(handler);

        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => LiveVolvoVerifier.VerifyAsync(
                "fixture-code", "fixture-verifier", VolvoHttpTransport.DefaultRedirectUri,
                allowLive: false, transport: transport));

        StringAssert.Contains(failure.Message, "allowLive");
        Assert.AreEqual(0, handler.Requests.Count);
        Assert.AreEqual(0, transport.LoginCount);
        Assert.IsNull(transport.AdoptableGrant);
    }

    private static FakeHandler NewHandlerWithReadResponses()
    {
        var handler = new FakeHandler();
        handler.Set(TokenPath, new VolvoHttpResponse(200, TokenJson));
        handler.Set("/connected-vehicle/v2/vehicles", new VolvoHttpResponse(200, VehicleListJson));
        handler.Set($"/connected-vehicle/v2/vehicles/{Vin}", new VolvoHttpResponse(200, DetailJson));
        handler.Set($"/energy/v2/vehicles/{Vin}/state", new VolvoHttpResponse(200, EnergyJson));
        handler.Set($"/connected-vehicle/v2/vehicles/{Vin}/odometer", new VolvoHttpResponse(200, OdometerJson));
        handler.Set($"/connected-vehicle/v2/vehicles/{Vin}/fuel", new VolvoHttpResponse(200, FuelJson));
        handler.Set($"/connected-vehicle/v2/vehicles/{Vin}/command-accessibility",
            new VolvoHttpResponse(200, AvailabilityJson));
        return handler;
    }

    private static VolvoHttpTransport NewTransport(FakeHandler handler) =>
        new(handler, TestTimeout, ClientId, ClientSecret, ApiKey, Vin);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, VolvoHttpResponse> responses = new(StringComparer.Ordinal);

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        public void Set(string path, VolvoHttpResponse response) => responses[path] = response;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));

            var key = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!responses.TryGetValue(key, out var configured))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var message = new HttpResponseMessage((HttpStatusCode)configured.StatusCode);
            if (configured.JsonBody is not null)
            {
                message.Content = new StringContent(configured.JsonBody, Encoding.UTF8, "application/json");
            }

            if (configured.RetryAfter is { } retryAfter)
            {
                message.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
            }

            return message;
        }
    }
}
