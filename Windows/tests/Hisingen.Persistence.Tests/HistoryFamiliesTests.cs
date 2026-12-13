using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryFamiliesTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-families-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
        for (var index = 0; index < 3; index++)
        {
            File.Delete(filePath + ".bak" + (index == 0 ? string.Empty : "." + index));
        }
    }

    [TestMethod]
    public void StoredFamiliesDecodeIntoTheLogSections()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Fuel, Origin,
            """{"liters":42.5,"pricePerLiter":1.89,"odometerKm":12000,"station":"Circle K"}""");
        store.Append(Vehicle, HistoryKind.Warning, Origin.AddHours(1),
            """{"code":"TYRE","message":"Low tyre pressure","severity":"warning","active":true}""");
        store.Append(Vehicle, HistoryKind.Activity, Origin.AddHours(2),
            """{"kind":"air-quality","title":"Cabin air","value":"AQI 12"}""");
        store.Append(Vehicle, HistoryKind.Activity, Origin.AddHours(3),
            """{"kind":"cabin","title":"Cabin temperature","value":"21.5 C"}""");
        store.Append(Vehicle, HistoryKind.Health, Origin.AddDays(1),
            """{"usableBatteryCapacityKwh":67.5,"odometerKm":13000,"source":"calculated"}""");
        store.Append(Vehicle, HistoryKind.Maintenance, Origin.AddDays(2),
            """{"kind":"service","title":"Annual service","odometerKm":13200,"cost":2400}""");
        store.Append(Vehicle, HistoryKind.Diagnostic, Origin.AddDays(3),
            """{"title":"12 V battery","value":"12.4 V","note":"measured at rest"}""");

        var families = HistoryFamilies.Read(store, Vehicle, referenceCapacityKwh: 75);

        Assert.HasCount(1, families.FuelFills);
        Assert.AreEqual(42.5, families.FuelFills[0].Liters, 1e-9);
        Assert.AreEqual(1.89, families.FuelFills[0].PricePerLiter, 1e-9);

        Assert.HasCount(1, families.BatteryHealth);
        Assert.AreEqual(90.0, families.BatteryHealth[0].StateOfHealthPct, 1e-9);
        Assert.AreEqual(10.0, families.BatteryHealth[0].DegradationPct!.Value, 1e-9);

        Assert.HasCount(1, families.Maintenance);
        Assert.AreEqual(MaintenanceKind.Service, families.Maintenance[0].Kind);

        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.Warning && item.Title == "Low tyre pressure"
            && item.Value == "Active"));
        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.AirQuality && item.Title == "Cabin air"));
        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.Cabin && item.Title == "Cabin temperature"));
        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.Diagnostic && item.Title == "12 V battery"));
        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.Fuel && item.Title == "Circle K"));
    }

    [TestMethod]
    public void HealthWithoutAReferenceStaysACapacityAndNeverInventsSoH()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Health, Origin,
            """{"usableBatteryCapacityKwh":67.5}""");

        var families = HistoryFamilies.Read(store, Vehicle, referenceCapacityKwh: null);

        Assert.IsEmpty(families.BatteryHealth);
        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.Health
            && item.Title == "Usable battery capacity"
            && item.Value == "67.5 kWh"));
    }

    [TestMethod]
    public void UnknownCableStateStaysUnknownInsteadOfParked()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.BatteryLevel, Origin,
            """{"batteryPercent":62}""");
        store.Append(Vehicle, HistoryKind.BatteryLevel, Origin.AddMinutes(10),
            """{"batteryPercent":61,"plugged":true}""");
        store.Append(Vehicle, HistoryKind.BatteryLevel, Origin.AddMinutes(20),
            """{"batteryPercent":60,"plugged":false}""");

        var observations = HistoryFamilies.Read(store, Vehicle).Observations
            .Where(item => item.Family == HistoryObservationFamily.BatteryLevel)
            .OrderBy(item => item.At)
            .ToArray();

        Assert.HasCount(3, observations);
        Assert.IsNull(observations[0].Note);
        Assert.AreEqual("Cable connected", observations[1].Note);
        Assert.AreEqual("Cable disconnected", observations[2].Note);
    }

    [TestMethod]
    public void HealthWithoutAnOdometerNeverBecomesAZeroKilometreRecord()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Health, Origin,
            """{"usableBatteryCapacityKwh":67.5}""");

        var families = HistoryFamilies.Read(store, Vehicle, referenceCapacityKwh: 75);

        Assert.IsEmpty(families.BatteryHealth);
        Assert.IsTrue(families.Observations.Any(item =>
            item.Family == HistoryObservationFamily.Health
            && item.Title == "State of health"
            && item.OdometerKm is null));
    }

    [TestMethod]
    public void CoverageNamesTheSpanAndThinSampling()
    {
        var store = new VehicleHistoryStore(filePath);
        foreach (var day in new[] { 0, 4 })
        {
            store.Append(Vehicle, HistoryKind.ConsumptionUnit, Origin.AddDays(day),
                "{\"fetchedAt\":\"" + Origin.AddDays(day).ToString("O")
                + "\",\"values\":{\"odometerKm\":" + (12000 + day) + "}}");
        }

        var coverage = HistoryFamilies.Read(store, Vehicle).Coverage;

        Assert.IsNotNull(coverage);
        Assert.AreEqual(2, coverage.SampledDays);
        Assert.AreEqual(5, coverage.ExpectedDays);
        StringAssert.Contains(coverage.ConfidenceNote, "2 of 5 days");
    }

    [TestMethod]
    public void AStartedSessionIsAvailableBeforeCompletionAndThenClears()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Origin, DomainChargingState.Charging, 11_000, 40,
                LocationName: "Home", Note: "Started by hand", OverstayFee: 12)));

        var active = store.ReadActiveChargingSession(Vehicle);
        Assert.IsNotNull(active);
        Assert.AreEqual("Home", active.Metadata.LocationName);
        Assert.AreEqual("Started by hand", active.Metadata.Note);
        Assert.AreEqual(12, active.Metadata.OverstayFee!.Value, 1e-9);
        Assert.IsNull(active.EnergyKwh);

        Assert.IsTrue(store.UpdateActiveChargingSessionMetadata(Vehicle, active.Id,
            new ChargingSessionMetadata(Note: "Edited while charging", OverstayFee: 7)));
        var edited = store.ReadActiveChargingSession(Vehicle);
        Assert.AreEqual("Edited while charging", edited!.Metadata.Note);
        Assert.AreEqual(7, edited.Metadata.OverstayFee!.Value, 1e-9);

        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Origin.AddMinutes(30), DomainChargingState.Complete, null, 55)));
        Assert.IsNull(store.ReadActiveChargingSession(Vehicle));

        var completed = store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload;
        StringAssert.Contains(completed, "\"note\":\"Edited while charging\"");
        StringAssert.Contains(completed, "\"overstayFee\":7");
    }

    [TestMethod]
    public void ImportedAirQualityFilterAndWarningClearStateDecode()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.AirQuality, Origin,
            "{\"airQualityIndex\":32,\"particulateMatter25\":6.5,"
            + "\"particulateMatter10\":11,\"filterPercent\":80}");
        store.Append(Vehicle, HistoryKind.Warning, Origin.AddHours(1),
            "{\"warning\":\"washerFluid\",\"firstSeen\":\""
            + Origin.AddHours(1).ToString("O")
            + "\",\"clearedAt\":\"" + Origin.AddHours(2).ToString("O")
            + "\",\"status\":\"cleared\",\"detail\":\"Top up washer fluid\","
            + "\"isOpen\":false,\"active\":false}");
        store.Append(Vehicle, HistoryKind.Warning, Origin.AddHours(3),
            "{\"warning\":\"serviceWarning\",\"firstSeen\":\""
            + Origin.AddHours(3).ToString("O") + "\",\"clearedAt\":null,"
            + "\"status\":\"open\",\"isOpen\":true,\"active\":true}");

        var families = HistoryFamilies.Read(store, Vehicle);

        var air = families.Observations.Single(item =>
            item.Family == HistoryObservationFamily.AirQuality);
        StringAssert.Contains(air.Value, "Filter 80 %");
        var cleared = families.Observations.Single(item =>
            item.Family == HistoryObservationFamily.Warning && item.Title == "washerFluid");
        Assert.AreEqual("Clear", cleared.Value);
        StringAssert.Contains(cleared.Note, "Top up washer fluid");
        StringAssert.Contains(cleared.Note, "Cleared");
        var open = families.Observations.Single(item =>
            item.Family == HistoryObservationFamily.Warning && item.Title == "serviceWarning");
        Assert.AreEqual("Active", open.Value);
    }
}
