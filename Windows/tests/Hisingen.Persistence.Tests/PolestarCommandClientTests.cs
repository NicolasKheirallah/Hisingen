using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>The wire shape and outcomes of Polestar commands, against a fake handler. No test
/// reaches a network, and every VIN and token is invented.</summary>
[TestClass]
public sealed class PolestarCommandClientTests
{
    private const string Vin = "YSMTEST0000000042";
    private static readonly PolestarCommandTokens Tokens = new("read-token", "command-token");
    private static readonly Dictionary<string, string> None = [];

    [TestMethod]
    public async Task DiscoveryFailureIsDistinctFromAProfileWithNoCommands()
    {
        var noHost = Client(new Handler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsExactlyAsync<PolestarCommandProfileUnavailableException>(() =>
            noHost.ReadCommandProfileAsync(Vin, Tokens.AccessToken));

        var validEmpty = Client(new Handler(request =>
            request.Method == HttpMethod.Get ? Discovery() : Reply([])));
        Assert.IsEmpty((await validEmpty.ReadCommandProfileAsync(Vin, Tokens.AccessToken)).Supported);
    }

    [TestMethod]
    public void CachedCommandProfileRetriesBeforeItExpiresAndCannotCrossVehicleScope()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var scope = new TripHistoryScope("polestar", "account", Vin);
        var profile = new PolestarCommandCapabilitySnapshot(scope, now,
            new PolestarCommandProfile(new HashSet<CommandCase> { CommandCase.StartClimate }));

        Assert.IsFalse(profile.IsRefreshDue(now.AddMinutes(4)));
        Assert.IsTrue(profile.IsRefreshDue(now.AddMinutes(5)));
        Assert.IsTrue(profile.CanUseFor(scope, now.AddMinutes(10)));
        Assert.IsFalse(profile.CanUseFor(scope, now.AddMinutes(15)));
        Assert.IsFalse(profile.CanUseFor(new TripHistoryScope("polestar", "another-account", Vin), now));
    }

