using Hisingen.Persistence.Export;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class LocalDataBackupTests
{
    private static readonly TripHistoryScope Scope = new("volvo", "account-1", "BACKUP-VIN");
    private string root = null!;
    private string historyPath = null!;
    private string preferencesPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-backup-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        historyPath = Path.Combine(root, "history.sqlite3");
        preferencesPath = Path.Combine(root, "preferences.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public void ABackupRestoresEveryStoreAndKeepsAPreRestoreCopy()
    {
        var history = new VehicleHistoryStore(historyPath);
        var preferences = new PreferencesStore(preferencesPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        preferences.Set(PreferenceKeys.TimeFormat, "24h");
        var backupPath = Path.Combine(root, "backup.zip");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath,
            ["preferences.sqlite3"] = preferencesPath
        };

        var manifest = LocalDataBackup.Export(backupPath, stores);

        Assert.AreEqual(LocalDataBackup.Format, manifest.Format);
        Assert.AreEqual(2, manifest.Files.Count);
        Assert.IsTrue(File.Exists(backupPath));

        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":80}""");
        preferences.Set(PreferenceKeys.TimeFormat, "12h");
        Assert.AreEqual(2, LocalDataBackup.Restore(backupPath, stores));

        Assert.AreEqual(1L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health));
        Assert.AreEqual("24h", new PreferencesStore(preferencesPath).Get(PreferenceKeys.TimeFormat));
        Assert.IsTrue(File.Exists(historyPath + ".pre-restore"));
        Assert.IsTrue(File.Exists(preferencesPath + ".pre-restore"));
    }

    [TestMethod]
    public void AMacBackupImportsSessionsTelemetryAndSamplesWithoutSettings()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
        var started = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        var json = $$"""
            {
              "schema": "hisingen-backup-v1",
              "exportedAt": "2026-05-02T00:00:00Z",
              "chargingSessions": [
                {
                  "vin": "BACKUP-VIN",
                  "startedAt": "{{started:O}}",
                  "endedAt": "{{started.AddHours(1):O}}",
                  "energyKwh": 12.5,
                  "wallboxEnergyKwh": 13.1,
                  "estimatedCost": 21.4,
                  "locationName": "Home",
                  "currencySymbol": "SEK"
                }
              ],
              "telemetry": [
                {
                  "vin": "BACKUP-VIN",
                  "timestamp": "{{started:O}}",
                  "odometerKm": 12000,
                  "averageConsumption": 18.5,
                  "averageConsumptionUnit": "kWh",
                  "latitude": 57.7,
                  "longitude": 11.9
                }
              ],
              "chargingSamples": [
                {
                  "sessionId": "mac-{{started.UtcTicks}}",
                  "vin": "BACKUP-VIN",
                  "timestamp": "{{started.AddMinutes(10):O}}",
                  "soc": 40,
                  "powerKw": 11,
                  "voltageVolts": 230,
                  "currentAmps": 16
                }
              ],
              "accounts": [{ "token": "must-not-be-read" }]
            }
            """;

        var imported = LocalDataBackup.ImportMacHistory(
            json, "volvo", "account-1", history, trips, fallbackVin: null);

        Assert.IsTrue(imported.Imported);
        Assert.AreEqual(1, imported.Sessions);
        Assert.AreEqual(1, imported.Telemetry);
        Assert.AreEqual(1, imported.ChargingSamples);
        var session = history.Read(Scope, HistoryKind.ChargingSession).Single();
        Assert.IsTrue(session.Payload.Contains("\"locationName\":\"Home\"", StringComparison.Ordinal));
        Assert.IsTrue(session.Payload.Contains("\"wallboxEnergyKwh\":13.1", StringComparison.Ordinal));
        Assert.IsTrue(session.Payload.Contains("\"energyKwhKnown\":true", StringComparison.Ordinal));
        Assert.HasCount(1, history.Read(Scope, HistoryKind.ChargingSample));
        Assert.HasCount(1, history.Read(Scope, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public void MacImportKeepsTheNewHistoryFamilies()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
        var at = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        var json = $$"""
            {
              "schema": "hisingen-backup-v1",
              "batteryHealth": [{"vin":"BACKUP-VIN","timestamp":"{{at:O}}",
                "odometerKm":12000,"stateOfHealthPct":94.5,"degradationPct":5.5,
                "effectiveUsableKwh":74,"measurementSource":"calculated-v2"}],
              "airQuality": [{"vin":"BACKUP-VIN","timestamp":"{{at:O}}",
                "aqi":32,"pm25":6.5,"pm10":11,"filterPercent":80}],
              "tyrePressure": [{"vin":"BACKUP-VIN","timestamp":"{{at:O}}",
                "position":"frontLeft","kilopascals":240,"referenceKilopascals":250}],
              "warningEvents": [{"vin":"BACKUP-VIN","warning":"washerFluid",
                "firstSeen":"{{at:O}}","clearedAt":null}],
              "connectivity": [{"vin":"BACKUP-VIN","timestamp":"{{at:O}}",
                "networkType":"LTE","signalBars":4,"wakeReason":"charging"}],
              "cabinClimate": [{"vin":"BACKUP-VIN","timestamp":"{{at:O}}",
                "interiorCelsius":21.5,"requestedCelsius":22}],
              "fuelEntries": [{"vin":"BACKUP-VIN","date":"{{at:O}}",
                "liters":42.5,"pricePerLiter":19.9,"odometerKm":12010}],
              "maintenanceEntries": [{"vin":"BACKUP-VIN","date":"{{at:O}}",
                "odometerKm":12000,"kind":"service","title":"Oil service",
                "notes":"Done","cost":1200}]
            }
            """;

        var imported = LocalDataBackup.ImportMacHistory(
            json, "volvo", "account-1", history, trips, fallbackVin: null);

        Assert.IsTrue(imported.Imported);
        Assert.AreEqual(1, imported.BatteryHealth);
        Assert.AreEqual(1, imported.AirQuality);
        Assert.AreEqual(1, imported.TyrePressure);
        Assert.AreEqual(1, imported.Warnings);
        Assert.AreEqual(1, imported.Connectivity);
        Assert.AreEqual(1, imported.CabinClimate);
        Assert.AreEqual(1, imported.Fuel);
        Assert.AreEqual(1, imported.Maintenance);
        Assert.HasCount(1, history.Read(Scope, HistoryKind.Health));
        Assert.HasCount(1, history.Read(Scope, HistoryKind.Warning));
        var tyre = history.Read(Scope, HistoryKind.TyrePressure).Single().Payload;
        Assert.IsTrue(tyre.Contains("\"position\":\"frontLeft\"", StringComparison.Ordinal));
        Assert.IsFalse(tyre.Contains("BACKUP-VIN", StringComparison.Ordinal),
            "The scope owns the VIN; a payload must not repeat it.");
    }
}
