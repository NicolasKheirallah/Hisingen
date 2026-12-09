using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The Local Data panel reports figures that must agree with the stores, and its compact/checkpoint
/// actions must leave every row readable. These tests use real SQLite files and no live services.
/// </summary>
[TestClass]
public sealed class LocalDataStatisticsTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "STATS-VIN");
    private readonly List<string> paths = [];

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var path in paths)
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }

        paths.Clear();
    }

    [TestMethod]
    public void HistoryStatisticsMatchStoredRowsAndMaintenanceKeepsThemReadable()
    {
        var path = NewPath("history");
        var store = new VehicleHistoryStore(path);
        store.Append(Vehicle, HistoryKind.Health, Now, """{"battery":90}""");
        store.Append(Vehicle, HistoryKind.Health, Now.AddMinutes(1), """{"battery":89}""");
        store.Append(Vehicle, HistoryKind.Warning, Now.AddMinutes(2), """{"title":"door"}""");

        var before = store.GetStatistics();
        Assert.AreEqual(3L, before.TotalRows);
        Assert.AreEqual(2L, before.RowCounts["Health"]);
        Assert.AreEqual(1L, before.RowCounts["Warning"]);
        Assert.IsTrue(before.FileBytes > 0, "the statistics must name a real file size");
        Assert.IsTrue(before.PageSize > 0, "SQLite page size must be read from the file");
        Assert.IsTrue(before.PageCount > 0);
        Assert.AreEqual(3L, store.Count(Vehicle));

        store.Checkpoint();
        store.Vacuum();

        var after = store.GetStatistics();
        Assert.AreEqual(3L, after.TotalRows);
        Assert.AreEqual(3L, store.Count(Vehicle));
        Assert.IsTrue(after.FileBytes > 0);
    }

    [TestMethod]
    public void TripStatisticsMatchSamplesAndVacuumsWithoutLosingTrips()
    {
        var path = NewPath("trips");
        var store = new TripHistoryStore(path);
        Assert.IsTrue(store.Record(store.BeginRefresh(Vehicle)!,
            new TripSample(Now, OdometerKm: 1_000)));
        Assert.IsTrue(store.Record(store.BeginRefresh(Vehicle)!,
            new TripSample(Now.AddMinutes(5), OdometerKm: 1_012)));

        var before = store.GetStatistics();
        Assert.AreEqual(2L, before.RowCounts["samples"]);
        Assert.AreEqual(1L, before.RowCounts["scopes"]);
        Assert.IsTrue(before.FileBytes > 0);

        store.Checkpoint();
        store.Vacuum();

        Assert.AreEqual(2L, store.GetStatistics().RowCounts["samples"]);
        Assert.AreEqual(12d, store.ReadTrips(Vehicle).Single().DistanceKm);
    }

    private string NewPath(string kind)
    {
        var path = Path.Combine(
            Path.GetTempPath(), $"hisingen-{kind}-stats-test-{Guid.NewGuid():N}.sqlite3");
        paths.Add(path);
        return path;
    }
}
