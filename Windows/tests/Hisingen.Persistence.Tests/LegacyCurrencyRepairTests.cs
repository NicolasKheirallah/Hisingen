using System.Text.Json;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class LegacyCurrencyRepairTests
{
    private static readonly TripHistoryScope Scope = new("polestar", "account-1", "VIN1234");
    private static readonly DateTimeOffset January = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset March = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);
    private string folder = string.Empty;
    private VehicleHistoryStore store = null!;

    [TestInitialize]
    public void Initialize()
    {
        folder = Directory.CreateTempSubdirectory("hisingen-currency-").FullName;
        store = new VehicleHistoryStore(Path.Combine(folder, "history.sqlite3"));
        Append(January, """{"id":"a","storedCost":10.5,"currencySymbol":"kr"}""");
        Append(January, """{"id":"b","wallboxCost":4,"currencySymbol":"kr","currency":"NOK"}""");
        Append(January, """{"id":"c","storedCost":7}""");
        Append(March, """{"id":"d","storedCost":20,"currencySymbol":"Kr.","currency":"kr"}""");
        Append(March, """{"id":"e","storedCost":3,"currencySymbol":"SEK"}""");
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(folder, recursive: true);

    private void Append(DateTimeOffset at, string payload) =>
        store.Append(Scope, HistoryKind.ChargingSession, at, payload);

    private JsonElement Session(string id) => store.Read(Scope, HistoryKind.ChargingSession)
        .Select(record => JsonDocument.Parse(record.Payload).RootElement)
        .Single(root => root.GetProperty("id").GetString() == id);

    [TestMethod]
    public void PreviewGroupsKrByMonthAndCountsUnknownApart()
    {
        var preview = store.PreviewLegacyCurrency(Scope, TimeZoneInfo.Utc);

        CollectionAssert.AreEqual(
            new[] { new LegacyCurrencyPeriod("2026-03", 1, 20), new LegacyCurrencyPeriod("2026-01", 1, 10.5) },
            preview.Periods.ToArray());
        Assert.AreEqual(1, preview.UnknownSessions);
        Assert.IsFalse(preview.CanUndo);
    }

    [TestMethod]
    public void RepairChangesOnlyTheSelectedMonthAndUndoRestoresTheText()
    {
        Assert.AreEqual(1, store.RepairLegacyCurrency(Scope, ["2026-03"], "DKK", TimeZoneInfo.Utc));

        Assert.AreEqual("DKK", Session("d").GetProperty("currencySymbol").GetString());
        Assert.AreEqual("DKK", Session("d").GetProperty("currency").GetString());
        Assert.AreEqual(20, Session("d").GetProperty("storedCost").GetDouble());
        Assert.AreEqual("kr", Session("a").GetProperty("currencySymbol").GetString());
        Assert.IsTrue(store.PreviewLegacyCurrency(Scope, TimeZoneInfo.Utc).CanUndo);

        Assert.AreEqual(1, store.UndoLegacyCurrencyRepair(Scope));

        Assert.AreEqual("Kr.", Session("d").GetProperty("currencySymbol").GetString());
        Assert.AreEqual("kr", Session("d").GetProperty("currency").GetString());
        Assert.AreEqual(20, Session("d").GetProperty("storedCost").GetDouble());
        Assert.IsFalse(Session("d").TryGetProperty("currencyRepair", out _));
        Assert.AreEqual(0, store.UndoLegacyCurrencyRepair(Scope));
    }

    [TestMethod]
    public void UndoTakesTheLatestRepairFirst()
    {
        store.RepairLegacyCurrency(Scope, ["2026-03"], "DKK", TimeZoneInfo.Utc);
        store.RepairLegacyCurrency(Scope, ["2026-01"], "SEK", TimeZoneInfo.Utc);

        store.UndoLegacyCurrencyRepair(Scope);

        Assert.AreEqual("kr", Session("a").GetProperty("currencySymbol").GetString());
        Assert.AreEqual("DKK", Session("d").GetProperty("currencySymbol").GetString());
    }

    [TestMethod]
    public void ACurrencyMustBeOneThatKrCanMean()
    {
        Assert.ThrowsExactly<ArgumentException>(() => store.RepairLegacyCurrency(Scope, ["2026-01"], "EUR"));
        Assert.ThrowsExactly<ArgumentException>(() => store.RepairLegacyCurrency(Scope, ["2026-01"], ""));
    }
}
