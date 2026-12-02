using Hisingen.Persistence.Export;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class RecentTripExportTests
{
    [TestMethod]
    public void ExportsOnlySelectedVehicleAndNeverIncludesPreciseLocation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-recent-export-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new TripHistoryStore(path);
            var first = new TripHistoryScope("polestar", "one", "YSMTEST0000000001");
            var other = new TripHistoryScope("polestar", "two", "YSMTEST0000000002");
            var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            foreach (var scope in new[] { first, other })
            {
                var refresh = store.BeginRefresh(scope);
                Assert.IsNotNull(refresh);
                Assert.IsTrue(store.Record(refresh, new TripSample(now, OdometerKm: 100, Latitude: 57.12345, Longitude: 11.98765)));
                Assert.IsTrue(store.Record(refresh, new TripSample(now.AddMinutes(5), OdometerKm: 110, Latitude: 57.12346, Longitude: 11.98766)));
            }

            var result = RecentTripExport.Create(store, first, HistoryExportFormat.Json);
            Assert.IsNotNull(result);
            StringAssert.Contains(result, "0001");
            Assert.IsFalse(result.Contains("0002", StringComparison.Ordinal));
            Assert.IsFalse(result.Contains("YSMTEST0000000001", StringComparison.Ordinal));
            Assert.IsFalse(result.Contains("57.12345", StringComparison.Ordinal));
            Assert.IsFalse(result.Contains("11.98765", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }
    }

    [TestMethod]
    public void EmptyVehicleProducesNoExport()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-recent-export-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new TripHistoryStore(path);
            Assert.IsNull(RecentTripExport.Create(store, new TripHistoryScope("p", "a", "vin"), HistoryExportFormat.Csv));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }
    }
}
