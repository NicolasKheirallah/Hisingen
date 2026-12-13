using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryWarningEpisodeTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-warning-episodes-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private static ReadingSnapshot Snapshot(
        DateTimeOffset at, params (string Key, double Value)[] values) =>
        new(at, values.ToDictionary(item => item.Key, item => (double?)item.Value, StringComparer.Ordinal), []);

    [TestMethod]
    public void AnOpenWarningThatBeganBeforeThePeriodStaysOneOpenEpisode()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin, ("serviceWarning", 1)));

        // A later refresh that says nothing about warnings must not close or duplicate it.
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddDays(1), ("tyrePressure.frontLeft", 240)));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(1, families.WarningEpisodes);
        var episode = families.WarningEpisodes[0];
        Assert.IsTrue(episode.IsOpen);
        Assert.AreEqual(Origin, episode.FirstSeen);
        Assert.AreEqual(Origin, episode.LastSeen);
        Assert.AreEqual("Service due", episode.Title);

        var observations = families.Observations
            .Where(item => item.Family == HistoryObservationFamily.Warning)
            .ToArray();
        Assert.HasCount(1, observations);
        Assert.AreEqual("Active", observations[0].Value);
        Assert.AreEqual(Origin, observations[0].At);
        StringAssert.Contains(observations[0].Note, "Still reported");
    }

    [TestMethod]
    public void TwoOpenReportsUseSinceAndStillReportedWithoutAFalseLastSeen()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin, ("serviceWarning", 1)));
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(1), ("serviceWarning", 1)));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Warning));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(1, families.WarningEpisodes);
        Assert.IsTrue(families.WarningEpisodes[0].IsOpen);
        var observation = families.Observations.Single(item =>
            item.Family == HistoryObservationFamily.Warning);
        StringAssert.Contains(observation.Note, "Since");
        StringAssert.Contains(observation.Note, "Still reported");
        Assert.IsFalse((observation.Note ?? string.Empty)
            .Contains("Last reported", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ClearedAtOnlyClosedIntervalAbsorbsALiveOpenReport()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Warning, Origin,
            """{"warning":"oil","firstSeen":"2026-02-01T08:00:00Z","clearedAt":"2026-02-01T10:00:00Z"}""");
        store.Append(Vehicle, HistoryKind.Warning, Origin.AddHours(1),
            """{"code":"oilWarning","message":"Oil","isOpen":true,"reportedAt":"2026-02-01T09:00:00Z"}""");

        Assert.IsFalse(HistoryFamilies.IsWarningOpen(
            """{"warning":"oil","firstSeen":"2026-02-01T08:00:00Z","clearedAt":"2026-02-01T10:00:00Z"}"""));
        Assert.IsTrue(HistoryFamilies.IsWarningOpen(
            """{"code":"oilWarning","isOpen":true,"reportedAt":"2026-02-01T09:00:00Z"}"""));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(1, families.WarningEpisodes);
        var episode = families.WarningEpisodes[0];
        Assert.IsFalse(episode.IsOpen);
        Assert.AreEqual(Origin, episode.FirstSeen);
        Assert.AreEqual(Origin.AddHours(2), episode.ClearedAt);
        Assert.HasCount(1, families.Observations
            .Where(item => item.Family == HistoryObservationFamily.Warning));
    }

    [TestMethod]
    public void ExteriorLightWarningIsRecordedAndCleared()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.AreEqual(1, HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin, ("exteriorLightWarning", 1))));
        var open = HistoryFamilies.Read(store, Vehicle).WarningEpisodes.Single();
        Assert.IsTrue(open.IsOpen);
        Assert.AreEqual("Exterior light", open.Title);

        Assert.AreEqual(1, HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(1), ("exteriorLightWarning", 0))));
        var closed = HistoryFamilies.Read(store, Vehicle).WarningEpisodes.Single();
        Assert.IsFalse(closed.IsOpen);
        Assert.AreEqual(Origin.AddHours(1), closed.ClearedAt);
    }

    [TestMethod]
    public void ARepeatedClearClosesOneEpisodeOnlyOnce()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin, ("coolantWarning", 1)));
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddMinutes(5), ("coolantWarning", 1)));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Warning));

        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddMinutes(10), ("coolantWarning", 0)));
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddMinutes(15), ("coolantWarning", 0)));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.Warning));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(1, families.WarningEpisodes);
        var episode = families.WarningEpisodes[0];
        Assert.IsFalse(episode.IsOpen);
        Assert.AreEqual(Origin, episode.FirstSeen);
        Assert.AreEqual(Origin.AddMinutes(10), episode.ClearedAt);
        Assert.HasCount(1, families.Observations
            .Where(item => item.Family == HistoryObservationFamily.Warning));
        var observation = families.Observations.Single(item =>
            item.Family == HistoryObservationFamily.Warning);
        Assert.AreEqual("Clear", observation.Value);
        Assert.AreEqual(Origin.AddMinutes(10), observation.At);
        StringAssert.Contains(observation.Note, "Cleared");
    }

    [TestMethod]
    public void AMacWarningCodeAndAWindowsReportShareOneEpisode()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Warning, Origin,
            """{"warning":"washerFluid","firstSeen":"2026-02-01T08:00:00Z","clearedAt":null,"status":"open","isOpen":true,"active":true}""");

        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(1), ("washerFluidWarning", 1)));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Warning));

        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(2), ("washerFluidWarning", 0)));

        var families = HistoryFamilies.Read(store, Vehicle);
        Assert.HasCount(1, families.WarningEpisodes);
        var episode = families.WarningEpisodes[0];
        Assert.IsFalse(episode.IsOpen);
        Assert.AreEqual(Origin, episode.FirstSeen);
        Assert.AreEqual(Origin.AddHours(2), episode.ClearedAt);
    }

    [TestMethod]
    public void AReopenedWarningIsASecondEpisodeInsteadOfADuplicateRow()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin, ("oilWarning", 1)));
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(1), ("oilWarning", 0)));
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(2), ("oilWarning", 1)));
        HistoryFamilyRecorder.Record(store, Vehicle,
            Snapshot(Origin.AddHours(3), ("oilWarning", 0)));

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(2, families.WarningEpisodes);
        Assert.IsTrue(families.WarningEpisodes.All(episode => !episode.IsOpen));
        Assert.AreEqual(2, families.Observations.Count(item =>
            item.Family == HistoryObservationFamily.Warning));
    }

    [TestMethod]
    public void DuplicateOpenRowsAndAPrePeriodClearCollapseIntoOneTimelineEntry()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Warning, Origin,
            """{"code":"washerFluidWarning","message":"Washer fluid","isOpen":true,"reportedAt":"2026-02-01T08:00:00Z"}""");
        store.Append(Vehicle, HistoryKind.Warning, Origin.AddHours(1),
            """{"code":"washerFluidWarning","message":"Washer fluid","isOpen":true,"reportedAt":"2026-02-01T09:00:00Z"}""");
        store.Append(Vehicle, HistoryKind.Warning, Origin.AddDays(2),
            """{"code":"washerFluidWarning","message":"Washer fluid","isOpen":false,"openedAt":"2026-02-01T08:00:00Z","reportedAt":"2026-02-03T08:00:00Z","clearedAt":"2026-02-03T08:00:00Z"}""");

        var families = HistoryFamilies.Read(store, Vehicle);

        Assert.HasCount(1, families.WarningEpisodes);
        var episode = families.WarningEpisodes[0];
        Assert.IsFalse(episode.IsOpen);
        Assert.AreEqual(Origin, episode.FirstSeen);
        Assert.AreEqual(Origin.AddDays(2), episode.ClearedAt);
        var observation = families.Observations.Single(item =>
            item.Family == HistoryObservationFamily.Warning);
        Assert.AreEqual(Origin.AddDays(2), observation.At);
        StringAssert.Contains(observation.Note, "First seen");
        StringAssert.Contains(observation.Note, "Cleared");
    }
}
