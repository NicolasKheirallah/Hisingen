using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryFamilyRecorderTests
{
    private static readonly DateTimeOffset At = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-family-recorder-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private static ReadingSnapshot Snapshot(params (string Key, double Value)[] values) =>
        new(At, values.ToDictionary(item => item.Key, item => (double?)item.Value, StringComparer.Ordinal), []);

    [TestMethod]
    public void AFreshSnapshotWritesTheFamiliesTheLogReads()
    {
        var store = new VehicleHistoryStore(filePath);
        var snapshot = Snapshot(
            ("serviceWarning", 1), ("tyrePressure.frontLeft", 240), ("tyrePressure.frontRight", 235),
            ("batteryChargeLevelPercent", 62), ("pluggedIn", 1),
            ("interiorTemperatureCelsius", 21.5), ("airQualityIndex", 12),
            ("usableBatteryCapacityKwh", 67.5), ("odometerKm", 13000),
            ("chargingState", 1));

        var written = HistoryFamilyRecorder.Record(store, Vehicle, snapshot);

        Assert.AreEqual(8, written);
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.TyrePressure));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Warning));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.BatteryLevel));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.CabinClimate));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.AirQuality));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Health));
    }

    [TestMethod]
    public void AReportedClearClosesAnOpenWarningAndAnAbsentReadingLeavesItOpen()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(("serviceWarning", 1)));

        var first = store.Read(Vehicle, HistoryKind.Warning).Single();
        using (var document = JsonDocument.Parse(first.Payload))
        {
            Assert.IsTrue(document.RootElement.GetProperty("isOpen").GetBoolean());
        }

        HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(("serviceWarning", 0)));
        var warnings = store.Read(Vehicle, HistoryKind.Warning);
        Assert.HasCount(2, warnings);
        using (var document = JsonDocument.Parse(warnings[0].Payload))
        {
            Assert.IsFalse(document.RootElement.GetProperty("isOpen").GetBoolean());
            Assert.AreEqual("serviceWarning", document.RootElement.GetProperty("code").GetString());
        }

        HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(("frontLeft", 240)));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.Warning));
    }

    [TestMethod]
    public void ActivityIsWrittenOnlyWhenTheChargingStateChanges()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.AreEqual(1, HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(("chargingState", 1))));
        Assert.AreEqual(0, HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(("chargingState", 1))));
        Assert.AreEqual(1, HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(("chargingState", 4))));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.Activity));
    }

    [TestMethod]
    public void TheLogDecodesTheNewFamiliesInsteadOfDroppingThem()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(
            ("tyrePressure.frontLeft", 240), ("batteryChargeLevelPercent", 62), ("pluggedIn", 1),
            ("interiorTemperatureCelsius", 21.5), ("airQualityIndex", 12)));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.IsTrue(families.Observations.Any(entry =>
            entry.Family == HistoryObservationFamily.Tyre && entry.Title == "Front left"
            && entry.Value == "240 kPa"));
        Assert.IsTrue(families.Observations.Any(entry =>
            entry.Family == HistoryObservationFamily.BatteryLevel && entry.Value == "62 %"));
        Assert.IsTrue(families.Observations.Any(entry =>
            entry.Family == HistoryObservationFamily.Cabin && entry.Value == "21.5 °C"));
        Assert.IsTrue(families.Observations.Any(entry =>
            entry.Family == HistoryObservationFamily.AirQuality && entry.Value == "AQI 12"));
    }

    [TestMethod]
    public void AnEmptySnapshotWritesNothing()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.AreEqual(0, HistoryFamilyRecorder.Record(store, Vehicle, Snapshot()));
        Assert.AreEqual(0L, store.Count(Vehicle));
    }

    [TestMethod]
    public void CarDataAddsConnectivityAndSoftwareRows()
    {
        var store = new VehicleHistoryStore(filePath);
        var carData = new PolestarCarData(
            Connectivity: new CarConnectivity("Connected", "LTE", "Strong", "Charging", At),
            Software: new CarSoftware("P3.0", "Update", "Up to date", At, null, "Release notes"));

        var written = HistoryFamilyRecorder.Record(store, Vehicle, Snapshot(), carData);

        Assert.AreEqual(2, written);
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Connectivity));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.SoftwareVersion));
        var families = HistoryFamilies.Read(store, Vehicle);
        Assert.IsTrue(families.Observations.Any(entry =>
            entry.Family == HistoryObservationFamily.Connectivity && entry.Title == "LTE"));
        Assert.IsTrue(families.Observations.Any(entry =>
            entry.Family == HistoryObservationFamily.Software && entry.Note == "Release notes"));
    }
}
