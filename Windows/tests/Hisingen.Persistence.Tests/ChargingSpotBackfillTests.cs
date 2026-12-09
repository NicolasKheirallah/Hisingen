using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ChargingSpotBackfillTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-spot-test-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void A_covered_home_session_is_priced_by_its_samples_and_price_slots()
    {
        var store = new VehicleHistoryStore(filePath);
        var session = Append(store, Start, Start.AddHours(1), energy: 10);
        AppendSamples(store, session.SessionId);

        var updated = store.BackfillSpotCosts(Vehicle,
        [
            new PlannerPriceSlot(Start, Start.AddMinutes(30), 1.0),
            new PlannerPriceSlot(Start.AddMinutes(30), Start.AddHours(1), 3.0)
        ]);

        Assert.AreEqual(1, updated,
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        using var document = JsonDocument.Parse(store.Read(Vehicle, HistoryKind.ChargingSession)
            .Single(row => row.Id == session.RowId).Payload);
        // 3.5 kWh at 1.0 + 3.5 kWh at 3.0 = 14 for 7 integrated kWh, scaled to the
        // authoritative 10 kWh.
        Assert.AreEqual(20, document.RootElement.GetProperty("spotEstimatedCost").GetDouble(), 0.001);
    }

    [TestMethod]
    public void A_series_that_does_not_cover_the_whole_session_leaves_it_pending()
    {
        var store = new VehicleHistoryStore(filePath);
        var session = Append(store, Start, Start.AddHours(1), energy: 10);
        AppendSamples(store, session.SessionId);

        Assert.AreEqual(0, store.BackfillSpotCosts(Vehicle,
            [new PlannerPriceSlot(Start, Start.AddMinutes(30), 1.0)]));

        using var document = JsonDocument.Parse(store.Read(Vehicle, HistoryKind.ChargingSession)
            .Single(row => row.Id == session.RowId).Payload);
        Assert.IsTrue(!document.RootElement.TryGetProperty("spotEstimatedCost", out var priced)
            || priced.ValueKind == JsonValueKind.Null,
            "A partial series cannot invent the missing half of the session.");
    }

    [TestMethod]
    public void Manual_public_and_already_priced_sessions_are_never_rewritten()
    {
        var store = new VehicleHistoryStore(filePath);
        var rows = new[]
        {
            Append(store, Start, Start.AddHours(1), energy: 10, manual: true),
            Append(store, Start, Start.AddHours(1), energy: 10, place: "public"),
            Append(store, Start, Start.AddHours(1), energy: 10, spot: 9.0)
        };
        foreach (var session in rows)
        {
            AppendSample(store, session.SessionId, Start, 7_000);
            AppendSample(store, session.SessionId, Start.AddHours(1), 7_000);
        }

        Assert.AreEqual(0, store.BackfillSpotCosts(Vehicle,
            [new PlannerPriceSlot(Start, Start.AddHours(1), 2.0)]));
    }

    [TestMethod]
    public void Repeating_the_backfill_does_not_write_twice()
    {
        var store = new VehicleHistoryStore(filePath);
        var session = Append(store, Start, Start.AddHours(1), energy: 10);
        AppendSamples(store, session.SessionId);
        PlannerPriceSlot[] prices = [new(Start, Start.AddHours(1), 2.0)];

        Assert.AreEqual(1, store.BackfillSpotCosts(Vehicle, prices));
        Assert.AreEqual(0, store.BackfillSpotCosts(Vehicle, prices));
    }

    private static (long RowId, string SessionId) Append(
        VehicleHistoryStore store, DateTimeOffset started, DateTimeOffset ended, double energy,
        bool manual = false, string place = "home", double? spot = null)
    {
        var id = Guid.NewGuid().ToString("N");
        var payload = JsonSerializer.Serialize(new
        {
            id,
            startedAt = started,
            endedAt = ended,
            energyKwh = energy,
            energyKwhKnown = true,
            place,
            costManuallyEdited = manual,
            spotEstimatedCost = spot
        });
        return (store.Append(Vehicle, HistoryKind.ChargingSession, started, payload), id);
    }

    private static void AppendSamples(VehicleHistoryStore store, string sessionId)
    {
        for (var minutes = 0; minutes <= 60; minutes += 15)
        {
            AppendSample(store, sessionId, Start.AddMinutes(minutes), 7_000);
        }
    }

    private static void AppendSample(
        VehicleHistoryStore store, string sessionId, DateTimeOffset at, double watts) =>
        store.Append(Vehicle, HistoryKind.ChargingSample, at,
            JsonSerializer.Serialize(new { sessionId, powerWatts = watts }));
}
