using System.Buffers.Binary;
using System.Net;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PolestarC3DecodeTests
{
    private const string Vin = "YSMVSEDE6PL147228";

    [TestMethod]
    public async Task C3BatteryDecodesRangeFallbackConsumptionAndDischargeInfo()
    {
        var battery = new ProtoWriter()
            .Message(1, new ProtoWriter().Int(1, 1_790_000_000))
            .Float(2, 55f)
            .Float(3, 18.5f)
            .Int(5, 90)
            .Int(6, 1)
            .Int(7, 1)
            .Int(8, 100)
            .Int(9, 45)
            .Int(10, 48_500)
            .Int(11, 16)
            .Float(12, 20.5f)
            .Float(13, 17.5f)
            .Float(14, 1234.5f)
            .Float(15, 2345.5f)
            .Float(16, 3456.5f)
            .Int(17, 3)
            .Int(18, 400)
            .Int(19, 30)
            .Message(20, new ProtoWriter().Int(1, 100).Int(2, 200).Int(3, 300).Int(4, 400))
            .Message(23, new ProtoWriter().Int(1, 10).Int(2, 20).Int(3, 30).Int(4, 40))
            .Int(26, 4)
            .Message(27, new ProtoWriter().Float(1, 70f).Float(2, 2f).Float(3, 150f))
            .Int(28, 1)
            .Message(29, new ProtoWriter().Int(1, 3)
                .Message(3, new ProtoWriter().Int(1, 1_790_000_900)))
            .Int(30, 2)
            .ToArray();
        var values = await ReadAsync(("GetLatestBattery", battery),
            AppFeature.ChargingDetails);

        Assert.AreEqual(55d, values["battery"]);
        Assert.AreEqual(100d * VolvoTelemetry.KilometersPerMile, values["range"].GetValueOrDefault(), 1e-9);
        Assert.AreEqual(90d, values["minutesToFull"]);
        Assert.AreEqual(45d, values["minutesToTarget"]);
        Assert.AreEqual(30d, values["minutesToMinimumSoc"]);
        Assert.AreEqual(48_500d, values["chargingPowerWatts"]);
        Assert.AreEqual(16d, values[NowTelemetry.ChargingCurrent]);
        Assert.AreEqual(400d, values[NowTelemetry.ChargingVoltage]);
        Assert.AreEqual(18.5d, values["averageConsumption"]);
        Assert.AreEqual(20.5d, values["averageConsumptionAutomatic"]);
        Assert.AreEqual(17.5d, values["averageConsumptionSinceCharge"]);
        Assert.AreEqual(1234.5d, values["energyUsedManualTripWh"]);
        Assert.AreEqual(2345.5d, values["energyUsedAutomaticTripWh"]);
        Assert.AreEqual(3456.5d, values["energyUsedSinceChargeWh"]);
        Assert.AreEqual(3d, values["chargingType"]);
        Assert.AreEqual(4d, values["chargerPowerState"]);
        Assert.AreEqual(70d, values["energyAvailableKwh"]);
        Assert.AreEqual(2d, values["energyAvailableIncreaseKwh"]);
        Assert.AreEqual(150d, values["powerLimitKw"]);
        Assert.AreEqual(200d, values["energyManualTripDrivingWh"]);
        Assert.AreEqual(400d, values["energyManualTripBatteryWh"]);
        Assert.AreEqual(20d, values["energyManualTripPercentDriving"]);
        Assert.AreEqual(3d, values["batteryPreconditioningStatus"]);
        Assert.AreEqual(1_790_000_900d, values["batteryPreconditioningEndsAtUnixSeconds"]);
        Assert.AreEqual(2d, values["coldBatteryStatus"]);
        Assert.AreEqual((double)(int)DomainChargingState.Charging,
            values[VehicleReadouts.ChargingStateKey]);
    }

    [TestMethod]
    public async Task C3ClimateDecodesInteriorTemperatureAndEverySeat()
    {
        var climate = new ProtoWriter()
            .Message(1, new ProtoWriter().Int(1, 1_790_000_500))
            .Int(2, 1)
            .Int(3, 25)
            .Int(6, 2)
            .Float(7, 19.5f)
            .Float(8, 21.5f)
            .Int(9, 4)
            .Int(10, 3)
            .Int(11, 2)
            .Int(12, 1)
            .Int(13, 2)
            .Message(14, new ProtoWriter().Int(1, 1_790_000_000))
            .Int(15, 2)
            .Message(16, new ProtoWriter().Int(1, 1_790_001_800))
            .ToArray();
        var values = await ReadAsync(("GetLatestParkingClimatization", climate),
            AppFeature.ClimateStatus);

        Assert.AreEqual(19.5d, values["interiorTemperatureCelsius"]);
        Assert.AreEqual(21.5d, values[NowTelemetry.ClimateRequestedTemperature]);
        Assert.AreEqual(3d, values[NowTelemetry.DriverSeatHeating]);
        Assert.AreEqual(2d, values["passengerSeatHeatingLevel"]);
        Assert.AreEqual(1d, values["rearLeftSeatHeatingLevel"]);
        Assert.AreEqual(0d, values["rearRightSeatHeatingLevel"]);
        Assert.AreEqual(1d, values[NowTelemetry.SteeringWheelHeating]);
        Assert.AreEqual(2d, values["climateVentilation"]);
        Assert.AreEqual(1_790_000_000d, values["climateSessionStartedAtUnixSeconds"]);
        Assert.AreEqual(1_790_001_800d, values["climateSessionEndsAtUnixSeconds"]);
        Assert.AreEqual(2d, values["climateStartReason"]);
    }

    [TestMethod]
    public async Task C3ExteriorDecodesTheTailgateLockIndependentlyOfItsOpening()
    {
        var exterior = new ProtoWriter().Int(2, 2).Int(12, 3).Int(16, 2).ToArray();
        var values = await ReadAsync(("GetLatestExterior", exterior),
            AppFeature.ExteriorStatus);

        var snapshot = new ReadingSnapshot(DateTimeOffset.UtcNow, values, []);
        Assert.AreEqual(true, NowTelemetry.Flag(snapshot, NowTelemetry.Locked));
        Assert.AreEqual(DomainOpeningState.Ajar, NowTelemetry.Opening(snapshot, "tailgate"));
        Assert.AreEqual(1d, values["tailgateLocked"]);
    }

    [TestMethod]
    public async Task C3HealthDecodesLowVoltageLightAndServiceFields()
    {
        var health = new ProtoWriter()
            .Message(1, new ProtoWriter().Int(1, 1_790_000_000))
            .Int(2, 120)
            .Int(3, 90)
            .Int(4, 8000)
            .Int(14, 2)
            .Int(15, 1)
            .Int(38, 2)
            .ToArray();
        var values = await ReadAsync(("GetHealth", health),
            AppFeature.TyreAndWarnings);

        Assert.AreEqual(1d, values["lowVoltageBatteryWarning"]);
        Assert.AreEqual(1d, values["exteriorLightWarning"]);
        Assert.AreEqual(120d, values["engineHoursToService"]);
        Assert.AreEqual(90d, values["daysToService"]);
        Assert.AreEqual(8000d, values["distanceToServiceKm"]);
        Assert.AreEqual(1_790_000_000d, values["healthReportedAtUnixSeconds"]);

        var clear = new ProtoWriter().Int(14, 1).Int(38, 1).ToArray();
        var clearValues = await ReadAsync(("GetHealth", clear), AppFeature.TyreAndWarnings);
        Assert.AreEqual(0d, clearValues["lowVoltageBatteryWarning"]);
        Assert.AreEqual(0d, clearValues["exteriorLightWarning"]);
    }

    [TestMethod]
    public void HealthDecodesTheNestedLampBlockWithoutDroppingUnknownIds()
    {
        var block = new ProtoWriter().Int(19, 2).Int(22, 2).Int(1, 1).Int(45, 2);
        var health = PolestarCarDataClient.Health(
            ProtoMessage.TryParse(new ProtoWriter().Int(2, 120).Message(46, block).ToArray())!)!;

        Assert.AreEqual(120, health.EngineHoursToService);
        CollectionAssert.Contains(health.FailedLights!.ToArray(), "Left brake light");
        CollectionAssert.Contains(health.FailedLights!.ToArray(), "Brake light any");
        CollectionAssert.Contains(health.FailedLights!.ToArray(), "Light 45");
        Assert.IsNull(health.LowVoltageWarning);
    }

    [TestMethod]
    public void AirQualityKeepsUndecodedWireFieldsVisible()
    {
        var message = ProtoMessage.TryParse(new ProtoWriter()
            .Int(9, 25)
            .Int(12, 99)
            .ToArray())!;

        var air = PolestarCarDataClient.AirQuality(message);

        Assert.AreEqual(25, air!.Index);
        CollectionAssert.Contains(air.RawFields!.ToArray(), "Field 12: 99");
    }

    [TestMethod]
    public void BatteryDiagnosticsKeepUndecodedWireFieldsVisible()
    {
        var message = ProtoMessage.TryParse(new ProtoWriter()
            .Int(2, 55)
            .Int(31, 7)
            .ToArray())!;

        var fields = PolestarNowClient.BatteryRawFields(message);

        CollectionAssert.Contains(fields!.ToArray(), "Field 31: 7");
    }

    private static async Task<IReadOnlyDictionary<string, double?>> ReadAsync(
        (string Method, byte[] Payload) endpoint, params AppFeature[] features)
    {
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"c3\":{\"grpcHost\":\"c3.example.invalid\",\"grpcPort\":443}}")
                };
            }

            var method = request.RequestUri!.Segments[^1];
            if (method is "GetTargetSoc" or "GetAmpLimit")
            {
                // ChargingDetails also asks the PCCS charging services; they are not under test.
                return Reply(new ProtoWriter().String(2, Vin).Message(3, new ProtoWriter()).ToArray());
            }

            if (!string.Equals(method, endpoint.Method, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Feature gates should skip {method}.");
            }

            return Reply(new ProtoWriter().String(2, Vin).Bytes(3, endpoint.Payload).ToArray());
        });
        var enabled = new HashSet<string>(features.Select(AppFeatures.Id));
        var client = new PolestarCommandClient(new HttpClient(handler), zone: TimeZoneInfo.Utc);
        return await new PolestarNowClient(client).ReadAsync(Vin, "access-token", enabled, default);
    }

    private static HttpResponseMessage Reply(byte[] message)
    {
        var frame = new byte[5 + message.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(frame, 5);
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(frame)
        };
        response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "0");
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
