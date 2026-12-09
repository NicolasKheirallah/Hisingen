using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The direct-charger sink on the history store. The store replays its own charging sessions
/// through the domain import set, so a repeated or overlapping report never lands twice.
/// </summary>
[TestClass]
public sealed class HomeChargingSessionSinkTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-home-charging-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void ANewDirectSessionIsStoredWithMeasuredProvenance()
    {
        var store = new VehicleHistoryStore(filePath);

        Assert.IsTrue(store.ImportChargingSession(Vehicle, Session(Start, Start.AddHours(2), 12.5)));

        var record = store.Read(Vehicle, HistoryKind.ChargingSession).Single();
        using var document = JsonDocument.Parse(record.Payload);
        var root = document.RootElement;
        Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        Assert.AreEqual(12.5, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.AreEqual(12.5, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual("directCharger", root.GetProperty("source").GetString());
        Assert.AreEqual("completed", root.GetProperty("lifecycleState").GetString());
        Assert.AreEqual(Start, new DateTimeOffset(record.RecordedAt.UtcTicks, TimeSpan.Zero));
    }

    [TestMethod]
    public void AnOverlappingReportFromTheSameChargerIsNotStoredTwice()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.IsTrue(store.ImportChargingSession(Vehicle, Session(Start, Start.AddHours(2), 10)));
        var overlapping = Session(Start.AddMinutes(30), Start.AddHours(3), 14);

        Assert.IsFalse(store.ImportChargingSession(Vehicle, overlapping));
        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession));
        using (var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload))
        {
            var root = document.RootElement;
            Assert.AreEqual(14, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
            Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        }

        Assert.IsTrue(store.ImportChargingSession(Vehicle, Session(Start.AddHours(4), Start.AddHours(5), 4)));
        Assert.AreEqual(2, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void AVehicleRecordedSessionWithoutAChargerIdAbsorbsTheDirectReport()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, """
            {"id":"vehicle-session","startedAt":"2026-11-16T00:10:00+00:00",
             "endedAt":"2026-11-16T01:40:00+00:00","energyKwh":9.5,"energyKwhKnown":true}
            """);

        Assert.IsFalse(store.ImportChargingSession(Vehicle, Session(Start, Start.AddHours(2), 10)));
        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession));
        using var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(10, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        Assert.AreEqual(9.5, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.IsTrue(root.GetProperty("energyKwhKnown").GetBoolean());
    }

    [TestMethod]
    public void AnInvalidOrEmptySessionIsRefused()
    {
        var store = new VehicleHistoryStore(filePath);

        Assert.IsFalse(store.ImportChargingSession(Vehicle, Session(Start, Start, 0)));
        Assert.AreEqual(0, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    private static NormalizedChargingSession Session(
        DateTimeOffset startedAt, DateTimeOffset endedAt, double energyKwh) =>
        NormalizedChargingSession.Measured(
            ChargerKind.Easee, "EH123", startedAt, endedAt, energyKwh);
}
