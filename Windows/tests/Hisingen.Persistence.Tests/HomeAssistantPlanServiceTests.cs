using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The Home Assistant plan component's six services. Every call is answered by a route table, so
/// the tests prove the exact path, body and the no-fabricated-success rule without a network.
/// </summary>
[TestClass]
public sealed class HomeAssistantPlanServiceTests
{
    private static readonly Uri BaseUri = new("https://ha.example.invalid/");
    private const string Token = "fixture-plan-token-not-real";

    private const string ConfigJson =
        """{"location_name":"Home","time_zone":"Europe/Stockholm","version":"2026.11.0","components":[]}""";

    private const string ScheduledStatus = """
        {"service_response":{"state":"scheduled","attributes":{
          "plan_id":"plan-1",
          "target":{"type":"add_kwh","value":12.5},
          "deadline":"2026-11-16T17:00:00+00:00",
          "windows":[{"start":"2026-11-16T02:00:00+00:00","end":"2026-11-16T03:00:00+00:00",
                      "avg_price":0.55}],
          "delivered_kwh":1.2,"remaining_kwh":11.3,"rate_kw":7.4,
          "expected_finish":"2026-11-16T15:00:00+00:00","estimated_cost":6.2,
          "currency":"SEK","price_source":"Tibber","hold":true,"override":false,
          "warnings":["rate_below_plan"],"message":"Waiting for the cheap window",
          "updated_at":"2026-11-16T12:00:00.1234567+00:00"
        }}}
        """;

    private const string ChargingStatus = """
        {"changed_states":[],"service_response":{"state":"charging","attributes":{"plan_id":"plan-1"}}}
        """;

