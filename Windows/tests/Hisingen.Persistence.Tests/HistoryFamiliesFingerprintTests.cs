using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The store-side fingerprint behind the App's families cache: steady state is stable, an
/// append to a decoded kind moves it, a locations scrub moves it (epoch rotation at erase
/// start plus the per-kind write revision bumped by the scrub's payload rewrites), and an
/// erase start moves it through the pending erase. The core fingerprint covers only the
/// three shell core kinds, and in-place payload rewrites move both fingerprints even when
/// counts, ids and ticks stay put.
/// </summary>
[TestClass]
public sealed class HistoryFamiliesFingerprintTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-families-fingerprint-{Guid.NewGuid():N}.sqlite3");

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
    public void SteadyStateFingerprintIsStable()
    {
        var store = new VehicleHistoryStore(filePath);

        var first = store.ReadHistoryFamiliesFingerprint(Vehicle);
        var second = store.ReadHistoryFamiliesFingerprint(Vehicle);

        Assert.AreEqual(first, second);
        StringAssert.Contains(first, "epoch=");
        StringAssert.Contains(first, "pending=-");
    }

    [TestMethod]
    public void AppendToADecodedKindMovesTheFingerprint()
    {
        var store = new VehicleHistoryStore(filePath);
        var before = store.ReadHistoryFamiliesFingerprint(Vehicle);

        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");

        var afterAppend = store.ReadHistoryFamiliesFingerprint(Vehicle);
        Assert.AreNotEqual(before, afterAppend);
        Assert.AreEqual(afterAppend, store.ReadHistoryFamiliesFingerprint(Vehicle));
    }

    [TestMethod]
    public void AppendToAKindOutsideTheFamiliesDoesNotMoveTheFingerprint()
    {
        var store = new VehicleHistoryStore(filePath);
        var before = store.ReadHistoryFamiliesFingerprint(Vehicle);

        store.Append(Vehicle, HistoryKind.ChargingSession, Epoch, """{"id":"session-1"}""");

        Assert.AreEqual(before, store.ReadHistoryFamiliesFingerprint(Vehicle));
    }

    [TestMethod]
    public void LocationScrubMovesTheFingerprintViaEpochAndWriteRevision()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch,
            """{"fetchedAt":"2026-01-01T12:00:00.0000000+00:00","values":{"odometerKm":1000,"latitude":51.123456,"longitude":-0.654321},"missing":[],"persistLocation":true}""");
        var before = store.ReadHistoryFamiliesFingerprint(Vehicle);
        var countBefore = store.Count(Vehicle, HistoryKind.ConsumptionUnit);

        Assert.AreEqual(1, store.ScrubLocations(Vehicle));

        var afterScrub = store.ReadHistoryFamiliesFingerprint(Vehicle);
        Assert.AreNotEqual(before, afterScrub);
        // The scrub rewrites the payload in place and clears its pending row again, so the row
        // count is unchanged; the fingerprint moves through the epoch rotation at erase start
        // and the ConsumptionUnit write revision its payload rewrite bumps.
        Assert.AreEqual(countBefore, store.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.IsNull(store.GetPendingErase(Vehicle));
        Assert.IsFalse(store.Read(Vehicle, HistoryKind.ConsumptionUnit).Single().Payload
            .Contains("latitude", StringComparison.Ordinal));
    }

    [TestMethod]
    public void EraseStartMovesTheFingerprint()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");
        var before = store.ReadHistoryFamiliesFingerprint(Vehicle);

        store.BeginCoordinatedErase(Vehicle, HistoryEraseKind.Locations);

        Assert.IsNotNull(store.GetPendingErase(Vehicle));
        var afterStart = store.ReadHistoryFamiliesFingerprint(Vehicle);
        Assert.AreNotEqual(before, afterStart);
        StringAssert.Contains(afterStart, "pending=3:");
    }

    [TestMethod]
    public void CoreFingerprintMovesOnlyForCoreKinds()
    {
        var store = new VehicleHistoryStore(filePath);
        var steady = store.ReadCoreHistoryFingerprint(Vehicle);
        Assert.AreEqual(steady, store.ReadCoreHistoryFingerprint(Vehicle));

        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");
        Assert.AreEqual(steady, store.ReadCoreHistoryFingerprint(Vehicle));

        store.Append(Vehicle, HistoryKind.ChargingSample, Epoch,
            """{"sessionId":"session-1","batteryPercent":50,"powerWatts":11000}""");
        var afterSample = store.ReadCoreHistoryFingerprint(Vehicle);
        Assert.AreNotEqual(steady, afterSample);

        store.Append(Vehicle, HistoryKind.ChargingSession, Epoch,
            """{"id":"session-1","startedAt":"2026-01-01T12:00:00.0000000+00:00"}""");
        var afterSession = store.ReadCoreHistoryFingerprint(Vehicle);
        Assert.AreNotEqual(afterSample, afterSession);

        store.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch.AddMinutes(5),
            """{"fetchedAt":"2026-01-01T12:05:00.0000000+00:00","values":{"odometerKm":1000}}""");
        Assert.AreNotEqual(afterSession, store.ReadCoreHistoryFingerprint(Vehicle));
    }

    [TestMethod]
    public void InPlacePayloadRewritesMoveBothFingerprints()
    {
        var store = new VehicleHistoryStore(filePath);
        var fuelId = store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5,"station":"Old"}""");
        var sessionId = store.Append(Vehicle, HistoryKind.ChargingSession, Epoch,
            """{"id":"session-1","startedAt":"2026-01-01T12:00:00.0000000+00:00","energyKwhKnown":false}""");
        var familiesBefore = store.ReadHistoryFamiliesFingerprint(Vehicle);
        var coreBefore = store.ReadCoreHistoryFingerprint(Vehicle);

        // Same count, id and recorded ticks: only the DB-side write revision moves.
        Assert.IsTrue(store.UpdatePayload(Vehicle, fuelId,
            """{"date":"2026-01-01T12:00:00Z","liters":11,"pricePerLiter":1.5,"station":"New"}"""));
        Assert.AreNotEqual(familiesBefore, store.ReadHistoryFamiliesFingerprint(Vehicle));

        var familiesAfterFuel = store.ReadHistoryFamiliesFingerprint(Vehicle);
        Assert.IsTrue(store.UpdateChargingSessionMetadata(Vehicle, "session-1",
            new ChargingSessionMetadata(LocationName: "Yard")));
        Assert.IsTrue(sessionId > 0);
        Assert.AreNotEqual(coreBefore, store.ReadCoreHistoryFingerprint(Vehicle));
        // A charging-session rewrite is outside the families kinds, so by itself it does not
        // move the families fingerprint.
        Assert.AreEqual(familiesAfterFuel, store.ReadHistoryFamiliesFingerprint(Vehicle));
    }

    [TestMethod]
    public void DeletingAnOlderRowMovesTheFingerprint()
    {
        var store = new VehicleHistoryStore(filePath);
        var firstId = store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");
        store.Append(Vehicle, HistoryKind.Fuel, Epoch.AddDays(1),
            """{"date":"2026-01-02T12:00:00Z","liters":12,"pricePerLiter":1.5}""");
        var before = store.ReadHistoryFamiliesFingerprint(Vehicle);

        // Deleting the older row leaves the maximum id where it was; the write revision moves.
        Assert.IsTrue(store.DeleteFuelFill(Vehicle, firstId));

        Assert.AreNotEqual(before, store.ReadHistoryFamiliesFingerprint(Vehicle));
    }

    [TestMethod]
    public void ReopeningTheSameFileKeepsTheFingerprintAndTheRevisionTriggers()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");
        var before = store.ReadHistoryFamiliesFingerprint(Vehicle);

        var reopened = new VehicleHistoryStore(filePath);
        Assert.AreEqual(before, reopened.ReadHistoryFamiliesFingerprint(Vehicle));

        reopened.Append(Vehicle, HistoryKind.Fuel, Epoch.AddDays(1),
            """{"date":"2026-01-02T12:00:00Z","liters":12,"pricePerLiter":1.5}""");
        Assert.AreNotEqual(before, reopened.ReadHistoryFamiliesFingerprint(Vehicle));
        Assert.AreNotEqual(before, store.ReadHistoryFamiliesFingerprint(Vehicle));
    }
}