    [TestMethod]
    public async Task ClimateEncodesOnlyExplicitHeatingSettingsAndRejectsInvalidValues()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery() : Reply(Invocation(status: 1)));
        var values = new Dictionary<string, string>
        {
            ["temperature"] = "21.5",
            ["frontLeftSeat"] = "0",
            ["rearRightSeat"] = "3",
            ["steeringWheel"] = "2"
        };
        var scope = new TripHistoryScope("polestar", "default", Vin);
        var request = new CommandRequest(CommandCase.StartClimate, scope, values, "remoteCommands", "StartClimate", false);
        Assert.IsTrue(CommandParameters.Validate(request, out _));
        Assert.IsTrue((await Client(handler).SendAsync(CommandCase.StartClimate, Vin, values, Tokens)).Accepted);
        var payload = ProtoMessage.TryParse(handler.Requests[1].Body[5..])!;
        Assert.AreEqual(1UL, payload.Number(5));
        Assert.AreEqual(4UL, payload.Number(6));
        Assert.AreEqual(3UL, payload.Number(8));
        Assert.IsNull(payload.Number(4));
        Assert.IsNull(payload.Number(7));

        values["temperature"] = "21.25";
        Assert.IsFalse(CommandParameters.Validate(request, out _));
        Assert.IsFalse((await Client(handler).SendAsync(CommandCase.StartClimate, Vin, values, Tokens)).Accepted);
        values["temperature"] = "21.5";
        values["frontLeftSeat"] = "4";
        Assert.IsFalse(CommandParameters.Validate(request, out _));
        Assert.IsFalse((await Client(handler).SendAsync(CommandCase.StartClimate, Vin, values, Tokens)).Accepted);
        Assert.AreEqual(2, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ClimateEncodesEveryExplicitSeatAndTheSteeringWheel()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery() : Reply(Invocation(status: 1)));
        var values = new Dictionary<string, string>
        {
            ["temperature"] = "22.5",
            ["frontLeftSeat"] = "1",
            ["frontRightSeat"] = "2",
            ["rearLeftSeat"] = "3",
            ["rearRightSeat"] = "0",
            ["steeringWheel"] = "1"
        };

        Assert.IsTrue((await Client(handler).SendAsync(
            CommandCase.StartClimate, Vin, values, Tokens)).Accepted);

        var payload = ProtoMessage.TryParse(handler.Requests[1].Body[5..])!;
        Assert.AreEqual(3UL, payload.Number(4));
        Assert.AreEqual(2UL, payload.Number(5));
        Assert.AreEqual(1UL, payload.Number(6));
        Assert.AreEqual(4UL, payload.Number(7));
        Assert.AreEqual(2UL, payload.Number(8));
    }

    [TestMethod]
    public async Task ClimateTimerMaximumComesOnlyFromTheSelectedVehicle()
    {
        var car = new ProtoWriter().String(1, Vin)
            .Message(37, new ProtoWriter().Int(8, 1).Int(10, 1)
                .Message(6, new ProtoWriter().Int(1, 0))
                .Message(13, new ProtoWriter().Int(2, 1).Int(7, 5)));
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery() : Reply(new ProtoWriter().Message(1, new ProtoWriter().Message(1, car)).ToArray()));
        var profile = await Client(handler).ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        Assert.AreEqual(5, profile.ClimateTimerMaximum);
        Assert.IsTrue(profile.FrontSeatHeating);
        Assert.IsTrue(profile.SteeringWheelHeating);
        Assert.AreEqual(false, profile.AdvertisedCapabilities![VehicleCapability.ClimateTemperature]);
        Assert.IsTrue(profile.AdvertisedCapabilities[VehicleCapability.SeatHeating]);
        Assert.IsFalse(profile.AdvertisedCapabilities.ContainsKey(VehicleCapability.EngineStart));
        Assert.IsTrue(profile.Supported.Contains(CommandCase.SetClimateTimer));
        Assert.IsNull((await Client(handler).ReadCommandProfileAsync("YSMTEST0000000001", Tokens.AccessToken)).ClimateTimerMaximum);
    }

    [TestMethod]
    public async Task BackendCapabilityInspectorReadsIdentityEquipmentAndControlSettings()
    {
        var charging = new ProtoWriter()
            .String(3, "BAT-9000")
            .Int(2, 3)
            .Int(16, 8)
            .Int(13, 4)
            .Int(18, 6)
            .Int(17, 1)
            .Int(4, 1)
            .Int(29, 1)
            .Int(36, 1);
        var locks = new ProtoWriter().Int(6, 1);
        var climate = new ProtoWriter().Int(8, 1).Int(9, 1).Int(10, 1)
            .Message(13, new ProtoWriter().Int(7, 5));
        var car = new ProtoWriter()
            .String(1, Vin)
            .String(9, "P3.1.9")
            .Int(43, 5)
            .Int(46, 1)
            .String(47, "CODE1-CODE2")
            .Int(70, 1)
            .Int(99, 7)
            .Message(35, charging)
            .Message(36, locks)
            .Message(37, climate);
        var myCar = new ProtoWriter().Message(1, car).Int(2, 1).Int(3, 0)
            .String(4, "ABC 123");
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery()
            : Reply(new ProtoWriter().Message(1, myCar).ToArray()));

        var profile = await Client(handler).ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        var backend = profile.Backend!;

        Assert.AreEqual(true, backend.AccountLinked);
        Assert.AreEqual(false, backend.AccountOwner);
        Assert.AreEqual("ABC 123", backend.RegistrationPlate);
        Assert.AreEqual("P3.1.9", backend.InstalledSoftwareVersion);
        Assert.AreEqual("BAT-9000", backend.BatterySerial);
        Assert.AreEqual(true, backend.PerformanceSoftwareUpgrade);
        Assert.AreEqual(true, backend.SunroofControl);
        Assert.AreEqual(true, backend.PlugAndCharge);
        Assert.AreEqual(8, backend.ControlSettings!.ChargeLocationMaximum);
        Assert.AreEqual(4, backend.ControlSettings.TimersPerLocationMaximum);
        Assert.AreEqual(6, backend.ControlSettings.DepartureTimesPerLocationMaximum);
        Assert.AreEqual(5, backend.ControlSettings.ClimateTimerMaximum);
        Assert.AreEqual(true, backend.ControlSettings.LocationDepartureTimes);
        Assert.AreEqual(true, backend.ControlSettings.LocationOptimisation);
        Assert.IsTrue(backend.Equipment!.Any(field => field.Title == "Doors" && field.Value == "5"));
        Assert.IsTrue(backend.Equipment!.Any(field => field.Title == "Charge port" && field.Value == "Right"));
        Assert.IsNotNull(backend.RawFields);
        Assert.IsTrue(backend.RawFields!.Any(field => field.StartsWith("99:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task RawCapabilityFieldsRenderBinaryAsHexStringsAsTextAndScalarsAsNumbers()
    {
        // Unknown fields must never be blind-decoded as UTF-8: a binary length-delimited
        // payload renders as hex instead of replacement-char tofu, while a valid string
        // and a varint keep their readable rendering.
        var car = new ProtoWriter()
            .String(1, Vin)
            .Bytes(92, [0xFF, 0x00, 0xFE, 0x80])
            .String(93, "raw-label")
            .Int(94, 42)
            .Bytes(95, [0x01, 0x02])
            .Float(97, 1.5f);
        var myCar = new ProtoWriter().Message(1, car);
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery()
            : Reply(new ProtoWriter().Message(1, myCar).ToArray()));

        var profile = await Client(handler).ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        var raw = profile.Backend!.RawFields!;

        Assert.IsNotNull(raw);
        CollectionAssert.Contains(raw.ToArray(), "92: FF00FE80");
        CollectionAssert.Contains(raw.ToArray(), "93: raw-label");
        CollectionAssert.Contains(raw.ToArray(), "94: 42");
        CollectionAssert.Contains(raw.ToArray(), "95: 0102");
        CollectionAssert.Contains(raw.ToArray(), "97: 1.5");
        Assert.IsFalse(raw.Any(field => field.Contains('\uFFFD')),
            "A binary raw field rendered replacement-char tofu instead of hex.");
    }

    [TestMethod]
    public async Task ScheduleCommandsEncodeTheirValuesAndUseReadGrant()
    {
        var handler = new Handler(request => Reply(request.RequestUri!.AbsolutePath.Contains("SetGlobalChargeTimer")
            ? new ProtoWriter().Int(2, 1).ToArray() : new ProtoWriter().Int(3, 1).ToArray()));
        var client = Client(handler);
        var charge = await client.SendAsync(CommandCase.SetGlobalChargeTimer, Vin,
            new Dictionary<string, string> { ["start"] = "22:30", ["stop"] = "06:15", ["active"] = "false" }, Tokens);
        var climate = await client.SendAsync(CommandCase.SetClimateTimer, Vin,
            new Dictionary<string, string> { ["start"] = "07:45", ["id"] = "timer-1", ["index"] = "2", ["weekdays"] = "mon,wed,fri" }, Tokens);

        Assert.IsTrue(charge.Accepted);
        Assert.IsTrue(climate.Accepted);
        Assert.AreEqual("read-token", handler.Requests[0].Token);
        Assert.AreEqual("read-token", handler.Requests[1].Token);
        StringAssert.EndsWith(handler.Requests[0].Url, "/pccs.chronos.services.v2.GlobalChargeTimerService/SetGlobalChargeTimer");
        StringAssert.EndsWith(handler.Requests[1].Url, "/pccs.chronos.services.v1.ParkingClimateTimerService/SetTimers");
        var chargeRequest = ProtoMessage.TryParse(handler.Requests[0].Body[5..])!;
        var chargeTimer = ProtoMessage.TryParse(chargeRequest.Data(2)!)!;
        var start = ProtoMessage.TryParse(chargeTimer.Data(1)!)!;
        var stop = ProtoMessage.TryParse(chargeTimer.Data(2)!)!;
        Assert.AreEqual(22UL, start.Number(1));
        Assert.AreEqual(30UL, start.Number(2));
        Assert.AreEqual(6UL, stop.Number(1));
        Assert.AreEqual(15UL, stop.Number(2));
        Assert.AreEqual(0UL, chargeTimer.Number(3));
        var climateRequest = ProtoMessage.TryParse(handler.Requests[1].Body[5..])!;
        var climateTimer = ProtoMessage.TryParse(climateRequest.Data(2)!)!;
        Assert.AreEqual("timer-1", System.Text.Encoding.UTF8.GetString(climateTimer.Data(1)!));
        Assert.AreEqual(2UL, climateTimer.Number(2));
        Assert.AreEqual(1UL, climateTimer.Number(4));
        Assert.AreEqual(1UL, climateTimer.Number(5));
        CollectionAssert.AreEqual(new byte[] { 1, 3, 5 }, climateTimer.Data(6));
    }

    [TestMethod]
    public async Task OtaWritesUseTheSoftwareIdAndTheSchedulerService()
    {
        var paths = new List<string>();
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (path.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1,
                    new ProtoWriter().String(1, "sw-42").Int(4, 3)).ToArray());
            }

            if (path.EndsWith("/GetSchedule", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1,
                    new ProtoWriter().Int(1, 2).Int(2, 120).String(4, "sw-42")).ToArray());
            }

            return Reply(new ProtoWriter().Message(1, new ProtoWriter().Int(1, 3)).ToArray());
        });
        var client = Client(handler);

        var scheduled = await client.SendAsync(CommandCase.ScheduleOta, Vin,
            new Dictionary<string, string> { ["minutes"] = "120" }, Tokens);
        var installed = await client.SendAsync(CommandCase.InstallOtaNow, Vin, None, Tokens);
        var cancelled = await client.SendAsync(CommandCase.CancelOta, Vin, None, Tokens);

        Assert.IsTrue(scheduled.Accepted);
        Assert.IsTrue(installed.Accepted);
        Assert.IsTrue(cancelled.Accepted);
        StringAssert.EndsWith(paths[0], "/ota_mobcache.OtaDiscoveryService/GetSoftwareInfo");
        StringAssert.EndsWith(paths[1], "/ota_mobcache.SchedulerService/GetSchedule");
        StringAssert.EndsWith(paths[2], "/ota_mobcache.SchedulerService/Schedule");
        StringAssert.EndsWith(paths[5], "/ota_mobcache.SchedulerService/InstallNow");
        StringAssert.EndsWith(paths[8], "/ota_mobcache.SchedulerService/CancelSchedule");
        Assert.IsTrue(handler.Requests.Where(request => request.Url.Contains("ota_mobcache")).All(
            request => request.Token == "read-token"));

        var scheduleRequest = handler.Requests.FirstOrDefault(request =>
            request.Url.Contains("ota_mobcache.SchedulerService/Schedule", StringComparison.Ordinal));
        Assert.IsNotNull(scheduleRequest.Url, string.Join("\n", handler.Requests.Select(request => request.Url)));
        var schedule = ProtoMessage.TryParse(scheduleRequest.Body[5..])!;
        Assert.AreEqual(Vin, System.Text.Encoding.UTF8.GetString(schedule.Data(1)!));
        Assert.AreEqual(120UL, schedule.Number(2));
        Assert.AreEqual("sw-42", System.Text.Encoding.UTF8.GetString(schedule.Data(3)!));
        var installRequest = handler.Requests.FirstOrDefault(request =>
            request.Url.Contains("ota_mobcache.SchedulerService/InstallNow", StringComparison.Ordinal));
        Assert.IsNotNull(installRequest.Url);
        var install = ProtoMessage.TryParse(installRequest.Body[5..])!;
        Assert.AreEqual("sw-42", System.Text.Encoding.UTF8.GetString(install.Data(2)!));
    }

    [TestMethod]
    public async Task AnUpdateThatIsNotDownloadedIsNeverScheduled()
    {
        var writes = 0;
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1,
                    new ProtoWriter().String(1, "sw-42").Int(4, 2)).ToArray());
            }

            if (path.EndsWith("/GetSchedule", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1, new ProtoWriter().Int(1, 1)).ToArray());
            }

            writes++;
            return Reply(new ProtoWriter().Message(1, new ProtoWriter().Int(1, 3)).ToArray());
        });

        var result = await Client(handler).SendAsync(CommandCase.InstallOtaNow, Vin, None, Tokens);

        Assert.IsFalse(result.Accepted);
        StringAssert.Contains(result.Refusal, "downloading");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task OtaCommandsAreAdvertisedOnlyForACarThatReportsTheScheduler()
    {
        static ProtoWriter Car(int? otaField) => otaField is { } field
            ? new ProtoWriter().String(1, Vin).Int(field, 1)
            : new ProtoWriter().String(1, Vin);
        static PolestarCommandClient ClientFor(ProtoWriter car) =>
            Client(new Handler(request => request.Method == HttpMethod.Get
                ? Discovery()
                : Reply(new ProtoWriter().Message(1, new ProtoWriter().Message(1, car)).ToArray())));

        var supported = await ClientFor(Car(33)).ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        var absent = await ClientFor(Car(null)).ReadCommandProfileAsync(Vin, Tokens.AccessToken);

        Assert.IsTrue(supported.Supported.Contains(CommandCase.ScheduleOta));
        Assert.IsTrue(supported.Supported.Contains(CommandCase.InstallOtaNow));
        Assert.IsTrue(supported.Supported.Contains(CommandCase.CancelOta));
        Assert.IsFalse(absent.Supported.Contains(CommandCase.ScheduleOta));
    }

    [TestMethod]
    public async Task ChargeLocationWritesUseTheirOwnMethodsAndFields()
    {
        var handler = new Handler(request => Reply(
            new ProtoWriter().Int(1, 1).ToArray()));
        var client = Client(handler);

        var create = await client.SendAsync(CommandCase.CreateChargeLocationAtCar, Vin,
            new Dictionary<string, string>
            {
                ["alias"] = "Home",
                ["amps"] = "16",
                ["soc"] = "40",
                ["optimisedCharging"] = "true"
            }, Tokens);
        var rename = await client.SendAsync(CommandCase.UpdateChargeLocationAlias, Vin,
            new Dictionary<string, string> { ["id"] = "loc-1", ["alias"] = "Work" }, Tokens);
        var amps = await client.SendAsync(CommandCase.UpdateChargeLocationAmpLimit, Vin,
            new Dictionary<string, string> { ["id"] = "loc-1", ["amps"] = "12" }, Tokens);
        var minimum = await client.SendAsync(CommandCase.UpdateChargeLocationMinimumSoc, Vin,
            new Dictionary<string, string> { ["id"] = "loc-1", ["percent"] = "35" }, Tokens);
        var optimised = await client.SendAsync(CommandCase.SetChargeLocationOptimisedCharging, Vin,
            new Dictionary<string, string> { ["id"] = "loc-1", ["enabled"] = "false" }, Tokens);
        var delete = await client.SendAsync(CommandCase.DeleteChargeLocation, Vin,
            new Dictionary<string, string> { ["id"] = "loc-1" }, Tokens);

        Assert.IsTrue(create.Accepted);
        Assert.IsTrue(rename.Accepted);
        Assert.IsTrue(amps.Accepted);
        Assert.IsTrue(minimum.Accepted);
        Assert.IsTrue(optimised.Accepted);
        Assert.IsTrue(delete.Accepted);
        StringAssert.EndsWith(handler.Requests[0].Url,
            "/pccs.chronos.services.v1.ChargeLocationService/CreateAtTheCarLocation");
        StringAssert.EndsWith(handler.Requests[1].Url,
            "/pccs.chronos.services.v1.ChargeLocationService/UpdateAlias");
        StringAssert.EndsWith(handler.Requests[3].Url,
            "/pccs.chronos.services.v1.ChargeLocationService/UpdateMinimumSoc");
        StringAssert.EndsWith(handler.Requests[5].Url,
            "/pccs.chronos.services.v1.ChargeLocationService/DeleteLocation");

        var created = ProtoMessage.TryParse(handler.Requests[0].Body[5..])!;
        Assert.AreEqual("Home", System.Text.Encoding.UTF8.GetString(created.Data(2)!));
        Assert.AreEqual(16UL, created.Number(3));
        Assert.AreEqual(40UL, created.Number(4));
        Assert.AreEqual(1UL, created.Number(5));
        var renamed = ProtoMessage.TryParse(handler.Requests[1].Body[5..])!;
        Assert.AreEqual("loc-1", System.Text.Encoding.UTF8.GetString(renamed.Data(2)!));
        Assert.AreEqual("Work", System.Text.Encoding.UTF8.GetString(renamed.Data(3)!));
        var optimisedBody = ProtoMessage.TryParse(handler.Requests[4].Body[5..])!;
        Assert.AreEqual(0UL, optimisedBody.Number(3));
        var deleted = ProtoMessage.TryParse(handler.Requests[5].Body[5..])!;
        Assert.AreEqual("loc-1", System.Text.Encoding.UTF8.GetString(deleted.Data(2)!));
    }

    [TestMethod]
    public async Task InvalidScheduleValuesNeverReachTheTransport()
    {
        var handler = new Handler(_ => throw new InvalidOperationException("Unexpected request."));
        var client = Client(handler);
        var invalid = new (CommandCase Command, Dictionary<string, string> Parameters)[]
        {
            (CommandCase.SetGlobalChargeTimer, new() { ["start"] = "24:00", ["stop"] = "06:00" }),
            (CommandCase.SetGlobalChargeTimer, new() { ["start"] = "22:00", ["stop"] = "06:00", ["weekdays"] = "mon" }),
            (CommandCase.SetClimateTimer, new() { ["start"] = "07:00", ["weekdays"] = "mon,mon" }),
            (CommandCase.SetClimateTimer, new() { ["start"] = "07:00", ["active"] = "perhaps" })
        };
        foreach (var (command, values) in invalid)
        {
            Assert.IsFalse((await client.SendAsync(command, Vin, values, Tokens)).Accepted);
        }
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task LockGoesToTheDiscoveredHostWithTheCommandToken()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery()
            : Reply(Invocation(status: 6)));

        var result = await Client(handler).SendAsync(CommandCase.Lock, Vin, None, Tokens);

        Assert.IsTrue(result.Accepted);
        var sent = handler.Requests[1];
        Assert.AreEqual("https://c3.example.invalid/invocation.InvocationService/Lock", sent.Url);
        Assert.AreEqual("command-token", sent.Token);
        Assert.AreEqual(Vin, sent.Vin);
        Assert.AreEqual(HttpVersion.Version20, sent.Version);
        // gRPC frame, then {1: {1: vin}, 2: 0} exactly as the macOS encoder writes it.
        byte[] expected = [0x0A, 0x13, 0x0A, 0x11, .. System.Text.Encoding.UTF8.GetBytes(Vin), 0x10, 0x00];
        CollectionAssert.AreEqual(Frame(expected), sent.Body);
    }

    [TestMethod]
    public async Task InvocationStatusesKeepAcceptedDeliveredAndCompletedDistinct()
    {
        foreach (var (status, stage) in new[]
                 {
                     ((byte)1, ProviderCommandStage.Accepted),
                     ((byte)4, ProviderCommandStage.Delivered),
                     ((byte)6, ProviderCommandStage.Completed)
                 })
        {
            var handler = new Handler(request => request.Method == HttpMethod.Get
                ? Discovery()
                : Reply(Invocation(status)));
            var result = await Client(handler).SendAsync(CommandCase.Lock, Vin, None, Tokens);

            Assert.IsTrue(result.Accepted, status.ToString());
            Assert.AreEqual(stage, result.Stage, status.ToString());
            Assert.IsNotNull(result.Receipt, status.ToString());
        }
    }

    [TestMethod]
    public async Task EachInvocationUsesItsOwnMethodAndActionValue()
    {
        var cases = new (CommandCase Command, string Method, byte Action)[]
        {
            (CommandCase.Unlock, "Unlock", 0), (CommandCase.UnlockTrunk, "Unlock", 1),
            (CommandCase.OpenTailgate, "TailgateControl", 1), (CommandCase.CloseTailgate, "TailgateControl", 2),
            (CommandCase.OpenWindows, "WindowControl", 1), (CommandCase.CloseWindows, "WindowControl", 2),
            (CommandCase.HonkAndFlash, "HonkFlash", 0), (CommandCase.HonkHorn, "HonkFlash", 1),
            (CommandCase.FlashLights, "HonkFlash", 2), (CommandCase.StartPreCleaning, "PreCleaning", 1),
            (CommandCase.StopPreCleaning, "PreCleaning", 0)
        };
        foreach (var (command, method, action) in cases)
        {
            var handler = new Handler(request => request.Method == HttpMethod.Get
                ? Discovery()
                : Reply(Invocation(status: 1)));

            await Client(handler).SendAsync(command, Vin, None, Tokens);

            Assert.IsTrue(handler.Requests[1].Url.EndsWith("/" + method, StringComparison.Ordinal), command.ToString());
            Assert.AreEqual(action, handler.Requests[1].Body[^1], command.ToString());
        }
    }

    [TestMethod]
    public async Task AVehicleCommandWithoutAuthorizationSendsNothing()
    {
        var handler = new Handler(_ => throw new InvalidOperationException("Nothing should be sent."));

        var result = await Client(handler).SendAsync(
            CommandCase.Unlock, Vin, None, new PolestarCommandTokens("read-token", null));

        Assert.IsFalse(result.Accepted);
        StringAssert.Contains(result.Refusal, "Authorize remote commands");
        Assert.AreEqual(0, handler.Requests.Count);
    }

    [TestMethod]
    public async Task CapabilitiesUseTheMatchingVinAndPreserveCommandVariants()
    {
        var anotherCar = new ProtoWriter().String(1, "YSMTEST0000000001")
            .Message(36, new ProtoWriter().Int(2, 3).Int(5, 1));
        var selectedCar = new ProtoWriter().String(1, Vin).Int(16, 4)
            .Message(36, new ProtoWriter().Int(1, 2).Int(2, 2))
            .Message(35, new ProtoWriter().Int(8, 1)
                .Message(9, new ProtoWriter().Int(1, 1).Int(3, 8).Int(4, 16)));
        var response = new ProtoWriter()
            .Message(1, new ProtoWriter().Message(1, anotherCar))
            .Message(1, new ProtoWriter().Message(1, selectedCar));
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery()
            : Reply(response.ToArray()));

        var profile = await Client(handler).ReadCommandProfileAsync(Vin, Tokens.AccessToken);

        Assert.IsTrue(profile.Supported.SetEquals(
            [CommandCase.Lock, CommandCase.UnlockTrunk, CommandCase.FlashLights,
                CommandCase.SetChargeTarget, CommandCase.SetAmpLimit]));
        Assert.IsNull(profile.TargetMinimum);
        Assert.AreEqual(8, profile.CurrentMinimum);
        Assert.AreEqual(16, profile.CurrentMaximum);
        Assert.AreEqual("https://c3.example.invalid/car_information.CarInformation/GetMyCars",
            handler.Requests[1].Url);
        Assert.AreEqual(Tokens.AccessToken, handler.Requests[1].Token);
    }

    [TestMethod]
    public async Task GlobalChargeTimerFollowsTheChargingScheduleFlagAndKeepsASafeLegacyFallback()
    {
        static PolestarCommandClient ClientFor(ProtoWriter charging)
        {
            var car = new ProtoWriter().String(1, Vin).Message(35, charging);
            var response = new ProtoWriter()
                .Message(1, new ProtoWriter().Message(1, car)).ToArray();
            return Client(new Handler(request => request.Method == HttpMethod.Get
                ? Discovery()
                : Reply(response)));
        }

        // Charging.11 is the macOS capability. It wins over Charging.1 in either direction.
        var currentWins = await ClientFor(new ProtoWriter().Int(11, 1).Int(1, 0))
            .ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        Assert.IsTrue(currentWins.Supported.Contains(CommandCase.SetGlobalChargeTimer));
        Assert.AreEqual(true, currentWins.AdvertisedCapabilities![VehicleCapability.ChargingSchedule]);

        var currentDisables = await ClientFor(new ProtoWriter().Int(11, 0).Int(1, 1))
            .ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        Assert.IsFalse(currentDisables.Supported.Contains(CommandCase.SetGlobalChargeTimer));
        Assert.AreEqual(false, currentDisables.AdvertisedCapabilities![VehicleCapability.ChargingSchedule]);

        // Older payloads without 11 still advertise charging functions in 1.
        var legacy = await ClientFor(new ProtoWriter().Int(1, 1))
            .ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        Assert.IsTrue(legacy.Supported.Contains(CommandCase.SetGlobalChargeTimer));
        Assert.AreEqual(true, legacy.AdvertisedCapabilities![VehicleCapability.ChargingSchedule]);

        // Location-based timers (type 3) make the legacy flag unsafe to borrow for a global timer.
        var locationTimers = await ClientFor(new ProtoWriter().Int(1, 1).Int(10, 3))
            .ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        Assert.IsFalse(locationTimers.Supported.Contains(CommandCase.SetGlobalChargeTimer));
        Assert.AreEqual(false, locationTimers.AdvertisedCapabilities![VehicleCapability.ChargingSchedule]);
    }

    [TestMethod]
    public async Task LocationCommandsFollowTheChargingProfileWriteFlags()
    {
        var currentSettings = new ProtoWriter().Int(1, 1).Int(2, 1).Int(3, 6).Int(4, 64);
        var charging = new ProtoWriter()
            .Int(1, 1)
            .Int(4, 1)
            .Int(10, 3)
            .Int(16, 4)
            .Message(9, currentSettings);
        var car = new ProtoWriter().String(1, Vin).Message(35, charging);
        var response = new ProtoWriter()
            .Message(1, new ProtoWriter().Message(1, car)).ToArray();
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery()
            : Reply(response));

        var profile = await Client(handler).ReadCommandProfileAsync(Vin, Tokens.AccessToken);

        foreach (var command in new[]
                 {
                     CommandCase.CreateChargeLocationAtCar,
                     CommandCase.UpdateChargeLocationAlias,
                     CommandCase.UpdateChargeLocationAmpLimit,
                     CommandCase.UpdateChargeLocationMinimumSoc,
                     CommandCase.SetChargeLocationOptimisedCharging,
                     CommandCase.DeleteChargeLocation
                 })
        {
            Assert.IsTrue(profile.Supported.Contains(command), command.ToString());
        }

        Assert.AreEqual(true, profile.LocationAmperage);
        Assert.AreEqual(true, profile.LocationOptimisation);
        Assert.AreEqual(4, profile.ChargeLocationMaximum);
        Assert.AreEqual(true, profile.AdvertisedCapabilities![VehicleCapability.ChargeLocations]);

        var plainCar = new ProtoWriter().String(1, Vin);
        var plain = await Client(new Handler(request => request.Method == HttpMethod.Get
                ? Discovery()
                : Reply(new ProtoWriter().Message(1,
                    new ProtoWriter().Message(1, plainCar)).ToArray())))
            .ReadCommandProfileAsync(Vin, Tokens.AccessToken);
        Assert.IsFalse(plain.Supported.Contains(CommandCase.DeleteChargeLocation));
    }

    [TestMethod]
    public void SavedLocationCoordinatesAreReadFromTheirNestedMessage()
    {
        var location = new ProtoWriter()
            .String(2, "loc-1")
            .String(3, "Home")
            .Message(4, new ProtoWriter().Float(1, 11.9f).Float(2, 57.7f))
            .Int(5, 16)
            .Int(6, 40)
            .Int(7, 1);
        var reply = new ProtoWriter().Message(3, location).ToArray();

        var places = PolestarCarDataClient.Locations(ProtoMessage.TryParse(reply)!);

        var place = places.Single();
        Assert.AreEqual("loc-1", place.Id);
        Assert.AreEqual("Home", place.Name);
        Assert.AreEqual(11.9, place.Longitude!.Value, 0.0001);
        Assert.AreEqual(57.7, place.Latitude!.Value, 0.0001);
    }

    [TestMethod]
    public async Task CapabilitiesDoNotUseAFrameFollowedByARefusal()
    {
        var car = new ProtoWriter().String(1, Vin).Message(36, new ProtoWriter().Int(1, 2));
        var response = new ProtoWriter().Message(1, new ProtoWriter().Message(1, car)).ToArray();
        var handler = new Handler(request => request.Method == HttpMethod.Get
            ? Discovery()
            : Reply(response, status: 7));

        var profile = await Client(handler).ReadCommandProfileAsync(Vin, Tokens.AccessToken);

        Assert.IsEmpty(profile.Supported);
    }

    [TestMethod]
    public async Task CapabilitiesRetryDiscoveryWithTheCommandGrantWhenTheReadHostCannotAnswer()
    {
        var car = new ProtoWriter().String(1, Vin).Message(36, new ProtoWriter().Int(1, 2));
        var response = new ProtoWriter().Message(1, new ProtoWriter().Message(1, car));
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return request.Headers.Authorization?.Parameter == "command-token"
                    ? Discovery("working-c3.example.invalid")
                    : Discovery("unreachable-c3.example.invalid");
            }

            return request.RequestUri!.Host == "working-c3.example.invalid"
                ? Reply(response.ToArray())
                : Reply(null, status: 14);
        });

        var profile = await Client(handler).ReadCommandProfileAsync(
            Vin, "read-token", "command-token", default);

        Assert.IsTrue(profile.Supported.Contains(CommandCase.Lock));
        Assert.AreEqual(2, handler.Requests.Count(request =>
            request.Url == PolestarCommandClient.DiscoveryEndpoint));
        Assert.AreEqual("read-token", handler.Requests[1].Token);
        Assert.AreEqual("read-token", handler.Requests[^1].Token);
    }

    [TestMethod]
    public async Task CapabilitiesRetryDiscoveryWhenPolestarRejectsTheReadGrant()
    {
        var car = new ProtoWriter().String(1, Vin).Message(36, new ProtoWriter().Int(1, 2));
        var response = new ProtoWriter().Message(1, new ProtoWriter().Message(1, car));
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return request.Headers.Authorization?.Parameter == "command-token"
                    ? Discovery()
                    : new HttpResponseMessage(HttpStatusCode.NotAcceptable);
            }

            return Reply(response.ToArray());
        });

        var profile = await Client(handler).ReadCommandProfileAsync(
            Vin, "read-token", "command-token", default);

        Assert.IsTrue(profile.Supported.Contains(CommandCase.Lock));
        Assert.AreEqual(3, handler.Requests.Count(request =>
            request.Url == PolestarCommandClient.DiscoveryEndpoint));
        Assert.AreEqual("read-token", handler.Requests[^1].Token);
    }

    [TestMethod]
    public async Task UnaryReadChecksTrailersWhileAStreamingReadAcceptsItsFirstSnapshot()
    {
        byte[] frame = new ProtoWriter().Int(1, 1).ToArray();
        var handler = new Handler(_ => Reply(frame, status: 4));
        var client = Client(handler);
        var host = new Uri("https://c3.example.invalid");

        var exterior = await client.ReadVehicleReplyAsync(host, "/service/GetLatestExterior",
            Vin, Tokens.AccessToken, new ProtoWriter(), default);
        var health = await client.ReadVehicleReplyAsync(host, "/service/GetHealth",
            Vin, Tokens.AccessToken, new ProtoWriter(), default);
        var availability = await client.ReadVehicleReplyAsync(host, "/service/GetLatestAvailability",
            Vin, Tokens.AccessToken, new ProtoWriter(), default);

        Assert.IsNull(exterior.Message);
        Assert.AreEqual("Polestar did not answer in time.", exterior.Refusal);
        CollectionAssert.AreEqual(frame, health.Message);
        Assert.IsNull(health.Refusal);
        CollectionAssert.AreEqual(frame, availability.Message);
        Assert.IsNull(availability.Refusal);
    }

    [TestMethod]
    public async Task EveryStreamingReadAcceptsItsFirstFrameDespiteATrailingRefusal()
    {
        string[] methods =
        [
            "GetHealth", "GetOdometer", "GetPreCleaning", "GetLatestAvailability", "GetSoftwareInfo",
            "GetTargetSoc", "GetAmpLimit", "GetGlobalChargeTimerStream", "GetTimers", "GetSchedule"
        ];
        byte[] frame = new ProtoWriter().Int(1, 1).ToArray();
        var host = new Uri("https://c3.example.invalid");
        foreach (var method in methods)
        {
            var reply = await Client(new Handler(_ => Reply(frame, status: 4))).ReadVehicleReplyAsync(
                host, "/service/" + method, Vin, Tokens.AccessToken, new ProtoWriter(), default);
            CollectionAssert.AreEqual(frame, reply.Message, method);
            Assert.IsNull(reply.Refusal, method);
        }
    }

    [TestMethod]
    public async Task ReadStatusesReturnSafeRefusalsWithoutPayload()
    {
        var host = new Uri("https://c3.example.invalid");
        foreach (var status in new[] { 3, 5, 7, 9, 12, 14, 16 })
        {
            var handler = new Handler(_ => Reply(null, status: status, detail: Vin + " failed"));
            var reply = await Client(handler).ReadVehicleReplyAsync(
                host, "/service/GetLatestExterior", Vin, Tokens.AccessToken, new ProtoWriter(), default);
            Assert.IsNull(reply.Message, status.ToString());
            Assert.IsNotNull(reply.Refusal, status.ToString());
            Assert.IsFalse(reply.Refusal!.Contains(Vin), status.ToString());
            if (status == 12)
            {
                Assert.AreEqual("This car's service does not offer this reading.", reply.Refusal);
            }
        }
    }

    [TestMethod]
    public async Task EarlyHeaderRefusalsFailClosed()
    {
        var host = new Uri("https://c3.example.invalid");
        var command = CommandCase.StopChargingOverride;

        var refused = await Client(new Handler(_ => EarlyReply(null, 9, "The%20car%20is%20driving")))
            .SendAsync(command, Vin, None, Tokens);
        Assert.IsFalse(refused.Accepted);
        Assert.AreEqual("The car is driving", refused.Refusal);

        var read = await Client(new Handler(_ => EarlyReply(null, 4))).ReadVehicleReplyAsync(
            host, "/service/GetLatestExterior", Vin, Tokens.AccessToken, new ProtoWriter(), default);
        Assert.AreEqual("Polestar did not answer in time.", read.Refusal);

        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
            Client(new Handler(_ => EarlyReply(null, 4))).SendAsync(command, Vin, None, Tokens));
        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
            Client(new Handler(_ => EarlyReply(null, 14))).SendAsync(command, Vin, None, Tokens));
    }

    [TestMethod]
    public async Task MappedCommandStatusesRefuseWhileUnmappedStayUnknown()
    {
        foreach (var status in new[] { 3, 5, 7, 9, 12, 16 })
        {
            var result = await Client(new Handler(_ => Reply(null, status: status)))
                .SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens);
            Assert.IsFalse(result.Accepted, status.ToString());
            Assert.IsNotNull(result.Refusal, status.ToString());
        }

        foreach (var status in new[] { 1, 2, 14, 99 })
        {
            await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
                Client(new Handler(_ => Reply(null, status: status)))
                    .SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens));
        }
    }

    [TestMethod]
    public async Task ChargeTargetGoesToTheChargingServiceWithTheReadToken()
    {
        var handler = new Handler(_ => Reply([0x18, 0x02]));

        var result = await Client(handler).SendAsync(
            CommandCase.SetChargeTarget, Vin, new Dictionary<string, string> { ["percent"] = "80" }, Tokens);

        Assert.IsTrue(result.Accepted);
        var sent = handler.Requests.Single();
        Assert.AreEqual(
            "https://api.pccs-prod.plstr.io/pccs.chronos.services.v1.TargetSocService/SetTargetSoc", sent.Url);
        Assert.AreEqual("read-token", sent.Token);
        // {2: 80, 3: 3 (custom)} follow the request envelope.
        CollectionAssert.AreEqual(new byte[] { 0x10, 0x50, 0x18, 0x03 }, sent.Body[^4..]);
    }

    [TestMethod]
    public async Task TheAdvertisedChargeRangeDrivesTheChargingCommandValidation()
    {
        var targetSettings = new ProtoWriter().Int(1, 1).Int(2, 20).Int(5, 60).Int(6, 1);
        var currentSettings = new ProtoWriter().Int(1, 1).Int(3, 6).Int(4, 64);
        var climate = new ProtoWriter().Message(6, new ProtoWriter().Int(1, 1))
            .Int(8, 1).Int(9, 1).Int(10, 1);
        var car = new ProtoWriter().String(1, Vin)
            .Message(35, new ProtoWriter().Int(1, 1)
                .Message(8, targetSettings)
                .Message(9, currentSettings))
            .Message(37, climate);
        var profileBody = new ProtoWriter()
            .Message(1, new ProtoWriter().Message(1, car)).ToArray();
        var handler = new Handler(request => request.RequestUri!.AbsolutePath.Contains("GetMyCars", StringComparison.Ordinal)
            ? Reply(profileBody)
            : request.Method == HttpMethod.Get ? Discovery()
            : Reply(new ProtoWriter().Int(3, 1).ToArray()));

        var client = Client(handler);
        var profile = await client.ReadCommandProfileAsync(Vin, Tokens.AccessToken);

        Assert.AreEqual(20, profile.TargetMinimum);
        Assert.AreEqual(6, profile.CurrentMinimum);
        Assert.AreEqual(64, profile.CurrentMaximum);
        Assert.AreEqual(60, profile.DailyTarget);
        Assert.IsTrue(profile.FrontSeatHeating);
        Assert.IsTrue(profile.RearSeatHeating);
        Assert.IsTrue(profile.SteeringWheelHeating);
        Assert.IsTrue(profile.ClimateTemperature);

        var target = await client.SendAsync(CommandCase.SetChargeTarget, Vin,
            new Dictionary<string, string> { ["percent"] = "20" }, Tokens);
        var current = await client.SendAsync(CommandCase.SetAmpLimit, Vin,
            new Dictionary<string, string> { ["amps"] = "64" }, Tokens);
        Assert.IsTrue(target.Accepted, target.Refusal);
        Assert.IsTrue(current.Accepted, current.Refusal);

        var targetRequest = ProtoMessage.TryParse(handler.Requests
            .Single(request => request.Url.EndsWith("/SetTargetSoc", StringComparison.Ordinal))
            .Body[5..])!;
        var currentRequest = ProtoMessage.TryParse(handler.Requests
            .Single(request => request.Url.EndsWith("/SetAmpLimit", StringComparison.Ordinal))
            .Body[5..])!;
        Assert.AreEqual(20UL, targetRequest.Number(2));
        Assert.AreEqual(3UL, targetRequest.Number(3));
        Assert.AreEqual(64UL, currentRequest.Number(2));

        var sent = handler.Requests.Count;
        Assert.IsFalse((await client.SendAsync(CommandCase.SetChargeTarget, Vin,
            new Dictionary<string, string> { ["percent"] = "19" }, Tokens)).Accepted);
        Assert.IsFalse((await client.SendAsync(CommandCase.SetAmpLimit, Vin,
            new Dictionary<string, string> { ["amps"] = "65" }, Tokens)).Accepted);
        Assert.AreEqual(sent, handler.Requests.Count);
    }

    [TestMethod]
    public async Task PolestarNowReadsUseTheReadGrantAndRejectAnotherVehiclesPayload()
    {
        byte[] Envelope(ProtoWriter payload, string vin = Vin) =>
            new ProtoWriter().String(2, vin).Message(3, payload).ToArray();
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            return request.RequestUri!.Segments[^1] switch
            {
                "GetTargetSoc" => Reply(Envelope(new ProtoWriter().Int(1, 82))),
                "GetAmpLimit" => Reply(Envelope(new ProtoWriter().Int(1, 16), "YSMTEST0000000001")),
                "GetLatestBattery" => Reply(Envelope(new ProtoWriter().Int(28, 6).Int(6, 1).Int(10, 0))),
                "GetLatestExterior" => Reply(Envelope(new ProtoWriter().Int(2, 2).Int(12, 3))),
                "GetHealth" => Reply(Envelope(new ProtoWriter().Int(9, 2).Float(39, 182))),
                _ => throw new InvalidOperationException("Feature gates should skip this request.")
            };
        });
        var client = new PolestarNowClient(Client(handler));
        var enabled = new HashSet<string> { AppFeatures.Id(AppFeature.ChargingDetails),
            AppFeatures.Id(AppFeature.ExteriorStatus), AppFeatures.Id(AppFeature.TyreAndWarnings) };

        var values = await client.ReadAsync(Vin, Tokens.AccessToken, enabled, default);

        var snapshot = new ReadingSnapshot(DateTimeOffset.UtcNow, values, Array.Empty<string>());
        Assert.AreEqual(DomainChargingState.Scheduled, VehicleReadouts.ChargingStateOf(snapshot));
        Assert.AreEqual(true, NowTelemetry.Flag(snapshot, NowTelemetry.Locked));
        Assert.AreEqual(DomainOpeningState.Ajar, NowTelemetry.Opening(snapshot, "tailgate"));
        Assert.AreEqual(182d, values[NowTelemetry.TyrePressure("frontLeft")]);
        Assert.AreEqual(82d, values["targetSoc"]);
        Assert.IsFalse(values.ContainsKey(VolvoProvider.ChargingCurrentLimitKey));
        Assert.IsTrue(handler.Requests.All(request => request.Token == Tokens.AccessToken));
    }

    [TestMethod]
    public async Task PolestarNowReadsCarryClimateSettingsAndTheParkingReportTime()
    {
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            return request.RequestUri!.Segments[^1] switch
            {
                "GetLatestParkingClimatization" => Reply(new ProtoWriter().String(2, Vin).Message(3, new ProtoWriter()
                    .Message(1, new ProtoWriter().Int(1, 1_790_000_000)).Int(2, 1).Float(8, 21.5f).Int(9, 3)
                    .Int(13, 1)).ToArray()),
                "GetLastKnownLocation" => Reply(new ProtoWriter().Float(1, 11.5f).Float(2, 57.5f)
                    .Message(3, new ProtoWriter().Int(1, 1_790_000_100)).ToArray()),
                "GetLatestAvailability" => Reply(new ProtoWriter().String(2, Vin).Message(3, new ProtoWriter()
                    .Message(1, new ProtoWriter().Int(1, 1_790_000_000)).Int(3, 2)).ToArray()),
                _ => throw new InvalidOperationException("Feature gates should skip this request.")
            };
        });
        var enabled = new HashSet<string> { AppFeatures.Id(AppFeature.ClimateStatus),
            AppFeatures.Id(AppFeature.VehicleLocation), AppFeatures.Id(AppFeature.VehicleAvailability) };

        var values = await new PolestarNowClient(Client(handler))
            .ReadAsync(Vin, Tokens.AccessToken, enabled, default);

        Assert.AreEqual(21.5d, values[NowTelemetry.ClimateRequestedTemperature]);
        Assert.AreEqual(2d, values[NowTelemetry.DriverSeatHeating]);
        Assert.AreEqual(0d, values[NowTelemetry.SteeringWheelHeating]);
        Assert.AreEqual(57.5d, values["latitude"]);
        Assert.AreEqual(1_790_000_100d, values[NowTelemetry.LocationReportedAt]);
        Assert.AreEqual(0d, values[NowTelemetry.VehicleAvailable]);
        Assert.AreEqual(1_790_000_000d, values[NowTelemetry.AvailabilityReportedAt]);
    }

    [TestMethod]
    public async Task PolestarNowReadsTimestampSuccessfulLegacyClimateAndExteriorObservations()
    {
        byte[] Envelope(ProtoWriter payload) =>
            new ProtoWriter().String(2, Vin).Message(3, payload).ToArray();
        var observedAt = DateTimeOffset.Parse("2026-12-01T20:45:00Z", CultureInfo.InvariantCulture);
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            return request.RequestUri!.Segments[^1] switch
            {
                "GetLatestParkingClimatization" => Reply(Envelope(new ProtoWriter().Int(1, 1))),
                "GetLatestExterior" => Reply(Envelope(new ProtoWriter()
                    .Message(1, new ProtoWriter().Int(1, 2))
                    .Message(3, new ProtoWriter().Message(1, new ProtoWriter().Int(1, 1))))),
                _ => throw new InvalidOperationException("Feature gates should skip this request.")
            };
        });
        var enabled = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.ClimateStatus),
            AppFeatures.Id(AppFeature.ExteriorStatus)
        };

        var values = await new PolestarNowClient(Client(handler), () => observedAt)
            .ReadAsync(Vin, Tokens.AccessToken, enabled, default);

        Assert.AreEqual(0d, values[TraySignals.ClimateActiveKey]);
        Assert.AreEqual(observedAt.ToUnixTimeSeconds(), values[NowTelemetry.ClimateReportedAt]);
        Assert.AreEqual(1d, values[NowTelemetry.Locked]);
        Assert.AreEqual(observedAt.ToUnixTimeSeconds(), values["locksReportedAtUnixSeconds"]);
        Assert.AreEqual(1d, values["frontLeftWindow"]);
        Assert.AreEqual(observedAt.ToUnixTimeSeconds(), values[NowTelemetry.OpeningReportedAt("frontLeftWindow")]);
    }

    [TestMethod]
    public async Task AValueOutsideItsRangeSendsNothing()
    {
        var handler = new Handler(_ => throw new InvalidOperationException("Nothing should be sent."));

        var result = await Client(handler).SendAsync(
            CommandCase.SetAmpLimit, Vin, new Dictionary<string, string> { ["amps"] = "64" }, Tokens);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual(0, handler.Requests.Count);
    }

    [TestMethod]
    public async Task AServiceRefusalKeepsItsReason()
    {
        var handler = new Handler(_ => Reply(null, status: 9, detail: "The%20car%20is%20driving"));

        var result = await Client(handler).SendAsync(CommandCase.StartChargingOverride, Vin, None, Tokens);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("The car is driving", result.Refusal);
    }

    [TestMethod]
    public async Task AReplyThatDoesNotSettleTheCommandIsUnknownNotUnsent()
    {
        var noStatus = new Handler(_ => Reply([0x18, 0x02], status: null));
        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
            Client(noStatus).SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens));

        var dropped = new Handler(_ => throw new HttpRequestException(HttpRequestError.ResponseEnded));
        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
            Client(dropped).SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens));
    }

    [TestMethod]
    public async Task AConnectionThatNeverOpenedIsReportedAsNotSent()
    {
        var handler = new Handler(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError));

        var result = await Client(handler).SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens);

        Assert.IsFalse(result.Accepted);
        StringAssert.Contains(result.Refusal, "Nothing was sent");
    }

    [TestMethod]
    public async Task DeadlineAndGatewayFailuresKeepTheOutcomeUnknown()
    {
        Handler[] handlers =
        [
            new(_ => throw new OperationCanceledException()),
            new(_ => throw new HttpRequestException(HttpRequestError.ConnectionError)),
            new(_ => new HttpResponseMessage(HttpStatusCode.RequestTimeout)),
            new(_ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout)),
            new(_ => Reply(null, status: 4)),
            new(_ => Reply(null, status: 14))
        ];
        foreach (var handler in handlers)
        {
            await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
                Client(handler).SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens));
            Assert.AreEqual(1, handler.Requests.Count);
        }
    }

    [TestMethod]
    public async Task ALocalDeadlineWhileWaitingForTheServiceKeepsTheOutcomeUnknown()
    {
        var handler = new WaitingHandler();
        using var http = new HttpClient(handler);
        var client = new PolestarCommandClient(http, deadline: TimeSpan.FromMilliseconds(250));

        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
            client.SendAsync(CommandCase.StopChargingOverride, Vin, None, Tokens));

        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task TheAuthorityRecordsAnUnsettledCommandAsUnknown()
    {
        var scope = new TripHistoryScope("polestar", "default", Vin);
        var authority = new CommandAuthority();
        authority.Select("polestar", "default", Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(scope, nameof(CommandCase.StopChargingOverride), true);
        var credentials = new InMemoryCredentialStore();
        // StopChargingOverride is a Polestar chronos write: it rides the ordinary read grant.
        credentials.Write(new CredentialScope("polestar", "default", CredentialGrant.Read), "refresh");
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
        var sink = new PolestarLiveCommandSink(Client(handler), (_, _, _) => Task.FromResult(Tokens));

        var result = await new CommandRouter(authority, credentials).DispatchAsync(
            new CommandRequest(CommandCase.StopChargingOverride, scope, None,
                CommandAuthority.RemoteCommandsFeature, nameof(CommandCase.StopChargingOverride), false),
            new Allow(), sink);

        Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
        Assert.AreEqual(1, handler.Requests.Count);

        // A fresh authority: the first dispatch owns this command's cooldown.
        var grpcAuthority = new CommandAuthority();
        grpcAuthority.Select("polestar", "default", Vin);
        grpcAuthority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        grpcAuthority.SetCapability(scope, nameof(CommandCase.StopChargingOverride), true);
        var grpc = new Handler(_ => Reply(null, status: 4));
        var grpcResult = await new CommandRouter(grpcAuthority, credentials).DispatchAsync(
            new CommandRequest(CommandCase.StopChargingOverride, scope, None,
                CommandAuthority.RemoteCommandsFeature, nameof(CommandCase.StopChargingOverride), false),
            new Allow(), new PolestarLiveCommandSink(Client(grpc), (_, _, _) => Task.FromResult(Tokens)));
        Assert.AreEqual(CommandStatus.UnknownOutcome, grpcResult.Status);
        Assert.AreEqual(1, grpc.Requests.Count);
    }

    [TestMethod]
    public async Task TheExecutorPassesARefusalAndAnUnknownOutcomeThrough()
    {
        var scope = new TripHistoryScope("polestar", "default", Vin);
        var policy = new ProviderCommandSinkPolicy((_, _) => true, (_, _) => true, (_, _) => true, null);
        var refused = await ProviderCommandExecutor.ExecuteAsync(
            policy, CommandCase.StopClimate, scope, None, CredentialGrant.Write, default,
            (_, _) => Task.FromResult(new ProviderDelivery(false, null, "rejected:The car is offline.")));
        Assert.AreEqual("rejected:The car is offline.", refused.Delivery.Error);

        await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
            ProviderCommandExecutor.ExecuteAsync(
                policy, CommandCase.StopClimate, scope, None, CredentialGrant.Write, default,
                (_, _) => throw new CommandOutcomeUnknownException("lost")));
    }

    [TestMethod]
    public async Task TheCommandClientSignInAcceptsItsAppAddressAndStoresTheCommandGrant()
    {
        var store = new InMemoryCredentialStore();
        var provider = new PolestarProvider(
            new TokenTransport(), store, new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.FromMinutes(1))),
            () => DateTimeOffset.UtcNow, PolestarMode.Consumer);
        var readHost = new InteractiveSignInHost(provider);
        var commandHost = new InteractiveSignInHost(provider);
        var read = readHost.Begin("default");
        Assert.IsTrue((await readHost.CompleteAsync(new Uri(
            $"{read.Request.RedirectUri}?code=read&state={Uri.EscapeDataString(read.Request.State)}"))).Accepted);
        var request = commandHost.Begin("default", PolestarMode.Consumer, CredentialGrant.Write,
            PolestarFlows.Command.RedirectUri);
        StringAssert.Contains(request.Url.AbsoluteUri, PolestarFlows.Command.ClientId);
        Assert.IsFalse(provider.HasCommandGrant("default"));

        var callback = new Uri(
            $"{PolestarFlows.Command.RedirectUri}?code=abc&state={Uri.EscapeDataString(request.Request.State)}");
        Assert.IsFalse((await readHost.CompleteAsync(callback)).Accepted);
        var result = await commandHost.CompleteAsync(callback);

        Assert.IsTrue(result.Accepted, result.Reason);
        Assert.IsTrue(provider.HasCommandGrant("default"));
        Assert.AreEqual("read-refresh", store.Read(new CredentialScope("polestar", "default", CredentialGrant.Read)));
        Assert.AreEqual("command-refresh", store.Read(new CredentialScope("polestar", "default", CredentialGrant.Write)));
    }

    private static PolestarCommandClient Client(Handler handler) =>
        new(new HttpClient(handler), zone: TimeZoneInfo.Utc);

    private static HttpResponseMessage Discovery(string host = "c3.example.invalid") => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"c3\":{\"grpcHost\":\"" + host + "\",\"grpcPort\":443}}")
    };

    private static byte[] Invocation(byte status) => [0x18, status];

    private static byte[] Frame(byte[] message)
    {
        var frame = new byte[5 + message.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(frame, 5);
        return frame;
    }

    private static HttpResponseMessage EarlyReply(byte[]? message, int status, string? detail = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(message is null ? [] : Frame(message))
        };
        response.Headers.TryAddWithoutValidation("grpc-status", status.ToString());
        if (detail is not null)
        {
            response.Headers.TryAddWithoutValidation("grpc-message", detail);
        }

        return response;
    }

    private static HttpResponseMessage Reply(byte[]? message, int? status = 0, string? detail = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(message is null ? [] : Frame(message))
        };
        if (status is { } code)
        {
            response.TrailingHeaders.TryAddWithoutValidation("grpc-status", code.ToString());
        }

        if (detail is not null)
        {
            response.TrailingHeaders.TryAddWithoutValidation("grpc-message", detail);
        }

        return response;
    }

    private sealed class TokenTransport : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(uri.AbsolutePath switch
            {
                "/.well-known/openid-configuration" => PolestarHttpResponse.Json(200,
                    """{"userinfo_endpoint":"https://polestarid.eu.polestar.com/idp/userinfo.openid"}"""),
                "/idp/userinfo.openid" => PolestarHttpResponse.Json(200, """{"sub":"fixture-account"}"""),
                _ when body?.Contains("code=read", StringComparison.Ordinal) == true => PolestarHttpResponse.Json(200,
                    """{"access_token":"read-access","refresh_token":"read-refresh","expires_in":3600}"""),
                _ => PolestarHttpResponse.Json(200,
                    """{"access_token":"command-access","refresh_token":"command-refresh","expires_in":3600}""")
            });
    }

    private sealed class Allow : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The fake service must only finish on cancellation.");
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Url, string? Token, string? Vin, Version Version, byte[] Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? []
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Requests.Add((
                request.RequestUri!.AbsoluteUri.TrimEnd('/'),
                request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("vin", out var vins) ? vins.First() : null,
                request.Version,
                body));
            return respond(request);
        }
    }
}
