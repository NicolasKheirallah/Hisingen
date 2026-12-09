using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleAvailabilityCadenceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_790_000_000);

    [TestMethod]
    public void ProviderAvailabilityDrivesIdleAndActiveIntervals()
    {
        var payload = new ProtoWriter().Message(1, new ProtoWriter().Int(1, Now.ToUnixTimeSeconds())).Int(3, 2);
        var message = ProtoMessage.TryParse(payload.ToArray())!;
        var readings = new Dictionary<string, double?>();
        PolestarNowClient.Availability(message, readings);
        var snapshot = new ReadingSnapshot(Now, readings, []);

        Assert.AreEqual(TimeSpan.FromMinutes(30), RefreshCadence.ForReading(snapshot, Now));
        readings[TraySignals.ChargingKey] = 1;
        Assert.AreEqual(TimeSpan.FromMinutes(2), RefreshCadence.ForReading(snapshot, Now));
        readings[TraySignals.ChargingKey] = 0;
        readings[TraySignals.ClimateActiveKey] = 1;
        Assert.AreEqual(TimeSpan.FromMinutes(2), RefreshCadence.ForReading(snapshot, Now));
    }

    [TestMethod]
    public void AvailabilityCarriesTheUsageModeSeparately()
    {
        var message = ProtoMessage.TryParse(new ProtoWriter().Int(3, 1).Int(5, 5).ToArray())!;
        var readings = new Dictionary<string, double?>();

        PolestarNowClient.Availability(message, readings);

        Assert.AreEqual(1d, readings[NowTelemetry.VehicleAvailable]);
        Assert.AreEqual("DRIVING", PolestarNowClient.UsageMode(message));
    }

    [TestMethod]
    public void UnknownIsNotUnavailableAndOldReportsSlowIdlePolling()
    {
        var readings = new Dictionary<string, double?>();
        PolestarNowClient.Availability(ProtoMessage.TryParse(new ProtoWriter().Int(3, 9).ToArray())!, readings);
        var snapshot = new ReadingSnapshot(Now, readings, []);
        Assert.AreEqual(TimeSpan.FromMinutes(10), RefreshCadence.ForReading(snapshot, Now));

        readings[NowTelemetry.VehicleAvailable] = 1;
        readings[NowTelemetry.AvailabilityReportedAt] = Now.AddMinutes(-31).ToUnixTimeSeconds();
        Assert.AreEqual(TimeSpan.FromMinutes(30), RefreshCadence.ForReading(snapshot, Now));
    }
}
