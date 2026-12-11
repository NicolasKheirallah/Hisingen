using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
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

    [TestMethod]
    public void ARowWithACommandCaseFromANewerBuildIsSkippedNotFatal()
    {
        var store = new CommandReceiptStore(path, () => Issued.AddSeconds(10));
        store.Save(Vehicle, "known", CommandCase.Lock, Issued);
        store.Save(Vehicle, "future", CommandCase.StartClimate, Issued.AddSeconds(5));

        // Simulate a row written by a newer build whose case this build lacks.
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE command_receipts SET command_case = 'CommandFromANewerBuild' WHERE receipt_id = 'future'";
            Assert.AreEqual(1, command.ExecuteNonQuery());
        }

        var all = store.ReadAll(Vehicle);
        Assert.AreEqual(1, all.Count);
        Assert.AreEqual("known", all[0].ReceiptId);
        Assert.AreEqual(CommandCase.Lock, all[0].Command);

        Assert.AreEqual(1, store.ReadPending(Vehicle).Count);
        Assert.AreEqual(1, store.ReadForNow(Vehicle).Count);
        Assert.IsNull(store.Read(Vehicle, "future"));
        Assert.IsFalse(store.CanUndo("future", Issued.AddSeconds(10)));
        Assert.IsTrue(store.CanUndo("known", Issued.AddSeconds(10)));
    }

    [TestMethod]
    public void ARowWithANumericCommandCaseAliasIsSkippedNotParsed()
    {
        var store = new CommandReceiptStore(path, () => Issued.AddSeconds(10));
        store.Save(Vehicle, "known", CommandCase.Lock, Issued);
        store.Save(Vehicle, "numeric", CommandCase.Lock, Issued.AddSeconds(5));

        // Lock is underlying value 4: Enum.TryParse would accept "4" as Lock, but the store
        // writes names, so a numeric alias is an unknown case at both read sites.
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE command_receipts SET command_case = '4' WHERE receipt_id = 'numeric'";
            Assert.AreEqual(1, command.ExecuteNonQuery());
        }

        var all = store.ReadAll(Vehicle);
        Assert.AreEqual(1, all.Count);
        Assert.AreEqual("known", all[0].ReceiptId);
        Assert.IsNull(store.Read(Vehicle, "numeric"));
        Assert.IsFalse(store.CanUndo("numeric", Issued.AddSeconds(10)));
        Assert.IsTrue(store.CanUndo("known", Issued.AddSeconds(10)));
    }
}
