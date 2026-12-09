using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryWavePersistenceTests
{
    private static readonly DateTimeOffset At = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-wave-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private static ReadingSnapshot SnapshotAt(
        DateTimeOffset at, params (string Key, double Value)[] values) =>
        new(at, values.ToDictionary(item => item.Key, item => (double?)item.Value, StringComparer.Ordinal), []);

    [TestMethod]
    public void TyreHeartbeatKeepsAnUnchangedRefreshButWritesAHourlySample()
    {
        var store = new VehicleHistoryStore(filePath);
        var snapshot = SnapshotAt(At,
            ("tyrePressure.frontLeft", 240), ("tyrePressure.frontRight", 240));

        Assert.AreEqual(2, HistoryFamilyRecorder.Record(store, Vehicle, snapshot));
        Assert.AreEqual(0, HistoryFamilyRecorder.Record(store, Vehicle,
            SnapshotAt(At.AddMinutes(10), ("tyrePressure.frontLeft", 240), ("tyrePressure.frontRight", 240))));
        Assert.AreEqual(0, HistoryFamilyRecorder.Record(store, Vehicle,
            SnapshotAt(At.AddMinutes(20), ("tyrePressure.frontLeft", 240.4), ("tyrePressure.frontRight", 239.8))));
        Assert.AreEqual(2, HistoryFamilyRecorder.Record(store, Vehicle,
            SnapshotAt(At.AddHours(1), ("tyrePressure.frontLeft", 240), ("tyrePressure.frontRight", 240))));
        Assert.AreEqual(4L, store.Count(Vehicle, HistoryKind.TyrePressure));
    }

    [TestMethod]
    public void TyreAndAirQualityValuesRoundTripStructured()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle, SnapshotAt(At,
            ("tyrePressure.frontLeft", 240), ("tyrePressure.frontRight", 235),
            ("airQualityIndex", 22), ("particulateMatter25", 5.5), ("particulateMatter10", 9.25),
            ("filterRemainingPercent", 74)));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(2, families.TyrePressureReadings);
        var frontLeft = families.TyrePressureReadings.Single(reading =>
            reading.Position == TyrePosition.FrontLeft);
        Assert.AreEqual(240, frontLeft.Kilopascals, 0.001);
        var air = families.AirQualityReadings.Single();
        Assert.AreEqual(22, air.AirQualityIndex);
        Assert.AreEqual(5.5, air.ParticulateMatter25);
        Assert.AreEqual(9.25, air.ParticulateMatter10);
        Assert.AreEqual(74, air.FilterRemainingPercent);
    }

    [TestMethod]
    public void FuelAndMaintenanceEditorsPersistUpdateAndDelete()
    {
        var store = new VehicleHistoryStore(filePath);
        var fuelId = store.AddFuelFill(Vehicle, new FuelFillDraft(
            At, 40, 18.5, 12345, "Station", "Full tank"), At);
        Assert.IsTrue(fuelId > 0);
        var update = new FuelFillDraft(At, 42, 18.75, 12350, "Station", "Corrected");
        Assert.IsTrue(store.UpdateFuelFill(Vehicle, fuelId, update, At));
        var afterUpdate = HistoryFamilies.Read(store, Vehicle).FuelFills.Single();
        Assert.AreEqual(42, afterUpdate.Liters);
        Assert.AreEqual("Corrected", afterUpdate.Note);

        var maintenanceId = store.AddMaintenance(Vehicle, new MaintenanceDraft(
            At, MaintenanceKind.Service, "Annual service", 12350, 4200, "Oil and filter"), At);
        Assert.IsTrue(maintenanceId > 0);
        Assert.IsTrue(store.UpdateMaintenance(Vehicle, maintenanceId,
            new MaintenanceDraft(At, MaintenanceKind.Repair, "Brake service", 12400, 5000, null), At));
        var maintenance = HistoryFamilies.Read(store, Vehicle).Maintenance.Single();
        Assert.AreEqual(MaintenanceKind.Repair, maintenance.Kind);
        Assert.AreEqual("Brake service", maintenance.Title);

        Assert.IsTrue(store.DeleteFuelFill(Vehicle, fuelId));
        Assert.IsTrue(store.DeleteMaintenance(Vehicle, maintenanceId));
        var empty = HistoryFamilies.Read(store, Vehicle);
        Assert.AreEqual(0, empty.FuelFills.Count);
        Assert.AreEqual(0, empty.Maintenance.Count);
    }

    [TestMethod]
    public void InvalidEditorDraftsAreRefused()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.AreEqual(0, store.AddFuelFill(Vehicle,
            new FuelFillDraft(At, 0, 18, null), At));
        Assert.AreEqual(0, store.AddFuelFill(Vehicle,
            new FuelFillDraft(At.AddDays(3), 40, 18, null), At));
        Assert.AreEqual(0, store.AddMaintenance(Vehicle,
            new MaintenanceDraft(At, MaintenanceKind.Service, " ", null, null), At));
    }

    [TestMethod]
    public void TypedXlsxWritesNumbersAndDatesInsteadOfTextCells()
    {
        var dataset = new HistoryDataset(
            "Charging sessions",
            ["Started", "Energy", "Cost"],
            [["2026-05-01T08:00:00Z", "12.5", "21.40"]]);

        var bytes = HistoryDocumentExporter.Xlsx(dataset);

        using var archive = new System.IO.Compression.ZipArchive(
            new MemoryStream(bytes), System.IO.Compression.ZipArchiveMode.Read);
        using var reader = new StreamReader(
            archive.GetEntry("xl/worksheets/sheet1.xml")!.Open(), Encoding.UTF8);
        var xml = reader.ReadToEnd();
        StringAssert.Contains(xml, "s=\"1\"");
        StringAssert.Contains(xml, "<v>46143.3333333333");
        StringAssert.Contains(xml, "<v>12.5</v>");
        StringAssert.Contains(xml, "<v>21.4</v>");
        StringAssert.Contains(xml, "t=\"inlineStr\"");
        Assert.IsNotNull(archive.GetEntry("xl/styles.xml"));
    }

    [TestMethod]
    public void EnergyBreakdownSamplesDecodeForTheMonthlySplit()
    {
        var store = new VehicleHistoryStore(filePath);
        var payload = JsonSerializer.Serialize(new
        {
            reportedAt = At,
            driving = 10.5,
            climate = 2.5,
            battery = 1.0,
            other = 0.5
        });
        store.Append(Vehicle, HistoryKind.EnergyBreakdown, At, payload);

        var sample = HistoryFamilies.Read(store, Vehicle).EnergyBreakdowns.Single();

        Assert.AreEqual(10.5, sample.Driving);
        Assert.AreEqual(2.5, sample.Climate);
        Assert.AreEqual(1.0, sample.Battery);
        Assert.AreEqual(0.5, sample.Other);
    }

    [TestMethod]
    public void EveryShippedLocaleCarriesTheReportAndSummaryLabels()
    {
        var strings = StringsDirectory();
        var locales = Directory.GetDirectories(strings)
            .Select(Path.GetFileName)
            .Where(locale => locale is not null)
            .OrderBy(locale => locale, StringComparer.Ordinal)
            .ToArray();
        Assert.HasCount(15, locales);
        var keys = new[]
        {
            "LogReportPeriod", "LogReportCostsNote", "LogSummaryTitle",
            "LogSummarySoh", "LogSummaryAverageDailyDistance", "LogAllRecordedHistory",
            "LogEmissionsHeading", "LogEmissionsAssumptions"
        };
        foreach (var locale in locales)
        {
            var path = Path.Combine(strings, locale!, "Resources.resw");
            Assert.IsTrue(File.Exists(path), path);
            var text = File.ReadAllText(path);
            foreach (var key in keys)
            {
                StringAssert.Contains(text, $"name=\"{key}\"", locale + " is missing " + key);
            }
        }
    }

    private static string StringsDirectory()
    {
        if (Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT") is { Length: > 0 } root)
        {
            var rooted = Path.Combine(root, "Windows", "src", "Hisingen.App", "Strings");
            if (Directory.Exists(rooted))
            {
                return rooted;
            }
        }

        foreach (var searchRoot in new[]
                 {
                     Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
                     AppContext.BaseDirectory
                 }.Where(candidate => !string.IsNullOrWhiteSpace(candidate)))
        {
            for (var directory = new DirectoryInfo(searchRoot!);
                 directory is not null;
                 directory = directory.Parent)
            {
                var candidate = Path.Combine(
                    directory.FullName, "Windows", "src", "Hisingen.App", "Strings");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException(
            $"Could not find the Windows string resources from '{AppContext.BaseDirectory}'.");
    }
}
