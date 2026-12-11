using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class LocalDataBackupTests
{
    private static readonly TripHistoryScope Scope = new("volvo", "account-1", "BACKUP-VIN");
    private static readonly PreferenceDescriptor<string> Ownership = new(
        VehicleOwnership.PreferenceKey, string.Empty, value => value);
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
    public void ABackupCarriesTheNotificationClaimLedgerAndRestoresIt()
    {
        var history = new VehicleHistoryStore(historyPath);
        var claimsPath = Path.Combine(root, "notification-claims.sqlite3");
        var claims = new NotificationClaimStore(claimsPath);
        var claimedAt = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        const string key = "2026-06-01|DailySummary|opaque-car";
        Assert.IsTrue(claims.TryClaim(key, claimedAt));
        var backupPath = Path.Combine(root, "claims-backup.zip");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath,
            ["notification-claims.sqlite3"] = claimsPath
        };

        var manifest = LocalDataBackup.Export(backupPath, stores);

        Assert.HasCount(2, manifest.Files);
        claims.Clear();
        Assert.AreEqual(2, LocalDataBackup.Restore(backupPath, stores));
        Assert.IsFalse(new NotificationClaimStore(claimsPath).TryClaim(key, claimedAt),
            "The restored ledger still holds the claim.");
    }

    [TestMethod]
    public void RestoreRefusesAStoreWhoseUserVersionDiffersFromTheManifest()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        var backupPath = Path.Combine(root, "schema-backup.zip");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath
        };
        LocalDataBackup.Export(backupPath, stores);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":80}""");

        RewriteManifestUserVersion(backupPath, "history.sqlite3", 999);

        Assert.ThrowsExactly<InvalidDataException>(() => LocalDataBackup.Restore(backupPath, stores));
        Assert.AreEqual(2L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health),
            "A refused restore must not touch the live store.");
    }

    [TestMethod]
    public void RestoreRefusesAnOversizedEntryBeforeWritingIt()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath
        };
        var backupPath = Path.Combine(root, "oversized-entry-backup.zip");
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Create))
        {
            WriteManifest(archive, new LocalBackupEntry("history.sqlite3", "0", 0));
            WriteZeroEntry(archive, "history.sqlite3", LocalDataBackup.MaximumEntryBytes + 1);
        }

        Assert.IsTrue(new FileInfo(backupPath).Length < LocalDataBackup.MaximumArchiveBytes,
            "The crafted archive is a zip bomb shape: tiny on disk, oversized uncompressed.");
        var liveLength = new FileInfo(historyPath).Length;

        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => LocalDataBackup.Restore(backupPath, stores));

        StringAssert.Contains(error.Message, "too large");
        Assert.AreEqual(liveLength, new FileInfo(historyPath).Length,
            "A refused restore must not write the oversized entry over the live store.");
        Assert.IsFalse(File.Exists(historyPath + ".pre-restore"));
        Assert.AreEqual(1L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health));
    }

    [TestMethod]
    public void RestoreRefusesAnOversizedManifest()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath
        };
        var backupPath = Path.Combine(root, "oversized-manifest-backup.zip");
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Create))
        {
            var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using var writer = new StreamWriter(manifestEntry.Open());
            writer.Write(new string('x', checked((int)LocalDataBackup.MaximumManifestBytes + 1)));
        }

        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => LocalDataBackup.Restore(backupPath, stores));

        StringAssert.Contains(error.Message, "manifest is too large");
        Assert.IsFalse(File.Exists(historyPath + ".pre-restore"));
        Assert.AreEqual(1L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health),
            "A refused restore must not touch the live store.");
    }

    [TestMethod]
    public void RestoreRefusesEntriesWhoseTotalDeclaredSizeExceedsTheTotalCap()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath
        };
        // Each listing is under the per-entry cap, but the declared lengths accumulate past
        // the total cap, so the cumulative gate fires before any extraction.
        var entryLength = LocalDataBackup.MaximumTotalExtractedBytes / 3 + 1;
        Assert.IsTrue(entryLength <= LocalDataBackup.MaximumEntryBytes);
        var backupPath = Path.Combine(root, "oversized-total-backup.zip");
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Create))
        {
            var declared = new LocalBackupEntry("history.sqlite3", "0", 0);
            WriteManifest(archive, declared, declared, declared);
            WriteZeroEntry(archive, "history.sqlite3", entryLength);
        }

        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => LocalDataBackup.Restore(backupPath, stores));

        StringAssert.Contains(error.Message, "total size");
        Assert.IsFalse(File.Exists(historyPath + ".pre-restore"));
        Assert.AreEqual(1L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health),
            "A refused restore must not touch the live store.");
    }

    [TestMethod]
    public void RestoreRefusesAnArchiveLargerThanTheArchiveCap()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath
        };
        var backupPath = Path.Combine(root, "oversized-archive-backup.zip");
        using (var stream = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write([(byte)'P', (byte)'K'], 0, 2);
            stream.SetLength(LocalDataBackup.MaximumArchiveBytes + 1);
        }

        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => LocalDataBackup.Restore(backupPath, stores));

        StringAssert.Contains(error.Message, "archive is too large");
        Assert.IsFalse(File.Exists(historyPath + ".pre-restore"));
        Assert.AreEqual(1L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health),
            "A refused restore must not touch the live store.");
    }

    [TestMethod]
    public void RestoreRefusesAManifestWithoutFiles()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Scope, HistoryKind.Health, DateTimeOffset.UtcNow, """{"battery":90}""");
        var stores = new Dictionary<string, string>
        {
            ["history.sqlite3"] = historyPath
        };
        var backupPath = Path.Combine(root, "manifest-without-files-backup.zip");
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Create))
        {
            var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using var writer = new StreamWriter(manifestEntry.Open());
            writer.Write("{\"Format\":\"" + LocalDataBackup.Format
                + "\",\"Version\":1,\"ExportedAt\":\"2026-05-02T00:00:00Z\"}");
        }

        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => LocalDataBackup.Restore(backupPath, stores));

        StringAssert.Contains(error.Message, "unreadable");
        Assert.IsFalse(File.Exists(historyPath + ".pre-restore"));
        Assert.AreEqual(1L, new VehicleHistoryStore(historyPath).Count(Scope, HistoryKind.Health),
            "A refused restore must not touch the live store.");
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

    [TestMethod]
    public void AMacSessionKeepsCurrencyPlaceChargeSummaryAndTariffFields()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
        var started = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        var backup = MacBackup(includesCoordinates: true);
        backup["chargingSessions"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["startedAt"] = started.ToString("O"),
            ["endedAt"] = started.AddHours(1).ToString("O"),
            ["startSoc"] = 18,
            ["endSoc"] = 82,
            ["energyKwh"] = 45.5,
            ["peakKw"] = 151.2,
            ["averageKw"] = 61.4,
            ["locationName"] = "Home",
            ["lifecycle"] = "completed",
            ["completionReason"] = "target_reached",
            ["energySource"] = "observed_power_integration",
            ["confidence"] = "high",
            ["sampleCoverage"] = 0.92,
            ["usableCapacityKwh"] = 78,
            ["tariffPricePerKwh"] = 1.25,
            ["nightTariffEnabled"] = true,
            ["nightTariffPricePerKwh"] = 0.85,
            ["nightTariffStartHour"] = 22,
            ["nightTariffEndHour"] = 6,
            ["estimatedCost"] = 56.9,
            ["currency"] = "SEK",
            ["targetSoc"] = 80,
            ["summaryVersion"] = 2,
            ["wallboxChargerID"] = "wb-1",
            ["wallboxEnergyKwh"] = 46.2,
            ["wallboxEnergySource"] = "metered",
            ["wallboxMeasuredAt"] = started.AddHours(1).ToString("O"),
            ["wallboxCost"] = 58.3,
            ["wallboxCostMethod"] = "metered",
            ["wallboxPriceSource"] = "spot",
            ["place"] = "public"
        });
        backup["telemetry"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = started.ToString("O"),
            ["odometerKm"] = 12000,
            ["averageConsumption"] = 18.5,
            ["unit"] = "kWh"
        });
        backup["chargingSamples"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["sessionId"] = "mac-database-session",
            ["timestamp"] = started.AddMinutes(10).ToString("O"),
            ["soc"] = 40,
            ["powerKw"] = 11,
            ["voltageVolts"] = 230,
            ["currentAmps"] = 16,
            ["chargingType"] = "AC"
        });

        var imported = LocalDataBackup.ImportMacHistory(
            backup.ToJsonString(), "volvo", "account-1", history, trips);

        Assert.IsTrue(imported.Imported);
        Assert.AreEqual(1, imported.Sessions);
        var session = JsonNode.Parse(
            history.Read(Scope, HistoryKind.ChargingSession).Single().Payload)!.AsObject();
        Assert.AreEqual("SEK", session["currencySymbol"]!.GetValue<string>());
        Assert.AreEqual("SEK", session["currency"]!.GetValue<string>());
        Assert.AreEqual("public", session["place"]!.GetValue<string>());
        Assert.AreEqual("Home", session["locationName"]!.GetValue<string>());
        Assert.AreEqual(18d, session["startSoc"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(82d, session["endSoc"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(151.2d, session["peakKw"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(61.4d, session["averageKw"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual("high", session["confidence"]!.GetValue<string>());
        Assert.AreEqual(0.92d, session["sampleCoverage"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(80d, session["targetSoc"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(1.25d, session["tariffPricePerKwh"]!.GetValue<double>(), 1e-9);
        Assert.IsTrue(session["nightTariffEnabled"]!.GetValue<bool>());
        Assert.AreEqual(0.85d, session["nightTariffPricePerKwh"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(22, session["nightTariffStartHour"]!.GetValue<int>());
        Assert.AreEqual(6, session["nightTariffEndHour"]!.GetValue<int>());
        Assert.AreEqual(56.9d, session["storedCost"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(78d, session["usableCapacityKwh"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual("observed_power_integration", session["energySource"]!.GetValue<string>());
        Assert.AreEqual("target_reached", session["completionReason"]!.GetValue<string>());
        Assert.AreEqual("completed", session["lifecycleState"]!.GetValue<string>());
        Assert.AreEqual(2, session["summaryVersion"]!.GetValue<int>());
        Assert.AreEqual("wb-1", session["wallboxChargerID"]!.GetValue<string>());
        Assert.AreEqual(46.2d, session["wallboxEnergyKwh"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(58.3d, session["wallboxCost"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual("metered", session["wallboxCostMethod"]!.GetValue<string>());
        Assert.AreEqual("spot", session["wallboxPriceSource"]!.GetValue<string>());

        var telemetry = JsonNode.Parse(
            history.Read(Scope, HistoryKind.ConsumptionUnit).Single().Payload)!.AsObject();
        Assert.AreEqual("kWh", telemetry["averageConsumptionUnit"]!.GetValue<string>());

        var sample = JsonNode.Parse(
            history.Read(Scope, HistoryKind.ChargingSample).Single().Payload)!.AsObject();
        Assert.AreEqual(session["id"]!.GetValue<string>(), sample["sessionId"]!.GetValue<string>());
        Assert.AreEqual(11000d, sample["powerWatts"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual("AC", sample["chargingType"]!.GetValue<string>());
    }

    [TestMethod]
    public void OpenWarningsAmbientTemperatureStoredCostAndInvalidOwnershipKeepTheirState()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
        var at = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        var json = $$"""
            {
              "schema": "hisingen-backup-v1",
              "warningEvents": [{"vin":"BACKUP-VIN","warning":"washerFluid",
                "firstSeen":"{{at:O}}"}],
              "telemetry": [{"vin":"BACKUP-VIN","timestamp":"{{at:O}}",
                "odometerKm":12000,"ambientTempC":-3.5}],
              "chargingSessions": [{"vin":"BACKUP-VIN","startedAt":"{{at:O}}",
                "endedAt":"{{at.AddHours(1):O}}","energyKwh":10,
                "estimatedCost":99,"storedCost":42,"currency":"SEK"}],
              "ownership": [{"vin":"BACKUP-VIN","purchasePrice":300000}]
            }
            """;

        var imported = LocalDataBackup.ImportMacHistory(
            json, "volvo", "account-1", history, trips, fallbackVin: null);

        var warning = JsonNode.Parse(
            history.Read(Scope, HistoryKind.Warning).Single().Payload)!.AsObject();
        Assert.IsTrue(warning["isOpen"]!.GetValue<bool>(),
            "macOS omits clearedAt for an open warning.");
        var telemetry = history.Read(Scope, HistoryKind.ConsumptionUnit).Single().Payload;
        StringAssert.Contains(telemetry, "\"ambientTemperatureCelsius\":-3.5");
        var session = JsonNode.Parse(
            history.Read(Scope, HistoryKind.ChargingSession).Single().Payload)!.AsObject();
        Assert.AreEqual(42d, session["storedCost"]!.GetValue<double>(), 1e-9,
            "An explicit stored cost is not replaced by the estimate.");
        Assert.AreEqual(99d, session["estimatedCost"]!.GetValue<double>(), 1e-9);
        StringAssert.Contains(imported.Note ?? string.Empty, "ownership",
            "A rejected ownership row is named, not silently dropped.");
    }

    [TestMethod]
    public void ImportingTheSameMacBackupTwiceAddsNoDuplicateRows()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
        var preferences = new PreferencesStore(preferencesPath);
        var at = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        var backup = MacBackup();
        backup["chargingSessions"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["startedAt"] = at.ToString("O"),
            ["endedAt"] = at.AddHours(1).ToString("O"),
            ["startSoc"] = 30,
            ["endSoc"] = 70,
            ["energyKwh"] = 30,
            ["currency"] = "SEK",
            ["place"] = "home"
        });
        backup["telemetry"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = at.ToString("O"),
            ["odometerKm"] = 12000
        });
        backup["chargingSamples"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["sessionId"] = "mac-database-session",
            ["timestamp"] = at.AddMinutes(10).ToString("O"),
            ["soc"] = 45,
            ["powerKw"] = 11
        });
        backup["batteryHealth"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = at.ToString("O"),
            ["odometerKm"] = 12000,
            ["stateOfHealthPct"] = 94.5,
            ["degradationPct"] = 5.5,
            ["effectiveUsableKwh"] = 74,
            ["measurementSource"] = "calculated-v2"
        });
        backup["airQuality"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = at.ToString("O"),
            ["aqi"] = 32,
            ["pm25"] = 6.5,
            ["pm10"] = 11,
            ["filterPercent"] = 80
        });
        backup["tyrePressure"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = at.ToString("O"),
            ["position"] = "frontLeft",
            ["kilopascals"] = 240,
            ["referenceKilopascals"] = 250
        });
        backup["warningEvents"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["warning"] = "washerFluid",
            ["firstSeen"] = at.ToString("O"),
            ["clearedAt"] = at.AddMinutes(5).ToString("O"),
            ["detail"] = "Top up washer fluid"
        });
        backup["remoteCommands"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["command"] = "lock",
            ["status"] = "completed",
            ["executedAt"] = at.ToString("O"),
            ["durationMs"] = 180,
            ["errorMessage"] = null
        });
        backup["connectivity"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = at.ToString("O"),
            ["networkType"] = "LTE",
            ["signalBars"] = 4,
            ["wakeReason"] = "charging"
        });
        backup["cabinClimate"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["timestamp"] = at.ToString("O"),
            ["interiorCelsius"] = 21.5,
            ["requestedCelsius"] = 22
        });
        backup["fuelEntries"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["date"] = at.ToString("O"),
            ["liters"] = 42.5,
            ["pricePerLiter"] = 19.9,
            ["odometerKm"] = 12010
        });
        backup["maintenanceEntries"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["date"] = at.ToString("O"),
            ["odometerKm"] = 12000,
            ["kind"] = "service",
            ["title"] = "Oil service",
            ["notes"] = "Done",
            ["cost"] = 1200
        });
        backup["ownership"]!.AsArray().Add(new JsonObject
        {
            ["vin"] = "BACKUP-VIN",
            ["purchasePrice"] = 480000,
            ["purchaseDate"] = "2024-03-01",
            ["annualDeclinePercent"] = 12
        });
        var json = backup.ToJsonString();

        var first = LocalDataBackup.ImportMacHistory(
            json, "volvo", "account-1", history, trips, preferences: preferences);

        Assert.IsTrue(first.Imported);
        Assert.AreEqual(1, first.Sessions);
        Assert.AreEqual(1, first.Telemetry);
        Assert.AreEqual(1, first.ChargingSamples);
        Assert.AreEqual(1, first.BatteryHealth);
        Assert.AreEqual(1, first.AirQuality);
        Assert.AreEqual(1, first.TyrePressure);
        Assert.AreEqual(1, first.Warnings);
        Assert.AreEqual(1, first.Connectivity);
        Assert.AreEqual(1, first.CabinClimate);
        Assert.AreEqual(1, first.Fuel);
        Assert.AreEqual(1, first.Maintenance);
        Assert.AreEqual(1, first.RemoteCommands);
        Assert.AreEqual(1, first.Ownership);
        Assert.AreEqual(13, first.Total);
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.ChargingSession));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.ChargingSample));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Health));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.AirQuality));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.TyrePressure));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Warning));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Activity));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Connectivity));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.CabinClimate));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Fuel));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Maintenance));
        var storedOwnership = preferences.Get(Ownership, PreferenceScope.Vehicle("BACKUP-VIN"));
        StringAssert.Contains(storedOwnership, "\"PurchasePrice\":480000");
        StringAssert.Contains(storedOwnership, "\"PurchaseDate\":\"2024-03-01\"");
        StringAssert.Contains(storedOwnership, "\"AnnualDeclinePercent\":12");

        var warning = JsonNode.Parse(
            history.Read(Scope, HistoryKind.Warning).Single().Payload)!.AsObject();
        Assert.IsFalse(warning["isOpen"]!.GetValue<bool>());
        Assert.AreEqual("cleared", warning["status"]!.GetValue<string>());
        Assert.AreEqual(at.AddMinutes(5).ToString("O"),
            warning["clearedAt"]!.GetValue<string>());
        Assert.AreEqual("Top up washer fluid", warning["detail"]!.GetValue<string>());
        var air = JsonNode.Parse(
            history.Read(Scope, HistoryKind.AirQuality).Single().Payload)!.AsObject();
        Assert.AreEqual(80d, air["filterPercent"]!.GetValue<double>(), 1e-9);
        Assert.AreEqual(80d, air["filterRemainingPercent"]!.GetValue<double>(), 1e-9);

        var second = LocalDataBackup.ImportMacHistory(
            json, "volvo", "account-1", history, trips, preferences: preferences);

        Assert.IsNull(second.Error);
        Assert.AreEqual(0, second.Total);
        Assert.AreEqual(0, second.RemoteCommands);
        Assert.AreEqual(0, second.Ownership);
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.ChargingSession));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.ChargingSample));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Health));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.AirQuality));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.TyrePressure));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Warning));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Activity));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Connectivity));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.CabinClimate));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Fuel));
        Assert.AreEqual(1L, history.Count(Scope, HistoryKind.Maintenance));
    }

    private static void WriteManifest(ZipArchive archive, params LocalBackupEntry[] files)
    {
        var manifest = new LocalBackupManifest(
            LocalDataBackup.Format, LocalDataBackup.CurrentVersion, DateTimeOffset.UtcNow, files);
        var entry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(JsonSerializer.Serialize(manifest));
    }

    private static void WriteZeroEntry(ZipArchive archive, string name, long bytes)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var zeros = new byte[1024 * 1024];
        var remaining = bytes;
        while (remaining > 0)
        {
            var chunk = (int)Math.Min(zeros.Length, remaining);
            stream.Write(zeros, 0, chunk);
            remaining -= chunk;
        }
    }

    private static void RewriteManifestUserVersion(string backupPath, string name, long version)
    {
        using var archive = ZipFile.Open(backupPath, ZipArchiveMode.Update);
        var manifestEntry = archive.GetEntry("manifest.json")!;
        LocalBackupManifest manifest;
        using (var reader = new StreamReader(manifestEntry.Open()))
        {
            manifest = JsonSerializer.Deserialize<LocalBackupManifest>(reader.ReadToEnd())!;
        }

        manifestEntry.Delete();
        var updated = manifest with
        {
            Files = manifest.Files
                .Select(entry => entry.Name == name ? entry with { UserVersion = version } : entry)
                .ToArray()
        };
        var replacement = archive.CreateEntry("manifest.json");
        using var writer = new StreamWriter(replacement.Open());
        writer.Write(JsonSerializer.Serialize(updated));
    }

    private static JsonObject MacBackup(bool includesCoordinates = false)
    {
        var root = new JsonObject
        {
            ["schema"] = HistoryBackupValidator.Schema,
            ["exportedAt"] = "2026-05-02T00:00:00Z",
            ["includesCoordinates"] = includesCoordinates,
            ["provenance"] = HistoryBackupValidator.MacOsProvenance
        };
        foreach (var collection in HistoryBackupValidator.Collections)
        {
            root[collection] = new JsonArray();
        }

        return root;
    }
}
