using Hisingen.Persistence.Export;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryDatasetFileExportTests
{
    private static readonly TripHistoryScope Scope = new("polestar", "account-1", "VIN1234");
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);
    private string folder = string.Empty;
    private VehicleHistoryStore store = null!;

    [TestInitialize]
    public void Initialize()
    {
        folder = Directory.CreateTempSubdirectory("hisingen-export-").FullName;
        store = new VehicleHistoryStore(Path.Combine(folder, "history.sqlite3"));
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(folder, recursive: true);

    private void Append(int count, string filler = "x")
    {
        for (var index = 0; index < count; index++)
        {
            // Repeated timestamps make the id half of the page key matter.
            store.Append(Scope, HistoryKind.Activity, Start.AddMinutes(index / 3),
                $$"""{"sequence":{{index}},"note":"{{filler}}","latitude":57.7,"vin":"VIN1234"}""");
        }
    }

    private int Export(string path, CancellationToken token = default, Action<int>? rowRead = null) =>
        HistoryDatasetFileExport.Write(store, Scope, HistoryKind.Activity, "Activity", "Recorded At", "Record ID",
            new HistoryExportRequest(HistoryExportScope.FullHistory, null, false, HistoryExportFormat.Csv),
            path, token, pageSize: 100, rowRead);

    [TestMethod]
    public void RowsAddedWhileExportingAreNotIncludedAndNoneAreRepeated()
    {
        Append(1_050);
        var path = Path.Combine(folder, "out.csv");

        var written = Export(path, rowRead: index =>
        {
            if (index % 100 == 0)
            {
                store.Append(Scope, HistoryKind.Activity, Start.AddMinutes(index / 3), """{"added":true}""");
                store.Append(Scope, HistoryKind.Activity, Start.AddDays(1), """{"added":true}""");
            }
        });

        var lines = File.ReadAllLines(path);
        Assert.AreEqual(1_050, written);
        Assert.AreEqual(1_051, lines.Length);
        Assert.AreEqual(1_050, lines.Skip(1).Select(line => line.Split(',')[1]).Distinct().Count());
        Assert.AreEqual("Recorded At,Record ID,note,sequence", lines[0]);
        Assert.IsFalse(File.ReadAllText(path).Contains("VIN1234", StringComparison.Ordinal));
    }

    [TestMethod]
    public void CancellingKeepsTheExistingFileAndLeavesNoPartialFile()
    {
        Append(500);
        var path = Path.Combine(folder, "out.csv");
        File.WriteAllText(path, "previous");
        using var cancellation = new CancellationTokenSource();

        Assert.ThrowsExactly<OperationCanceledException>(() => Export(path, cancellation.Token, index =>
        {
            if (index == 250)
            {
                cancellation.Cancel();
            }
        }));

        Assert.AreEqual("previous", File.ReadAllText(path));
        Assert.AreEqual(0, Directory.GetFiles(folder, "*.partial").Length);
    }

    [TestMethod]
    public void NothingStoredWritesNoFile()
    {
        var path = Path.Combine(folder, "out.csv");

        Assert.AreEqual(0, Export(path));
        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod]
    [DoNotParallelize]
    public void MemoryStaysBoundedOnALargeHistory()
    {
        const int rows = 20_000;
        // About 80 MB as managed strings, well above the limit asserted below.
        Append(rows, string.Concat(Enumerable.Repeat("note ", 400)));
        var path = Path.Combine(folder, "out.csv");
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        long peakGrowth = 0;

        var written = Export(path, rowRead: index =>
        {
            if (index % 2_000 == 0)
            {
                peakGrowth = Math.Max(peakGrowth, GC.GetTotalMemory(forceFullCollection: true) - baseline);
            }
        });

        Assert.AreEqual(rows, written);
        Assert.IsTrue(new FileInfo(path).Length > 40_000_000);
        Assert.IsTrue(peakGrowth < 25_000_000, $"Heap grew by {peakGrowth} bytes.");
    }
}
