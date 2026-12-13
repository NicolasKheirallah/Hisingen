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
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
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
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);

            Write(archive, "xl/styles.xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <numFmts count="1"><numFmt numFmtId="164" formatCode="yyyy-mm-dd hh:mm"/></numFmts>
                  <fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>
                  <fills count="2">
                    <fill><patternFill patternType="none"/></fill>
                    <fill><patternFill patternType="gray125"/></fill>
                  </fills>
                  <borders count="1"><border/></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="2">
                    <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                    <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                  </cellXfs>
                  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                </styleSheet>
                """);

            // The sheet is written straight into its zip entry so the whole uncompressed
            // worksheet XML is never held as a StringBuilder plus a second ToString() copy
            // while the compressed archive buffer also exists. The entry stream deflates as
            // the writer flushes it in chunks.
            var sheetEntry = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
            using (var writer = new StreamWriter(sheetEntry.Open(), new UTF8Encoding(false)))
            {
                writer.Write("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
                writer.Write("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
                var rowNumber = 1;
                AppendRow(writer, rowNumber++, [dataset.Title]);
                AppendRow(writer, rowNumber++, dataset.Columns);
                foreach (var row in dataset.Rows)
                {
                    AppendRow(writer, rowNumber++, row);
                }

                writer.Write("</sheetData></worksheet>");
            }
        }

        // buffer.ToArray() is the returned array itself, not a gratuitous copy: this API
        // returns byte[], so the result must be an exact-length array. MemoryStream.GetBuffer()
        // would hand back the internal capacity buffer, whose length includes trailing bytes
        // past the archive end that callers would read as garbage, so it is not safe here.
        return buffer.ToArray();
    }

    public static byte[] Pdf(HistoryDataset dataset, DateTimeOffset? generatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        // Lines are paged as they are rendered instead of first collecting every line of the
        // document in one list and then copying the references into pages. The page size, line
        // positions and ordering are exactly the ones WritePdf used to apply to that list.
        const int linesPerPage = 58;
        const int left = 40;
        const int top = 802;
        const int lineHeight = 12;
        var pages = new List<List<PdfTextLine>>();
        var page = new List<PdfTextLine>(linesPerPage);
        pages.Add(page);
        void AddLine(string text)
        {
            if (page.Count == linesPerPage)
            {
                page = new List<PdfTextLine>(linesPerPage);
                pages.Add(page);
            }

            page.Add(new PdfTextLine(text, left, top - page.Count * lineHeight, 9));
        }

        AddLine(dataset.Title);
        AddLine((generatedAt ?? DateTimeOffset.UtcNow).ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (dataset.Columns.Count > 0)
        {
            AddLine(string.Join(" | ", dataset.Columns));
            AddLine(new string('-', Math.Min(110, 20 + dataset.Columns.Sum(column => column.Length))));
        }

        var joined = new StringBuilder();
        foreach (var row in dataset.Rows)
        {
            joined.Clear();
            for (var index = 0; index < dataset.Columns.Count; index++)
            {
                if (index > 0)
                {
                    joined.Append(" | ");
                }

                joined.Append(index < row.Count ? row[index] : string.Empty);
            }

            foreach (var line in Wrap(joined.ToString(), 105))
            {
                AddLine(line);
            }
        }

        return PdfTextDocument.Write(pages);
    }

    private static void AppendRow(TextWriter sheet, int rowNumber, IReadOnlyList<string> values)
    {
        sheet.Write("<row r=\"");
        sheet.Write(rowNumber.ToString(CultureInfo.InvariantCulture));
        sheet.Write("\">");
        for (var index = 0; index < values.Count; index++)
        {
            AppendCell(sheet, ColumnName(index) + rowNumber, values[index]);
        }

        sheet.Write("</row>");
    }

    /// <summary>
    /// Writes a cell with its real type. ISO-8601 instants become Excel date serials with a date
    /// style, invariant numeric strings become numbers, and everything else stays an inline string.
    /// </summary>
    private static void AppendCell(TextWriter sheet, string reference, string value)
    {
        if (TryInstant(value, out var instant))
        {
            var serial = (instant.UtcDateTime - new DateTime(1899, 12, 30, 0, 0, 0, DateTimeKind.Utc))
                .TotalDays;
            sheet.Write("<c r=\"");
            sheet.Write(reference);
            sheet.Write("\" s=\"1\"><v>");
            sheet.Write(serial.ToString("0.##########", CultureInfo.InvariantCulture));
            sheet.Write("</v></c>");
            return;
        }

        if (TryNumber(value, out var number))
        {
            sheet.Write("<c r=\"");
            sheet.Write(reference);
            sheet.Write("\"><v>");
            sheet.Write(number.ToString("R", CultureInfo.InvariantCulture));
            sheet.Write("</v></c>");
            return;
        }

        sheet.Write("<c r=\"");
        sheet.Write(reference);
        sheet.Write("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">");
        sheet.Write(Xml(value));
        sheet.Write("</t></is></c>");
    }

    private static bool TryInstant(string value, out DateTimeOffset instant)
    {
        instant = default;
        if (value.Length < 10 || !value.Contains('T', StringComparison.Ordinal))
        {
            return false;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out instant);
    }

    private static bool TryNumber(string value, out double number)
    {
        number = 0;
        if (value.Length == 0 || value.Length > 24)
        {
            return false;
        }

        // Preserve leading-zero identifiers such as "0042"; they are labels, not measurements.
        if (value.Length > 1 && value[0] == '0' && char.IsDigit(value[1]))
        {
            return false;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number);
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
}
