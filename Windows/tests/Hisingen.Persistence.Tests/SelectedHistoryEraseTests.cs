using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SelectedHistoryEraseTests
{
    [TestMethod]
    public void RefusesAnotherVehicleAndErasesOnlyTheConfirmedScope()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hisingen-selected-erase-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var history = new VehicleHistoryStore(Path.Combine(folder, "history.sqlite3"));
            var trips = new TripHistoryStore(Path.Combine(folder, "trips.sqlite3"));
            var first = new TripHistoryScope("p", "a", "VIN1");
            var second = new TripHistoryScope("p", "b", "VIN2");
            history.Append(first, HistoryKind.Warning, DateTimeOffset.UtcNow, "{}");
            history.Append(second, HistoryKind.Warning, DateTimeOffset.UtcNow, "{}");
            var invalidations = new List<TripHistoryScope>();

            Assert.IsFalse(SelectedHistoryErase.TryErase(second, first, history, trips, invalidations.Add));
            Assert.AreEqual(1, history.Read(first, HistoryKind.Warning).Count);
            Assert.AreEqual(0, invalidations.Count);

            Assert.IsTrue(SelectedHistoryErase.TryErase(first, first, history, trips, invalidations.Add));
            Assert.AreEqual(0, history.Read(first, HistoryKind.Warning).Count);
            Assert.AreEqual(1, history.Read(second, HistoryKind.Warning).Count);
            CollectionAssert.AreEqual(new[] { first }, invalidations);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
