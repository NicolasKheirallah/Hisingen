using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Receipt rows store enum names, so a numeric command_case such as "18" is an unknown
/// case and its row is skipped. <see cref="Enum.TryParse{T}"/> would have accepted "18" as
/// the underlying <see cref="CommandCase.StopChargingOverride"/> value; exact ordinal name
/// matching must not.
/// </summary>
[TestClass]
public sealed class CommandReceiptNumericCaseTests
{
    private static readonly DateTimeOffset Issued = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("polestar", "account-1", "VIN-1");
    private string path = null!;

    [TestInitialize]
    public void SetUp() =>
        path = Path.Combine(Path.GetTempPath(), $"hisingen-command-numeric-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(path);
        File.Delete(path + "-shm");
        File.Delete(path + "-wal");
    }

    [TestMethod]
    public void ANumericCommandCaseRowIsSkippedNotParsedAsItsUnderlyingValue()
    {
        var store = new CommandReceiptStore(path, () => Issued.AddSeconds(10));
        store.Save(Vehicle, "known", CommandCase.Lock, Issued);
        store.Save(Vehicle, "numeric", CommandCase.StopChargingOverride, Issued);

        // Simulate a row whose stored case is the numeric underlying value, "18".
        Assert.AreEqual(18, (int)CommandCase.StopChargingOverride);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE command_receipts SET command_case = '18' WHERE receipt_id = 'numeric'";
            Assert.AreEqual(1, command.ExecuteNonQuery());
        }

        var all = store.ReadAll(Vehicle);
        Assert.AreEqual(1, all.Count);
        Assert.AreEqual("known", all[0].ReceiptId);
        Assert.AreEqual(CommandCase.Lock, all[0].Command);

        Assert.AreEqual(1, store.ReadPending(Vehicle).Count);
        Assert.IsNull(store.Read(Vehicle, "numeric"));
        Assert.IsFalse(store.CanUndo("numeric", Issued.AddSeconds(10)));
        Assert.IsTrue(store.CanUndo("known", Issued.AddSeconds(10)));
    }
}
