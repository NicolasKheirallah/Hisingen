using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandAuditTests
{
    private static readonly DateTimeOffset Issued = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("polestar", "account-1", "VIN-1");
    private string path = null!;

    [TestInitialize]
    public void SetUp() =>
        path = Path.Combine(Path.GetTempPath(), $"hisingen-command-audit-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(path);
        File.Delete(path + "-shm");
        File.Delete(path + "-wal");
    }

    [TestMethod]
    public void ReadAllReturnsEveryReceiptNewestFirstAndHonoursTheWindow()
    {
        var store = new CommandReceiptStore(path, () => Issued.AddHours(1));
        store.Save(Vehicle, "older", CommandCase.Lock, Issued.AddMinutes(-2));
        store.Save(Vehicle, new CommandReceiptRecord(
            "newer", CommandCase.StartClimate, Issued,
            CommandReceiptStatus.Confirmed, ObservedAt: Issued.AddSeconds(20),
            ProviderStage: ProviderCommandStage.Completed));

        var all = store.ReadAll(Vehicle);

        Assert.AreEqual(2, all.Count);
        Assert.AreEqual("newer", all[0].ReceiptId);
        Assert.AreEqual("older", all[1].ReceiptId);
        Assert.AreEqual(1, store.ReadAll(Vehicle, since: Issued.AddMinutes(-1)).Count);
        Assert.AreEqual(1, store.ReadAll(Vehicle, until: Issued.AddMinutes(-1)).Count);
    }
}
