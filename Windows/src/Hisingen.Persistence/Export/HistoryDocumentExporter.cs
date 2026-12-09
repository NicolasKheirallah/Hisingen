using System.Globalization;
using System.IO.Compression;
using System.Text;
using Hisingen.Domain;

namespace Hisingen.Persistence.Export;

/// <summary>
/// Turns one <see cref="HistoryDataset"/> into a self-contained spreadsheet or PDF. Both are
/// deliberately small writers rather than a new package dependency: the Log export only needs
/// tabular cells and paginated text, and every value stays exactly as the caller supplied it.
/// </summary>
public static class HistoryDocumentExporter
{
    public static byte[] Xlsx(HistoryDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Write(archive, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Write(archive, "xl/workbook.xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                          xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="History" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Write(archive, "xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);

            var sheet = new StringBuilder();
            sheet.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
            sheet.Append("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            var rowNumber = 1;
            AppendRow(sheet, rowNumber++, [dataset.Title]);
            AppendRow(sheet, rowNumber++, dataset.Columns);
            foreach (var row in dataset.Rows)
            {
                AppendRow(sheet, rowNumber++, row);
            }

            sheet.Append("</sheetData></worksheet>");
            Write(archive, "xl/worksheets/sheet1.xml", sheet.ToString());
        }

        return buffer.ToArray();
    }

    public static byte[] Pdf(HistoryDataset dataset, DateTimeOffset? generatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var lines = new List<string>
        {
            dataset.Title,
            (generatedAt ?? DateTimeOffset.UtcNow).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        };
        if (dataset.Columns.Count > 0)
        {
            lines.Add(string.Join(" | ", dataset.Columns));
            lines.Add(new string('-', Math.Min(110, 20 + dataset.Columns.Sum(column => column.Length))));
        }

        foreach (var row in dataset.Rows)
        {
            var values = new List<string>(dataset.Columns.Count);
            for (var index = 0; index < dataset.Columns.Count; index++)
            {
                values.Add(index < row.Count ? row[index] : string.Empty);
            }

            lines.AddRange(Wrap(string.Join(" | ", values), 105));
        }

        return WritePdf(lines);
    }

    private static void AppendRow(StringBuilder sheet, int rowNumber, IReadOnlyList<string> values)
    {
        sheet.Append("<row r=\"").Append(rowNumber).Append("\">");
        for (var index = 0; index < values.Count; index++)
        {
            sheet.Append("<c r=\"").Append(ColumnName(index)).Append(rowNumber)
                .Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                .Append(Xml(values[index])).Append("</t></is></c>");
        }

        sheet.Append("</row>");
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        for (var value = index + 1; value > 0; value = (value - 1) / 26)
        {
            name = (char)('A' + (value - 1) % 26) + name;
        }

        return name;
    }

    private static string Xml(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    private static void Write(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static IReadOnlyList<string> Wrap(string text, int width)
    {
        if (text.Length <= width)
        {
            return [text];
        }

        var lines = new List<string>();
        var remaining = text;
        while (remaining.Length > width)
        {
            var cut = remaining.LastIndexOf(' ', width);
            if (cut <= 0)
            {
                cut = width;
            }

            lines.Add(remaining[..cut].TrimEnd());
            remaining = remaining[cut..].TrimStart();
        }

        if (remaining.Length > 0)
        {
            lines.Add(remaining);
        }

        return lines;
    }

    private static byte[] WritePdf(IReadOnlyList<string> lines)
    {
        const int linesPerPage = 58;
        const int left = 40;
        const int top = 802;
        const int lineHeight = 12;
        var pages = new List<List<PdfTextLine>>();
        for (var start = 0; start < Math.Max(1, lines.Count); start += linesPerPage)
        {
            var page = new List<PdfTextLine>(linesPerPage);
            var count = Math.Min(linesPerPage, lines.Count - start);
            for (var index = 0; index < count; index++)
            {
                page.Add(new PdfTextLine(lines[start + index], left, top - index * lineHeight, 9));
            }

            pages.Add(page);
        }

        return PdfTextDocument.Write(pages);
    }
}
