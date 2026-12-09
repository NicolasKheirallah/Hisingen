using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryTripMetadataStoreTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-trip-metadata-{Guid.NewGuid():N}.sqlite3");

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
    public void PurposesAndRestoresSurviveAReopen()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryTripMetadataStore.SetPurpose(store, Vehicle, "trip-a", "Commute", Origin);
        HistoryTripMetadataStore.SetHidden(store, Vehicle, "trip-a", true, Origin.AddMinutes(1));
        HistoryTripMetadataStore.SetPurpose(store, Vehicle, "trip-b", "Errand", Origin.AddMinutes(2));
        HistoryTripMetadataStore.SetHidden(store, Vehicle, "trip-a", false, Origin.AddMinutes(3));

        var reopened = HistoryTripMetadataStore.Read(new VehicleHistoryStore(filePath), Vehicle);
        Assert.IsFalse(reopened.HiddenTripIds.Contains("trip-a"));
        Assert.AreEqual("Commute", reopened.Purposes["trip-a"]);
        Assert.AreEqual("Errand", reopened.Purposes["trip-b"]);
        Assert.HasCount(2, reopened.Purposes);
    }

    [TestMethod]
    public void ANullPurposeClearsTheNewestChoice()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryTripMetadataStore.SetPurpose(store, Vehicle, "trip-a", "Business", Origin);
        HistoryTripMetadataStore.SetPurpose(store, Vehicle, "trip-a", null, Origin.AddMinutes(1));

        var metadata = HistoryTripMetadataStore.Read(store, Vehicle);
        Assert.IsFalse(metadata.Purposes.ContainsKey("trip-a"));
    }

    [TestMethod]
    public void AnOlderRestoreWrittenUnderThePurposeKindStillRestoresTheTrip()
    {
        var store = new VehicleHistoryStore(filePath);
        HistoryTripMetadataStore.SetHidden(store, Vehicle, "trip-a", true, Origin);
        store.Append(Vehicle, HistoryKind.TripPurpose, Origin.AddMinutes(1),
            """{"id":"trip-a","hidden":false}""");

        var metadata = HistoryTripMetadataStore.Read(store, Vehicle);
        Assert.IsFalse(metadata.HiddenTripIds.Contains("trip-a"));
        Assert.IsFalse(metadata.Purposes.ContainsKey("trip-a"));
    }

    [TestMethod]
    public void ScopesStayIsolatedAndInvalidPayloadsAreSkipped()
    {
        var store = new VehicleHistoryStore(filePath);
        var other = new TripHistoryScope("example", "account-2", Vehicle.Vin);
        HistoryTripMetadataStore.SetHidden(store, Vehicle, "trip-a", true, Origin);
        store.Append(other, HistoryKind.HiddenTrip, Origin, """{"id":"trip-a"}""");
        store.Append(Vehicle, HistoryKind.HiddenTrip, Origin.AddMinutes(1), """{"missing":"id"}""");

        var metadata = HistoryTripMetadataStore.Read(store, Vehicle);
        Assert.HasCount(1, metadata.HiddenTripIds);
        Assert.IsTrue(metadata.HiddenTripIds.Contains("trip-a"));
        Assert.HasCount(1, HistoryTripMetadataStore.Read(store, other).HiddenTripIds);
    }
}
