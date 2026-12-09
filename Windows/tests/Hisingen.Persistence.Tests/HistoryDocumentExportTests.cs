using System.IO.Compression;
using System.Text;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryDocumentExportTests
{
    private static readonly HistoryDataset Dataset = new(
        "Charging sessions",
        ["Started", "Energy", "Cost"],
        [
            ["2026-05-01T08:00:00Z", "12.5", "21.40"],
            ["2026-05-02T08:00:00Z", "8", "12.00"]
        ]);

    [TestMethod]
    public void XlsxIsAZipWithTheExpectedWorkbookAndCells()
    {
        var bytes = HistoryDocumentExporter.Xlsx(Dataset);

        Assert.IsTrue(bytes.Length > 4);
        CollectionAssert.AreEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }, bytes.Take(4).ToArray());
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.IsNotNull(archive.GetEntry("xl/workbook.xml"));
        var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!;
        using var reader = new StreamReader(sheet.Open(), Encoding.UTF8);
        var xml = reader.ReadToEnd();
        StringAssert.Contains(xml, "Charging sessions");
        StringAssert.Contains(xml, "12.5");
        StringAssert.Contains(xml, "r=\"C3\"");
    }

    [TestMethod]
    public void PdfHasAPageTreeAndTheDatasetText()
    {
        var bytes = HistoryDocumentExporter.Pdf(Dataset,
            new DateTimeOffset(2026, 5, 3, 9, 0, 0, TimeSpan.Zero));
        var text = Encoding.Latin1.GetString(bytes);

        StringAssert.StartsWith(text, "%PDF-1.4");
        StringAssert.Contains(text, "/Type /Catalog");
        StringAssert.Contains(text, "/Type /Pages");
        StringAssert.Contains(text, "Charging sessions");
        StringAssert.Contains(text, "2026-05-01T08:00:00Z");
        StringAssert.Contains(text, "%%EOF");
    }
}
