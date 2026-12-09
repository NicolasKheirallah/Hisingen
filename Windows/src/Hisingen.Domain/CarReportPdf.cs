using System.Globalization;
using System.Text;

namespace Hisingen.Domain;

/// <summary>
/// Writes the plain vehicle report as a minimal, self-contained PDF: one text font, no images,
/// no external resources. Long lines wrap, form feeds and control characters are dropped, and a
/// character outside the built-in font's range becomes a question mark rather than a broken glyph.
/// </summary>
public static class CarReportPdf
{
    private const int PageWidth = 595;
    private const int PageHeight = 842;
    private const int Margin = 54;
    private const int BodySize = 10;
    private const int TitleSize = 16;
    private const int Leading = 13;
    private const int WrapColumns = 88;

    public static string SuggestedFileName(string? model, DateTimeOffset generatedAt)
    {
        var trimmed = model?.Trim() ?? string.Empty;
        var safe = new StringBuilder();
        foreach (var character in trimmed)
        {
            safe.Append(char.IsLetterOrDigit(character) || character is ' ' or '-' or '_'
                ? character
                : '_');
        }

        var stem = safe.ToString().Trim(' ', '_');
        if (stem.Length == 0)
        {
            stem = "vehicle";
        }

        if (stem.Length > 48)
        {
            stem = stem[..48].TrimEnd(' ', '_');
        }

        return $"hisingen-{stem}-report-{generatedAt.ToLocalTime():yyyy-MM-dd}.pdf";
    }

    public static byte[] FromText(string title, string text, DateTimeOffset generatedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(text);

        var pages = Paginate(title, text, generatedAt);
        var objects = new List<string> { string.Empty, string.Empty, string.Empty, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };

        // 1 Catalog, 2 Pages, 3 Font; each page is a pair (page object, content stream).
        var pageIds = new List<int>();
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var lines = pages[pageIndex];
            var pageId = objects.Count + 1;
            var contentId = pageId + 1;
            pageIds.Add(pageId);
            var stream = ContentStream(lines, pageIndex == 0);
            objects.Add(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth} {PageHeight}] " +
                $"/Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}\nendstream");
        }

        objects[0] = "<< /Type /Catalog /Pages 2 0 R >>";
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(id => $"{id} 0 R"))}] /Count {pageIds.Count} >>";

        using var output = new MemoryStream();
        void Write(string value) => output.Write(Encoding.ASCII.GetBytes(value));
        Write("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");

        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(output.Position);
            Write($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = output.Position;
        Write($"xref\n0 {objects.Count + 1}\n");
        Write("0000000000 65535 f \n");
        for (var index = 1; index < offsets.Count; index++)
        {
            Write(offsets[index].ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
        }

        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    private static List<List<string>> Paginate(string title, string text, DateTimeOffset generatedAt)
    {
        var pages = new List<List<string>>();
        var lines = new List<string>
        {
            title,
            "Generated " + generatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            string.Empty
        };
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal)
                     .Replace('\r', '\n')
                     .Split('\n'))
        {
            lines.AddRange(Wrap(Printable(raw)));
        }

        var capacity = (PageHeight - 2 * Margin) / Leading;
        for (var index = 0; index < lines.Count; index += capacity)
        {
            var page = lines.Skip(index).Take(capacity).ToList();
            if (pages.Count == 0)
            {
                page.Insert(0, string.Empty);
            }

            pages.Add(page);
        }

        if (pages.Count == 0)
        {
            pages.Add([string.Empty]);
        }

        return pages;
    }

    private static IEnumerable<string> Wrap(string line)
    {
        if (line.Length == 0)
        {
            yield return string.Empty;
            yield break;
        }

        var remaining = line;
        while (remaining.Length > WrapColumns)
        {
            var split = remaining.LastIndexOf(' ', WrapColumns);
            if (split <= 0)
            {
                split = WrapColumns;
            }

            yield return remaining[..split].TrimEnd();
            remaining = remaining[split..].TrimStart();
        }

        yield return remaining;
    }

    private static string ContentStream(IReadOnlyList<string> lines, bool firstPage)
    {
        var builder = new StringBuilder("BT\n");
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (firstPage && index == 0)
            {
                builder.Append($"/F1 {TitleSize} Tf\n{Margin} {PageHeight - Margin} Td\n{TitleSize + 8} TL\n");
            }
            else if ((firstPage && index == 3) || (!firstPage && index == 0))
            {
                builder.Append($"/F1 {BodySize} Tf\n");
                if (firstPage)
                {
                    builder.Append($"{Leading} TL\n");
                }
                else
                {
                    builder.Append($"{Margin} {PageHeight - Margin} Td\n{Leading} TL\n");
                }
            }

            if (line.Length == 0)
            {
                builder.Append("T*\n");
            }
            else
            {
                builder.Append('(').Append(EscapePdf(line)).Append(") Tj\nT*\n");
            }
        }

        builder.Append("ET\n");
        return builder.ToString();
    }

    private static string Printable(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(character switch
            {
                '\t' => "    ",
                >= ' ' and <= '~' => character.ToString(),
                _ => "?"
            });
        }

        return builder.ToString();
    }

    private static string EscapePdf(string text) => text
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("(", "\\(", StringComparison.Ordinal)
        .Replace(")", "\\)", StringComparison.Ordinal);
}
