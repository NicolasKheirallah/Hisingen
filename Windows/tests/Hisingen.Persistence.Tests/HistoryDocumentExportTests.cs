using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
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

    [TestMethod]
    public void PdfKeepsUnicodeValuesAndEmbedsAToUnicodeMap()
    {
        var dataset = new HistoryDataset(
            "Laddning ÅÄÖ",
            ["Start", "Kostnad", "Temperatur", "Anteckning"],
            [
                ["Malmö 2026-05-01", "€ 12,50", "21 °C", "ÅÄÖ é"],
                ["東京", "日本語", "中文", "テスト"]
            ]);
        var bytes = HistoryDocumentExporter.Pdf(dataset,
            new DateTimeOffset(2026, 5, 3, 9, 0, 0, TimeSpan.Zero));
        var text = Encoding.Latin1.GetString(bytes);

        StringAssert.Contains(text, "/Subtype /Type0");
        StringAssert.Contains(text, "/Encoding /Identity-H");
        StringAssert.Contains(text, "/Subtype /CIDFontType2");
        StringAssert.Contains(text, "/FontFile2");
        StringAssert.Contains(text, "/ToUnicode");
        StringAssert.Contains(text, "<00C5>");
        StringAssert.Contains(text, "<20AC>");
        StringAssert.Contains(text, "<65E5>");

        var extracted = ExtractUnicodeText(text);
        StringAssert.Contains(extracted, "Laddning ÅÄÖ");
        StringAssert.Contains(extracted, "Malmö");
        StringAssert.Contains(extracted, "€ 12,50");
        StringAssert.Contains(extracted, "21 °C");
        StringAssert.Contains(extracted, "ÅÄÖ é");
        StringAssert.Contains(extracted, "東京");
        StringAssert.Contains(extracted, "日本語");
        StringAssert.Contains(extracted, "中文");
        StringAssert.Contains(extracted, "テスト");
        Assert.IsFalse(extracted.Contains('?'), extracted);
    }

    [TestMethod]
    public void PdfPaginatesLongUnicodeDatasets()
    {
        var rows = Enumerable.Range(0, 130)
            .Select(index => (IReadOnlyList<string>)new[]
            {
                $"Rad {index} ÅÄÖ Łódź", "日本語", "€ 25 °C"
            })
            .ToArray();
        var dataset = new HistoryDataset("Sessions", ["Text", "CJK", "Values"], rows);
        var bytes = HistoryDocumentExporter.Pdf(dataset,
            new DateTimeOffset(2026, 5, 3, 9, 0, 0, TimeSpan.Zero));
        var text = Encoding.Latin1.GetString(bytes);

        var pageCount = text.Split("/Type /Page ").Length - 1;
        Assert.IsTrue(pageCount > 1, "Expected a multi-page PDF.");
        var extracted = ExtractUnicodeText(text);
        StringAssert.Contains(extracted, "Rad 0 ÅÄÖ Łódź");
        StringAssert.Contains(extracted, "Rad 129 ÅÄÖ Łódź");
        StringAssert.Contains(extracted, "日本語");
        StringAssert.Contains(extracted, "€ 25 °C");
        Assert.IsFalse(extracted.Contains('?'), extracted);
    }

    private static string ExtractUnicodeText(string pdf)
    {
        var objects = new Dictionary<int, string>();
        foreach (Match match in Regex.Matches(pdf, "(?s)(\\d+) 0 obj\\n(.*?)\\nendobj"))
        {
            objects[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] =
                match.Groups[2].Value;
        }

        var cmaps = new Dictionary<int, Dictionary<string, string>>();
        foreach (var (objectId, body) in objects)
        {
            if (!body.Contains("/Subtype /Type0", StringComparison.Ordinal))
            {
                continue;
            }

            var toUnicode = Regex.Match(body, "/ToUnicode (\\d+) 0 R");
            if (toUnicode.Success &&
                objects.TryGetValue(
                    int.Parse(toUnicode.Groups[1].Value, CultureInfo.InvariantCulture),
                    out var target))
            {
                cmaps[objectId] = ParseCmap(target);
            }
        }

        var extracted = new StringBuilder();
        foreach (var (_, body) in objects)
        {
            if (!body.Contains("/Type /Page ", StringComparison.Ordinal))
            {
                continue;
            }

            var resources = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var fontBlock = Regex.Match(body, "/Font << (.*?) >>");
            if (fontBlock.Success)
            {
                foreach (Match font in Regex.Matches(fontBlock.Groups[1].Value, "/(F\\d+) (\\d+) 0 R"))
                {
                    if (cmaps.TryGetValue(
                            int.Parse(font.Groups[2].Value, CultureInfo.InvariantCulture),
                            out var cmap))
                    {
                        resources[font.Groups[1].Value] = cmap;
                    }
                }
            }

            var contents = Regex.Match(body, "/Contents (\\d+) 0 R");
            if (!contents.Success ||
                !objects.TryGetValue(
                    int.Parse(contents.Groups[1].Value, CultureInfo.InvariantCulture),
                    out var contentObject))
            {
                continue;
            }

            var stream = Regex.Match(contentObject, "(?s)stream\\n(.*?)\\nendstream");
            if (!stream.Success)
            {
                continue;
            }

            Dictionary<string, string>? current = null;
            foreach (Match token in Regex.Matches(
                         stream.Groups[1].Value,
                         "/(?<font>F\\d+) [\\d.]+ Tf|<(?<hex>[0-9A-Fa-f]+)> Tj"))
            {
                if (token.Groups["font"].Success)
                {
                    resources.TryGetValue(token.Groups["font"].Value, out current);
                    continue;
                }

                if (current is null)
                {
                    continue;
                }

                var hex = token.Groups["hex"].Value;
                for (var index = 0; index + 4 <= hex.Length; index += 4)
                {
                    if (current.TryGetValue(hex.Substring(index, 4), out var value))
                    {
                        extracted.Append(value);
                    }
                }
            }
        }

        return extracted.ToString();
    }

    private static Dictionary<string, string> ParseCmap(string body)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match section in Regex.Matches(
                     body, "beginbfchar(.*?)endbfchar", RegexOptions.Singleline))
        {
            foreach (Match pair in Regex.Matches(
                         section.Groups[1].Value, "<([0-9A-Fa-f]{4})>\\s*<([0-9A-Fa-f]+)>"))
            {
                map[pair.Groups[1].Value] = Encoding.BigEndianUnicode.GetString(
                    Convert.FromHexString(pair.Groups[2].Value));
            }
        }

        return map;
    }
}