    [TestMethod]
    public async Task PreviewUsesTheComponentServiceAndDecodesEveryStatusField()
    {
        var (client, transport) = await ConnectedClient();
        transport.Set("POST", "/api/services/hisingen_home_charging/preview_plan",
            new HomeAssistantResponse(200, ScheduledStatus));
        var plans = new HomeChargingPlanClient(client);
        var request = Request();

        var status = await plans.PreviewPlanAsync(request, Entities());

        Assert.IsNotNull(status);
        Assert.AreEqual("plan-1", status!.PlanId);
        Assert.AreEqual(HomePlanPhase.Scheduled, status.Phase);
        Assert.AreEqual(HomePlanTargetKind.AddKwh, status.Target!.Value.Kind);
        Assert.AreEqual(12.5, status.Target.Value.Value, 1e-9);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 17, 0, 0, TimeSpan.Zero), status.Deadline);
        Assert.AreEqual(1, status.Windows.Count);
        Assert.AreEqual(0.55, status.Windows[0].AveragePricePerKwh ?? -1, 1e-9);
        Assert.AreEqual(1.2, status.DeliveredKwh!.Value, 1e-9);
        Assert.AreEqual(11.3, status.RemainingKwh ?? -1, 1e-9);
        Assert.AreEqual(7.4, status.RateKw ?? -1, 1e-9);
        Assert.AreEqual(6.2, status.EstimatedCost ?? -1, 1e-9);
        Assert.AreEqual("SEK", status.Currency);
        Assert.AreEqual("Tibber", status.PriceSource);
        Assert.IsTrue(status.IsHeld);
        Assert.IsFalse(status.HasOverride);
        CollectionAssert.AreEqual(new[] { "rate_below_plan" }, status.Warnings.ToArray());
        Assert.AreEqual("Waiting for the cheap window", status.Message);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 12, 0, 0, 123, TimeSpan.Zero),
            status.UpdatedAt!.Value.ToUniversalTime());
        Assert.IsFalse(status.IsTerminal);

        var write = transport.Requests.Single(item =>
            item.Uri.AbsolutePath == "/api/services/hisingen_home_charging/preview_plan");
        Assert.AreEqual("?return_response", write.Uri.Query,
            "Home Assistant takes return_response as a query flag.");
        using var body = JsonDocument.Parse(write.Body!);
        var root = body.RootElement;
        Assert.IsFalse(root.TryGetProperty("return_response", out _),
            "return_response is a query flag, never a body key.");
        Assert.AreEqual("plan-1", root.GetProperty("plan_id").GetString());
        Assert.AreEqual("charger-1", root.GetProperty("charger_id").GetString());
        Assert.AreEqual("switch.wallbox", root.GetProperty("charger").GetProperty("switch").GetString());
        Assert.AreEqual("sensor.wallbox_state",
            root.GetProperty("charger").GetProperty("charging_state").GetString());
        Assert.AreEqual("add_kwh", root.GetProperty("target").GetProperty("type").GetString());
        Assert.AreEqual(12.5, root.GetProperty("target").GetProperty("value").GetDouble(), 1e-9);
        Assert.AreEqual("2026-11-16T17:00:00+00:00", root.GetProperty("deadline").GetString());
        Assert.AreEqual("Europe/Stockholm", root.GetProperty("time_zone").GetString());
        Assert.AreEqual("Volvo", root.GetProperty("vehicle").GetProperty("name").GetString());
        Assert.AreEqual(75d, root.GetProperty("vehicle").GetProperty("usable_capacity_kwh").GetDouble(), 1e-9);
        Assert.AreEqual(1.1, root.GetProperty("vehicle").GetProperty("charging_loss_factor").GetDouble(), 1e-9);
        Assert.AreEqual("tibber-home", root.GetProperty("price").GetProperty("tibber_home").GetString());
        Assert.AreEqual(25d,
            root.GetProperty("price").GetProperty("network_fee_ore_per_kwh").GetDouble(), 1e-9);
        Assert.AreEqual(7.4, root.GetProperty("rate_hint_kw").GetDouble(), 1e-9);
    }

    [TestMethod]
    public async Task SubmitOnlySucceedsWithAReadableStatusAndUsesTheSubmitService()
    {
        var (client, transport) = await ConnectedClient();
        transport.Set("POST", "/api/services/hisingen_home_charging/submit_plan",
            new HomeAssistantResponse(200, ScheduledStatus));
        var plans = new HomeChargingPlanClient(client);

        var status = await plans.SubmitPlanAsync(Request(), Entities());

        Assert.AreEqual(HomePlanPhase.Scheduled, status!.Phase);
        var write = transport.Requests.Single(item =>
            item.Uri.AbsolutePath == "/api/services/hisingen_home_charging/submit_plan");
        Assert.AreEqual("?return_response", write.Uri.Query);
        using var body = JsonDocument.Parse(write.Body!);
        Assert.IsFalse(body.RootElement.TryGetProperty("return_response", out _));
    }

    [TestMethod]
    public async Task ServiceResponseEnvelopesParseForPreviewSubmitAndStatus()
    {
        var (client, transport) = await ConnectedClient();
        foreach (var service in new[] { "preview_plan", "submit_plan", "get_status" })
        {
            transport.Set("POST", "/api/services/hisingen_home_charging/" + service,
                new HomeAssistantResponse(200, ChargingStatus));
        }

        var plans = new HomeChargingPlanClient(client);

        Assert.AreEqual(HomePlanPhase.Charging, (await plans.PreviewPlanAsync(Request(), Entities()))!.Phase);
        Assert.AreEqual(HomePlanPhase.Charging, (await plans.SubmitPlanAsync(Request(), Entities()))!.Phase);
        Assert.AreEqual(HomePlanPhase.Charging, (await plans.GetStatusAsync("charger-1"))!.Phase);

        foreach (var service in new[] { "preview_plan", "submit_plan", "get_status" })
        {
            var write = transport.Requests.Single(item =>
                item.Uri.AbsolutePath == "/api/services/hisingen_home_charging/" + service);
            Assert.AreEqual("?return_response", write.Uri.Query);
            using var body = JsonDocument.Parse(write.Body!);
            Assert.IsFalse(body.RootElement.TryGetProperty("return_response", out _),
                "return_response is a query flag, never a body key.");
        }
    }

    [TestMethod]
    public async Task ControlServicesNameOnlyTheCharger()
    {
        var (client, transport) = await ConnectedClient();
        foreach (var service in new[] { "cancel_plan", "pause_plan", "resume_plan", "get_status" })
        {
            transport.Set("POST", "/api/services/hisingen_home_charging/" + service,
                new HomeAssistantResponse(200,
                    """{"changed_states":[],"service_response":{"state":"holding","attributes":{}}}"""));
        }

        var plans = new HomeChargingPlanClient(client);
        await plans.CancelPlanAsync("charger-1");
        await plans.PausePlanAsync("charger-1");
        await plans.ResumePlanAsync("charger-1");
        await plans.GetStatusAsync("charger-1");

        foreach (var service in new[] { "cancel_plan", "pause_plan", "resume_plan", "get_status" })
        {
            var write = transport.Requests.Single(item =>
                item.Uri.AbsolutePath == "/api/services/hisingen_home_charging/" + service);
            Assert.AreEqual("?return_response", write.Uri.Query);
            using var body = JsonDocument.Parse(write.Body!);
            Assert.AreEqual("charger-1", body.RootElement.GetProperty("charger_id").GetString());
            Assert.AreEqual(1, body.RootElement.EnumerateObject().Count(),
                "A control call must not carry a plan, target or response flag it could rewrite.");
            Assert.IsFalse(body.RootElement.TryGetProperty("return_response", out _));
        }
    }

    [TestMethod]
    public async Task AnAcceptedCallWithoutAStatusIsAFailure()
    {
        var (client, transport) = await ConnectedClient();
        var plans = new HomeChargingPlanClient(client);
        foreach (var answer in new[]
        {
            """{"service_response":{}}""",
            """{"changed_states":[]}""",
            "{}",
            string.Empty
        })
        {
            transport.Set("POST", "/api/services/hisingen_home_charging/submit_plan",
                new HomeAssistantResponse(200, answer));

            var failure = await Assert.ThrowsExactlyAsync<HomeChargingPlanException>(
                () => plans.SubmitPlanAsync(Request(), Entities()));

            Assert.AreEqual(HomeChargingPlanFailure.MalformedResponse, failure.Failure);
        }
    }

    [TestMethod]
    public async Task ARefusedCallMapsToTheReaderFacingFailure()
    {
        var (client, transport) = await ConnectedClient();
        var plans = new HomeChargingPlanClient(client);

        transport.Set("POST", "/api/services/hisingen_home_charging/preview_plan",
            new HomeAssistantResponse(404, "{}"));
        var missing = await Assert.ThrowsExactlyAsync<HomeChargingPlanException>(
            () => plans.PreviewPlanAsync(Request(), Entities()));
        Assert.AreEqual(HomeChargingPlanFailure.ComponentNotInstalled, missing.Failure);

        transport.Set("POST", "/api/services/hisingen_home_charging/preview_plan",
            new HomeAssistantResponse(400,
                """{"message":"Service hisingen_home_charging.preview_plan not found"}"""));
        var uninstalled = await Assert.ThrowsExactlyAsync<HomeChargingPlanException>(
            () => plans.PreviewPlanAsync(Request(), Entities()));
        Assert.AreEqual(HomeChargingPlanFailure.ComponentNotInstalled, uninstalled.Failure);

        transport.Set("POST", "/api/services/hisingen_home_charging/preview_plan",
            new HomeAssistantResponse(401, "{}"));
        var unauthorized = await Assert.ThrowsExactlyAsync<HomeChargingPlanException>(
            () => plans.PreviewPlanAsync(Request(), Entities()));
        Assert.AreEqual(HomeChargingPlanFailure.Rejected, unauthorized.Failure);

        transport.Set("POST", "/api/services/hisingen_home_charging/preview_plan",
            new HomeAssistantResponse(500, "{}"));
        var unreachable = await Assert.ThrowsExactlyAsync<HomeChargingPlanException>(
            () => plans.PreviewPlanAsync(Request(), Entities()));
        Assert.AreEqual(HomeChargingPlanFailure.Unreachable, unreachable.Failure);
        Assert.IsFalse(unreachable.Message.Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public void ParseStatusAcceptsTheEntityKeyedSensorShapeAndRejectsAnUnknownPhase()
    {
        var keyed = HomeChargingPlanClient.ParseStatus(
            """{"sensor.plan":{"state":"charging","attributes":{"plan_id":"p"}}}""");
        Assert.IsNotNull(keyed);
        Assert.AreEqual(HomePlanPhase.Charging, keyed!.Phase);

        Assert.IsNull(HomeChargingPlanClient.ParseStatus(
            """{"state":"teleporting","attributes":{}}"""));
        Assert.IsNull(HomeChargingPlanClient.ParseStatus("not json"));
        Assert.IsNull(HomeChargingPlanClient.ParseStatus("{}"));
    }

    [TestMethod]
    public void TimestampsKeepMillisecondsAndAcceptAZoneLessVendorLabel()
    {
        Assert.AreEqual(
            new DateTimeOffset(2026, 11, 16, 12, 0, 0, 123, TimeSpan.Zero),
            HomeChargingPlanClient.ParseTimestamp("2026-11-16T12:00:00.1234567+00:00")!.Value.ToUniversalTime());
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero),
            HomeChargingPlanClient.ParseTimestamp("2026-11-16T12:00:00+00:00"));
        Assert.IsNull(HomeChargingPlanClient.ParseTimestamp("not a time"));
    }

    [TestMethod]
    public async Task ServiceNamesAreValidatedBeforeARequestIsSent()
    {
        var (client, transport) = await ConnectedClient();
        var before = transport.Requests.Count;

        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            client.CallServiceAsync("hisingen_home_charging/extra", "preview_plan", "{}", CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            client.CallServiceAsync("hisingen_home_charging", "preview plan", "{}", CancellationToken.None));

        Assert.AreEqual(before, transport.Requests.Count);
    }

    private static HomeChargingPlanRequest Request() => new()
    {
        PlanId = "plan-1",
        ChargerId = "charger-1",
        Target = new HomePlanTarget(HomePlanTargetKind.AddKwh, 12.5),
        Deadline = new DateTimeOffset(2026, 11, 16, 17, 0, 0, TimeSpan.Zero),
        TimeZoneIdentifier = "Europe/Stockholm",
        VehicleName = "Volvo",
        UsableCapacityKwh = 75,
        ChargingLossFactor = 1.1,
        TibberHome = "tibber-home",
        NetworkFeeOrePerKwh = 25,
        RateHintKw = 7.4
    };

    private static HomeChargerEntityMap Entities() => new()
    {
        ChargingState = "sensor.wallbox_state",
        Power = "sensor.wallbox_power",
        SessionEnergy = "sensor.wallbox_energy",
        ChargingSwitch = "switch.wallbox",
        ChargingEnabled = "binary_sensor.wallbox_enabled",
        VehicleBattery = "sensor.car_battery"
    };

    private static async Task<(HomeAssistantClient Client, FakeTransport Transport)> ConnectedClient()
    {
        var transport = new FakeTransport();
        transport.Set("GET", "/api/", new HomeAssistantResponse(200, "{}"));
        transport.Set("GET", "/api/config", new HomeAssistantResponse(200, ConfigJson));
        var client = new HomeAssistantClient(new InMemoryCredentialStore(), transport);
        await client.SetUpAsync(BaseUri, Token);
        return (client, transport);
    }

    private sealed class FakeTransport : IHomeAssistantTransport
    {
        private readonly Dictionary<string, Queue<HomeAssistantResponse>> routes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HomeAssistantResponse> defaults = new(StringComparer.Ordinal);

        public List<HomeAssistantRequest> Requests { get; } = [];

        public void Set(string method, string path, params HomeAssistantResponse[] responses)
        {
            var key = $"{method} {path}";
            routes[key] = new Queue<HomeAssistantResponse>(responses);
            defaults[key] = responses[^1];
        }

        public Task<HomeAssistantResponse> SendAsync(HomeAssistantRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            var key = $"{request.Method} {request.Uri.AbsolutePath}";
            if (routes.TryGetValue(key, out var queue) && queue.Count > 0)
            {
                return Task.FromResult(queue.Dequeue());
            }

            return Task.FromResult(defaults.GetValueOrDefault(key, new HomeAssistantResponse(404, "{}")));
        }

        public IHomeAssistantSocket OpenSocket(Uri url) =>
            throw new NotSupportedException("Plan calls use REST only.");
    }
}
