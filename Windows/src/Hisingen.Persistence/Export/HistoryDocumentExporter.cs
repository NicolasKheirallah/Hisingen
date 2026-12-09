using System.Globalization;
using System.IO.Compression;
using System.Text;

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
        var pages = new List<string[]>();
        for (var start = 0; start < Math.Max(1, lines.Count); start += linesPerPage)
        {
            pages.Add(lines.Skip(start).Take(linesPerPage).ToArray());
        }

        var objects = new List<string>();
        var pageCount = pages.Count;
        var fontObject = 3 + pageCount * 2;
        var kids = string.Join(' ', Enumerable.Range(0, pageCount)
            .Select(index => (3 + index * 2).ToString(CultureInfo.InvariantCulture) + " 0 R"));
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>");
        foreach (var page in pages)
        {
            var pageObject = objects.Count + 1;
            var contentObject = pageObject + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] "
                + $"/Resources << /Font << /F1 {fontObject} 0 R >> >> /Contents {contentObject} 0 R >>");
            var content = new StringBuilder("BT /F1 9 Tf 12 TL 40 802 Td\n");
            foreach (var line in page)
            {
                content.Append('(').Append(PdfText(line)).Append(") Tj T*\n");
            }

            content.Append("ET");
            var stream = content.ToString();
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}\nendstream");
        }

        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");

        using var buffer = new MemoryStream();
        using var writer = new StreamWriter(buffer, Encoding.ASCII, leaveOpen: true) { NewLine = "\n" };
        writer.Write("%PDF-1.4\n");
        writer.Flush();
        var offsets = new List<long>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(buffer.Position);
            writer.Write($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
            writer.Flush();
        }

        var xref = buffer.Position;
        writer.Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            writer.Write(offset.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
        }

        writer.Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        writer.Flush();
        return buffer.ToArray();
    }

    private static string PdfText(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            var code = character <= 0xFF ? (byte)character : (byte)'?';
            if (code is (byte)'(' or (byte)')' or (byte)'\\')
            {
                text.Append('\\').Append((char)code);
            }
            else if (code < 32)
            {
                text.Append(' ');
            }
            else if (code > 126)
            {
                text.Append('\\').Append(Convert.ToString(code, 8).PadLeft(3, '0'));
            }
            else
            {
                text.Append((char)code);
            }
        }

        return text.ToString();
    }
}
