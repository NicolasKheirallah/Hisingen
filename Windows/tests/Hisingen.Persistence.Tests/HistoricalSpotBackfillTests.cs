using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoricalSpotBackfillTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-history-spot-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public async Task HistoricalSlotsPriceACompletedHomeSessionAndTheRangeCoversIt()
    {
        var store = new VehicleHistoryStore(filePath);
        var session = AppendSession(store, Start, Start.AddHours(1), energy: 10);
        AppendSamples(store);
        var clock = Start.AddDays(1);
        var requested = new List<(DateTimeOffset From, DateTimeOffset To)>();
        var backfill = new HistoricalSpotBackfill(store, (from, to, _) =>
        {
            requested.Add((from, to));
            return Task.FromResult<IReadOnlyList<PlannerPriceSlot>>(
                [new PlannerPriceSlot(Start, Start.AddHours(1), 2.0)]);
        }, () => clock);

        var updated = await backfill.RunAsync(Vehicle, TimeSpan.FromDays(7));

        Assert.AreEqual(1, updated);
        Assert.AreEqual(1, requested.Count);
        Assert.IsTrue(requested[0].From <= Start);
        Assert.IsTrue(requested[0].To >= Start.AddHours(1));
        using var document = JsonDocument.Parse(store.Read(Vehicle, HistoryKind.ChargingSession)
            .Single(row => row.Id == session.RowId).Payload);
        Assert.AreEqual(20d, document.RootElement.GetProperty("spotEstimatedCost").GetDouble(), 0.001);
    }

    [TestMethod]
    public async Task TheHistoricalPassIsThrottledToOnceEverySixHours()
    {
        var store = new VehicleHistoryStore(filePath);
        AppendSession(store, Start, Start.AddHours(1), energy: 10);
        AppendSamples(store);
        var clock = Start.AddDays(1);
        var fetches = 0;
        var backfill = new HistoricalSpotBackfill(store, (_, _, _) =>
        {
            fetches++;
            return Task.FromResult<IReadOnlyList<PlannerPriceSlot>>(
            [
                new PlannerPriceSlot(Start, Start.AddHours(1), 2.0),
                new PlannerPriceSlot(Start.AddHours(3), Start.AddHours(4), 2.0)
            ]);
        }, () => clock);

        Assert.AreEqual(1, await backfill.RunAsync(Vehicle));
        Assert.AreEqual(0, await backfill.RunAsync(Vehicle));
        Assert.AreEqual(1, fetches);

        // A second session becomes eligible only after the retry interval.
        var second = Start.AddHours(3);
        AppendSession(store, second, second.AddHours(1), energy: 6, id: "second");
        for (var minutes = 0; minutes <= 60; minutes += 15)
        {
            store.Append(Vehicle, HistoryKind.ChargingSample, second.AddMinutes(minutes),
                JsonSerializer.Serialize(new { sessionId = "second", powerWatts = 5_000 }));
        }

        clock = clock.AddHours(7);
        Assert.AreEqual(1, await backfill.RunAsync(Vehicle));
        Assert.AreEqual(2, fetches);
    }

    private static (long RowId, string SessionId) AppendSession(
        VehicleHistoryStore store, DateTimeOffset started, DateTimeOffset ended, double energy,
        string id = "first")
    {
        var payload = JsonSerializer.Serialize(new
        {
            id,
            startedAt = started,
            endedAt = ended,
            energyKwh = energy,
            energyKwhKnown = true,
            place = "home"
        });
        return (store.Append(Vehicle, HistoryKind.ChargingSession, started, payload), id);
    }

    private void AppendSamples(VehicleHistoryStore store)
    {
        for (var minutes = 0; minutes <= 60; minutes += 15)
        {
            store.Append(Vehicle, HistoryKind.ChargingSample, Start.AddMinutes(minutes),
                JsonSerializer.Serialize(new { sessionId = "first", powerWatts = 7_000 }));
        }
    }
}
