using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The offline <c>coverage</c> verb and the startup-version line. Fixture stores are seeded
/// through the real history and trip stores in a temp directory, then counted through the
/// verb's own read-only opens: the counts must match the export parse and the shell
/// projections, the output must carry counts only, and counting must create nothing.
/// </summary>
[TestClass]
public sealed class CoverageCliTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN-001");

    private string directory = null!;

    [TestInitialize]
    public void SetUp()
    {
        directory = Path.Combine(
            Path.GetTempPath(), $"hisingen-coverage-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void CleanUp()
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A just-closed SQLite file can still be settling; the temp folder is per-test.
        }
    }

    [TestMethod]
    public void CoverageCountsDerivedHistoryOnFixtureStores()
    {
        SeedFixtureStores();

        var counts = CliEntryPoint.CountCoverage(directory);

        Assert.AreEqual(2L, counts.ChargingSessions,
            "Only sessions the export parse accepts count: the payload without a start is skipped.");
        Assert.AreEqual(1L, counts.ChargingSessionsWithDerivedEnergy);
        Assert.AreEqual(1L, counts.ChargingSessionsWithPricedCost);
        Assert.AreEqual(1L, counts.Trips);
        Assert.AreEqual(1L, counts.OdometerSamples);
        Assert.AreEqual(1L, counts.BatteryHealthReadings,
            "A capacity-only health row and a health row without an odometer are not readings.");
    }

    [TestMethod]
    public void CoverageOnAnEmptyDirectoryCountsZerosAndCreatesNothing()
    {
        var counts = CliEntryPoint.CountCoverage(directory);

        Assert.AreEqual(new CliEntryPoint.CliCoverageCounts(0, 0, 0, 0, 0, 0), counts);
        Assert.IsFalse(File.Exists(Path.Combine(directory, "history.sqlite3")),
            "A read-only count must not create the history database.");
        Assert.IsFalse(File.Exists(Path.Combine(directory, "trips.sqlite3")),
            "A read-only count must not create the trips database.");
    }

    [TestMethod]
    public void CoverageCountsAreStableAcrossRepeatedReadOnlyRuns()
    {
        SeedFixtureStores();

        var first = CliEntryPoint.CountCoverage(directory);
        var second = CliEntryPoint.CountCoverage(directory);

        Assert.AreEqual(first, second);
    }

    [TestMethod]
    public void CoverageVerbPrintsPlainCountsOnly()
    {
        SeedFixtureStores();
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);

        var exit = CliEntryPoint.RunCoverage(
            new[] { "cli", "coverage" }, directory, output, error);

        Assert.AreEqual(0, exit);
        StringAssert.Contains(output.ToString(), "chargingSessions=2");
        StringAssert.Contains(output.ToString(), "chargingSessionsWithDerivedEnergy=1");
        StringAssert.Contains(output.ToString(), "chargingSessionsWithPricedCost=1");
        StringAssert.Contains(output.ToString(), "trips=1");
        StringAssert.Contains(output.ToString(), "odometerSamples=1");
        StringAssert.Contains(output.ToString(), "batteryHealthReadings=1");
        Assert.IsFalse(output.ToString().Contains(Vehicle.Vin, StringComparison.Ordinal),
            "The coverage verb prints counts only, never a VIN.");
        Assert.AreEqual(string.Empty, error.ToString());
    }

    [TestMethod]
    public void CoverageVerbPrintsJsonCountsWithTheJsonSwitch()
    {
        SeedFixtureStores();
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);

        var exit = CliEntryPoint.RunCoverage(
            new[] { "send", "coverage", "--json" }, directory, output, error);

        Assert.AreEqual(0, exit);
        StringAssert.Contains(output.ToString(), "\"chargingSessions\": 2");
        StringAssert.Contains(output.ToString(), "\"trips\": 1");
        StringAssert.Contains(output.ToString(), "\"batteryHealthReadings\": 1");
        Assert.IsFalse(output.ToString().Contains(Vehicle.Vin, StringComparison.Ordinal));
        Assert.AreEqual(string.Empty, error.ToString());
    }

    [TestMethod]
    public void CoverageInvocationRecognizesOnlyTheCoverageVerb()
    {
        Assert.IsTrue(CliEntryPoint.IsCoverageInvocation(new[] { "coverage" }));
        Assert.IsTrue(CliEntryPoint.IsCoverageInvocation(new[] { "cli", "coverage" }));
        Assert.IsTrue(CliEntryPoint.IsCoverageInvocation(new[] { "cli", "send", "Coverage", "--json" }));
        Assert.IsFalse(CliEntryPoint.IsCoverageInvocation(new[] { "cli", "status" }));
        Assert.IsFalse(CliEntryPoint.IsCoverageInvocation(new[] { "cli", "export", "sessions" }));
        Assert.IsFalse(CliEntryPoint.IsCoverageInvocation([]));
    }

    [TestMethod]
    public void CoverageVerbRejectsUnknownSwitchesAsUsage()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);

        var exit = CliEntryPoint.RunCoverage(
            new[] { "cli", "coverage", "--bogus" }, directory, output, error);

        Assert.AreEqual(2, exit);
        StringAssert.Contains(error.ToString(), "Usage: hisingen cli coverage [--json]");
        Assert.AreEqual(string.Empty, output.ToString());
    }

    [TestMethod]
    public void CoverageVerbReportsAnUnreadableStoreAsAFixedSentenceFailure()
    {
        File.WriteAllText(Path.Combine(directory, "history.sqlite3"), "not a database");
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);

        var exit = CliEntryPoint.RunCoverage(
            new[] { "cli", "coverage" }, directory, output, error);

        Assert.AreEqual(1, exit);
        StringAssert.Contains(error.ToString(), "Coverage counts are unavailable.");
        Assert.AreEqual(string.Empty, output.ToString());
    }

    [TestMethod]
    public void StartupVersionLineNamesProcessAndFileVersionOrUnknown()
    {
        Assert.AreEqual("pid=4242 fileVersion=1.2.3.0", App.FormatStartupVersion(4242, "1.2.3.0"));
        Assert.AreEqual("pid=7 fileVersion=unknown", App.FormatStartupVersion(7, null));
        Assert.AreEqual("pid=7 fileVersion=unknown", App.FormatStartupVersion(7, "  "));
        Assert.AreEqual("pid=7 fileVersion=1.2.3.0", App.FormatStartupVersion(7, " 1.2.3.0 "));
    }

    private void SeedFixtureStores()
    {
        var history = new VehicleHistoryStore(Path.Combine(directory, "history.sqlite3"));

        // One priced session with known (derived) energy, one vehicle-telemetry session whose
        // energy stayed unknown, and one payload the export parse cannot accept.
        history.Append(Vehicle, HistoryKind.ChargingSession, Epoch,
            """{"id":"priced","startedAt":"2026-01-01T12:00:00Z","endedAt":"2026-01-01T13:00:00Z","energyKwh":12.5,"energyKwhKnown":true,"wallboxCost":30}""");
        history.Append(Vehicle, HistoryKind.ChargingSession, Epoch.AddDays(1),
            """{"id":"telemetry","startedAt":"2026-01-02T12:00:00Z","source":"vehicleTelemetry"}""");
        history.Append(Vehicle, HistoryKind.ChargingSession, Epoch.AddDays(2),
            """{"id":"no-start"}""");

        // One ConsumptionUnit carrying an odometer, one without.
        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch,
            """{"fetchedAt":"2026-01-01T12:00:00Z","values":{"odometerKm":1000}}""");
        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch.AddHours(1),
            """{"fetchedAt":"2026-01-01T13:00:00Z","values":{"averageConsumption":20}}""");

        // One plotted health reading, one capacity-only row, one without an odometer.
        history.Append(Vehicle, HistoryKind.Health, Epoch,
            """{"timestamp":"2026-01-01T12:00:00Z","stateOfHealthPct":95,"odometerKm":1000}""");
        history.Append(Vehicle, HistoryKind.Health, Epoch.AddDays(1),
            """{"timestamp":"2026-01-02T12:00:00Z","usableBatteryCapacityKwh":70,"odometerKm":1100}""");
        history.Append(Vehicle, HistoryKind.Health, Epoch.AddDays(2),
            """{"timestamp":"2026-01-03T12:00:00Z","stateOfHealthPct":94}""");

        // Three samples, one detected trip.
        var trips = new TripHistoryStore(Path.Combine(directory, "trips.sqlite3"));
        var refresh = trips.BeginRefresh(Vehicle)
            ?? throw new InvalidOperationException("The test scope is being erased.");
        Assert.IsTrue(trips.Record(refresh, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.IsTrue(trips.Record(refresh, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        Assert.IsTrue(trips.Record(refresh, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020)));
    }
}
