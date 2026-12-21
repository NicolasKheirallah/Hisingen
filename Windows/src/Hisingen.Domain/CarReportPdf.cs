using System.Globalization;
using System.Text;

namespace Hisingen.Domain;

/// <summary>
/// Writes a plain vehicle report as a self-contained PDF. ASCII lines keep the built-in
/// Helvetica font; lines with other characters embed a subset of a system TrueType font and a
/// ToUnicode map so the text stays selectable and non-ASCII letters, currency signs and CJK
/// characters survive instead of becoming question marks.
/// </summary>
public static class CarReportPdf
{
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

        // A VIN joined to the model by a separator is still a VIN. Scan left to right for a
        // 17-character run that carries the letter/digit mix of a VIN, remove that run, and leave
        // the surrounding model words separated by one space. Ordinary concatenated model names
        // have too few digits to match.
        var text = safe.ToString();
        for (var index = 0; index + 17 <= text.Length;)
        {
            if (LooksLikeVin(text.Substring(index, 17)))
            {
                var left = index > 0 ? text[index - 1] : ' ';
                var right = index + 17 < text.Length ? text[index + 17] : ' ';
                text = text.Remove(index, 17);
                if (char.IsLetterOrDigit(left) && char.IsLetterOrDigit(right))
                {
                    text = text.Insert(index, " ");
                }

                text = System.Text.RegularExpressions.Regex.Replace(
                    text, "[ _-]{2,}", " ").Trim(' ', '_', '-');
                index = 0;
            }
            else
            {
                index++;
            }
        }

        var words = text
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !LooksLikeVin(word.Trim('_')))
            .ToArray();
        var stem = string.Join(' ', words).Trim(' ', '_');
        if (stem.Length == 0 || LooksLikeVin(stem.Trim('_').Replace(" ", string.Empty, StringComparison.Ordinal)))
        {
            stem = "vehicle";
        }

        var runes = stem.EnumerateRunes().ToArray();
        if (runes.Length > 48)
        {
            stem = string.Concat(runes.Take(48).Select(rune => rune.ToString()))
                .TrimEnd(' ', '_');
        }

        return $"hisingen-{stem}-report-{generatedAt.ToLocalTime():yyyy-MM-dd}.pdf";
    }

    public static byte[] FromText(string title, string text, DateTimeOffset generatedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(text);

        return PdfTextDocument.Write(Paginate(title, text, generatedAt));
    }

    private static List<List<PdfTextLine>> Paginate(string title, string text, DateTimeOffset generatedAt)
    {
        var body = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal)
                     .Replace('\r', '\n')
                     .Split('\n'))
        {
            body.AddRange(Wrap(Printable(raw)));
        }

        var pages = new List<List<PdfTextLine>>();
        var index = 0;
        do
        {
            var page = new List<PdfTextLine>();
            double y;
            if (pages.Count == 0)
            {
                page.Add(new PdfTextLine(title, Margin, PdfTextDocument.PageHeight - Margin, TitleSize));
                page.Add(new PdfTextLine(
                    "Generated " + generatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                    Margin, PdfTextDocument.PageHeight - Margin - 24, BodySize));
                y = PdfTextDocument.PageHeight - Margin - 48;
            }
            else
            {
                y = PdfTextDocument.PageHeight - Margin;
            }

            var capacity = Math.Max(1, (int)Math.Floor((y - Margin) / Leading) + 1);
            for (var line = 0; line < capacity && index < body.Count; line++, index++)
            {
                page.Add(new PdfTextLine(body[index], Margin, y, BodySize));
                y -= Leading;
            }

            pages.Add(page);
        }
        while (index < body.Count);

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

    private static string Printable(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\t')
            {
                builder.Append("    ");
            }
            else if (Rune.IsControl(rune))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    private static bool LooksLikeVin(string value)
    {
        if (value.Length != 17)
        {
            return false;
        }

        var digits = 0;
        var letters = 0;
        foreach (var character in value)
        {
            var upper = char.ToUpperInvariant(character);
            if (!char.IsAsciiLetterOrDigit(upper) || upper is 'I' or 'O' or 'Q')
            {
                return false;
            }

            if (char.IsAsciiDigit(upper))
            {
                digits++;
            }
            else
            {
                letters++;
            }
        }

        // A real VIN carries both letters and digits. A concatenated model/trim name such as
        // "RenaultMeganeETech" or "TeslaCybertruckAWD" does not.
        return digits >= 5 && letters >= 5;
    }
}

/// <summary>One line of text at an absolute position, measured from the bottom-left corner.</summary>
public sealed record PdfTextLine(string Text, double X, double Y, double FontSize);

/// <summary>
/// Minimal positioned-text PDF writer. It keeps the standard Helvetica font for ASCII and embeds
/// a subset of a system TrueType font (with Identity-H CIDs, glyph widths and a ToUnicode CMap)
/// for any line that contains other characters.
/// </summary>
public static class PdfTextDocument
{
    public const int PageWidth = 595;
    public const int PageHeight = 842;
    private const int MaxCid = 0xFFFF;

    private static readonly (string File, int Face)[] FontCandidates =
    [
        ("segoeui.ttf", 0),
        ("arial.ttf", 0),
        ("calibri.ttf", 0),
        ("msyh.ttc", 0),
        ("simsun.ttc", 0),
        ("YuGothR.ttc", 0),
        ("msgothic.ttc", 0),
        ("malgun.ttf", 0),
        ("msjh.ttc", 0),
        ("SansSerifCollection.ttf", 0)
    ];

    public static byte[] Write(IReadOnlyList<IReadOnlyList<PdfTextLine>> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            pages = [Array.Empty<PdfTextLine>()];
        }

        var parsedFonts = new Dictionary<string, ParsedFont?>(StringComparer.OrdinalIgnoreCase);
        var embeddedByKey = new Dictionary<string, EmbeddedFont>(StringComparer.OrdinalIgnoreCase);
        var embedded = new List<EmbeddedFont>();
        var preparedPages = new List<List<PreparedLine>>(pages.Count);
        foreach (var page in pages)
        {
            var preparedPage = new List<PreparedLine>(page.Count);
            foreach (var line in page)
            {
                var text = Clean(line.Text);
                EmbeddedFont? font = null;
                if (text.Length > 0 && !IsAscii(text))
                {
                    font = ResolveFont(text, parsedFonts, embeddedByKey, embedded);
                }

                preparedPage.Add(new PreparedLine(line.X, line.Y, line.FontSize, text, font));
            }

            preparedPages.Add(preparedPage);
        }

        var nextObject = 3 + preparedPages.Count * 2;
        var helveticaObject = nextObject++;
        var fontObjects = new Dictionary<EmbeddedFont, FontObjectIds>();
        foreach (var font in embedded)
        {
            fontObjects[font] = new FontObjectIds(
                nextObject, nextObject + 1, nextObject + 2,
                nextObject + 3, nextObject + 4, nextObject + 5);
            nextObject += 6;
        }

        var objects = new List<byte[]>(nextObject - 1)
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>")
        };

        var kids = string.Join(' ', Enumerable.Range(0, preparedPages.Count)
            .Select(index => $"{3 + index * 2} 0 R"));
        objects.Add(Ascii($"<< /Type /Pages /Kids [{kids}] /Count {preparedPages.Count} >>"));

        for (var pageIndex = 0; pageIndex < preparedPages.Count; pageIndex++)
        {
            var pageId = 3 + pageIndex * 2;
            var contentId = pageId + 1;
            var resources = new StringBuilder($"/F1 {helveticaObject} 0 R");
            foreach (var font in embedded)
            {
                resources.Append(" /").Append(font.ResourceName)
                    .Append(' ').Append(fontObjects[font].Type0).Append(" 0 R");
            }

            objects.Add(Ascii(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth} {PageHeight}] " +
                $"/Resources << /Font << {resources} >> >> /Contents {contentId} 0 R >>"));
            objects.Add(Stream(Ascii(ContentStream(preparedPages[pageIndex]))));
        }

        objects.Add(Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        foreach (var font in embedded)
        {
            objects.AddRange(font.BuildObjects(fontObjects[font]));
        }

        using var output = new MemoryStream();
        output.Write(Encoding.Latin1.GetBytes("%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n"));
        var offsets = new List<long>(objects.Count);
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{index + 1} 0 obj\n"));
            output.Write(objects[index]);
            output.Write(Ascii("\nendobj\n"));
        }

        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            output.Write(Ascii(offset.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n"));
        }

        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    private static EmbeddedFont? ResolveFont(
        string text,
        Dictionary<string, ParsedFont?> parsedFonts,
        Dictionary<string, EmbeddedFont> embeddedByKey,
        List<EmbeddedFont> embedded)
    {
        var codepoints = text.EnumerateRunes().Select(rune => rune.Value).Distinct().ToArray();
        ParsedFont? best = null;
        var bestMissing = int.MaxValue;
        var fontsDirectory = OperatingSystem.IsMacOS()
            ? "/System/Library/Fonts/Supplemental"
            : Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrEmpty(fontsDirectory))
        {
            return null;
        }
        (string File, int Face)[] candidates = OperatingSystem.IsMacOS()
            ? [("Arial.ttf", 0), ("Arial Unicode.ttf", 0)]
            : FontCandidates;
        foreach (var (file, face) in candidates)
        {
            var key = file + "#" + face.ToString(CultureInfo.InvariantCulture);
            if (!parsedFonts.TryGetValue(key, out var parsed))
            {
                parsed = ParsedFont.TryLoad(Path.Combine(fontsDirectory, file), face);
                parsedFonts[key] = parsed;
            }

            if (parsed is null)
            {
                continue;
            }

            var missing = codepoints.Count(codepoint => !parsed.Covers(codepoint));
            if (missing == 0)
            {
                best = parsed;
                break;
            }

            if (missing < bestMissing)
            {
                best = parsed;
                bestMissing = missing;
            }
        }

        if (best is null)
        {
            return null;
        }

        if (!embeddedByKey.TryGetValue(best.Key, out var embeddedFont))
        {
            embeddedFont = new EmbeddedFont(best, "F" + (embedded.Count + 2).ToString(CultureInfo.InvariantCulture));
            embeddedByKey[best.Key] = embeddedFont;
            embedded.Add(embeddedFont);
        }

        return embeddedFont;
    }

    private static string ContentStream(IReadOnlyList<PreparedLine> lines)
    {
        var builder = new StringBuilder("BT\n");
        foreach (var line in lines)
        {
            if (line.Text.Length == 0)
            {
                continue;
            }

            var resource = line.Font?.ResourceName ?? "F1";
            builder.Append('/').Append(resource).Append(' ')
                .Append(Number(line.FontSize)).Append(" Tf\n");
            builder.Append("1 0 0 1 ").Append(Number(line.X)).Append(' ')
                .Append(Number(line.Y)).Append(" Tm\n");
            if (line.Font is null)
            {
                builder.Append('(').Append(Escape(IsAscii(line.Text)
                    ? line.Text
                    : FallbackText(line.Text))).Append(") Tj\n");
            }
            else
            {
                builder.Append('<').Append(line.Font.Encode(line.Text)).Append("> Tj\n");
            }
        }

        builder.Append("ET\n");
        return builder.ToString();
    }

    private static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\t')
            {
                builder.Append("    ");
            }
            else if (Rune.IsControl(rune))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    private static bool IsAscii(string text)
    {
        foreach (var character in text)
        {
            if (character is < ' ' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    private static string FallbackText(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            builder.Append(rune.Value <= 0xFF ? (char)rune.Value : '?');
        }

        return builder.ToString();
    }

    private static string Escape(string text) => text
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("(", "\\(", StringComparison.Ordinal)
        .Replace(")", "\\)", StringComparison.Ordinal);

    private static string Number(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);

    private static byte[] Stream(byte[] data, string extra = "")
    {
        var header = Ascii($"<< /Length {data.Length}{extra} >>\nstream\n");
        var footer = Ascii("\nendstream");
        var result = new byte[header.Length + data.Length + footer.Length];
        header.CopyTo(result, 0);
        data.CopyTo(result, header.Length);
        footer.CopyTo(result, header.Length + data.Length);
        return result;
    }

    private sealed record PreparedLine(double X, double Y, double FontSize, string Text, EmbeddedFont? Font);

    private sealed record FontObjectIds(
        int Type0, int CidFont, int Descriptor, int FontFile, int ToUnicode, int CidToGid);

    private sealed class EmbeddedFont(ParsedFont source, string resourceName)
    {
        private readonly Dictionary<int, int> _cidByCodepoint = [];
        private readonly List<int> _glyphByCid = [0];
        private readonly List<int> _codepointByCid = [0];

        public ParsedFont Source { get; } = source;
        public string ResourceName { get; } = resourceName;

        public string Encode(string text)
        {
            var builder = new StringBuilder(text.Length * 4);
            foreach (var rune in text.EnumerateRunes())
            {
                builder.Append(Cid(rune.Value).ToString("X4", CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }

        public IEnumerable<byte[]> BuildObjects(FontObjectIds ids)
        {
            var subset = Source.BuildSubset(_glyphByCid);
            var descriptor = $"<< /Type /FontDescriptor /FontName /{ResourceName} " +
                "/Flags 4 " +
                $"/FontBBox [{Source.ScaledBBoxXMin} {Source.ScaledBBoxYMin} " +
                $"{Source.ScaledBBoxXMax} {Source.ScaledBBoxYMax}] " +
                "/ItalicAngle 0 " +
                $"/Ascent {Source.ScaledAscent} /Descent {Source.ScaledDescent} " +
                $"/CapHeight {Source.ScaledCapHeight} /StemV 80 " +
                $"/FontFile2 {ids.FontFile} 0 R >>";
            var cidFont = $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{ResourceName} " +
                "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/FontDescriptor {ids.Descriptor} 0 R /DW 1000 /W [{Widths()}] " +
                $"/CIDToGIDMap {ids.CidToGid} 0 R >>";
            var type0 = $"<< /Type /Font /Subtype /Type0 /BaseFont /{ResourceName} " +
                $"/Encoding /Identity-H /DescendantFonts [{ids.CidFont} 0 R] " +
                $"/ToUnicode {ids.ToUnicode} 0 R >>";

            yield return Ascii(type0);
            yield return Ascii(cidFont);
            yield return Ascii(descriptor);
            yield return Stream(subset, $" /Length1 {subset.Length}");
            yield return Stream(ToUnicode());
            yield return Stream(CidToGid());
        }

        private int Cid(int codepoint)
        {
            if (_cidByCodepoint.TryGetValue(codepoint, out var existing))
            {
                return existing;
            }

            var cid = _codepointByCid.Count;
            if (cid > MaxCid)
            {
                return 0;
            }

            _cidByCodepoint[codepoint] = cid;
            _codepointByCid.Add(codepoint);
            _glyphByCid.Add(Source.GlyphId(codepoint));
            return cid;
        }

        private string Widths()
        {
            var widths = new List<string>(_glyphByCid.Count);
            for (var cid = 1; cid < _glyphByCid.Count; cid++)
            {
                widths.Add(cid.ToString(CultureInfo.InvariantCulture) +
                    " [" + Source.ScaledWidth(_glyphByCid[cid]) + "]");
            }

            return string.Join(' ', widths);
        }

        private byte[] CidToGid()
        {
            var map = new byte[_glyphByCid.Count * 2];
            for (var cid = 0; cid < _glyphByCid.Count; cid++)
            {
                var gid = Math.Clamp(_glyphByCid[cid], 0, 0xFFFF);
                map[cid * 2] = (byte)(gid >> 8);
                map[cid * 2 + 1] = (byte)gid;
            }

            return map;
        }

        private byte[] ToUnicode()
        {
            var builder = new StringBuilder();
            builder.Append("/CIDInit /ProcSet findresource begin\n")
                .Append("12 dict begin\nbegincmap\n")
                .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n")
                .Append("/CMapName /").Append(ResourceName).Append("-UTF16 def\n")
                .Append("/CMapType 2 def\n")
                .Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

            var pairs = new List<string>(Math.Max(0, _codepointByCid.Count - 1));
            for (var cid = 1; cid < _codepointByCid.Count; cid++)
            {
                var utf16 = Encoding.BigEndianUnicode.GetBytes(
                    char.ConvertFromUtf32(_codepointByCid[cid]));
                pairs.Add($"<{cid:X4}> <{ToHex(utf16)}>");
            }

            for (var start = 0; start < pairs.Count; start += 100)
            {
                var count = Math.Min(100, pairs.Count - start);
                builder.Append(count).Append(" beginbfchar\n");
                for (var index = 0; index < count; index++)
                {
                    builder.Append(pairs[start + index]).Append('\n');
                }

                builder.Append("endbfchar\n");
            }

            builder.Append("endcmap\n")
                .Append("CMapName currentdict /CMap defineresource pop\n")
                .Append("end\nend\n");
            return Ascii(builder.ToString());
        }

        private static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (var value in bytes)
            {
                builder.Append(value.ToString("X2", CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }
    }

    private sealed class ParsedFont
    {
        private readonly byte[] _data;
        private readonly Dictionary<uint, (int Offset, int Length)> _tables;
        private readonly Dictionary<int, int> _cmap;
        private readonly int _sfntOffset;
        private readonly int _numberOfHMetrics;
        private readonly int _hmtxOffset;
        private readonly int _hheaAscent;
        private readonly int _hheaDescent;
        private readonly int _capHeight;

        private ParsedFont(
            string key,
            byte[] data,
            int sfntOffset,
            Dictionary<uint, (int Offset, int Length)> tables,
            Dictionary<int, int> cmap,
            int unitsPerEm,
            int numberOfGlyphs,
            int numberOfHMetrics,
            int hmtxOffset,
            int locaFormat,
            int bboxXMin,
            int bboxYMin,
            int bboxXMax,
            int bboxYMax,
            int hheaAscent,
            int hheaDescent,
            int capHeight)
        {
            Key = key;
            _data = data;
            _sfntOffset = sfntOffset;
            _tables = tables;
            _cmap = cmap;
            UnitsPerEm = unitsPerEm;
            NumberOfGlyphs = numberOfGlyphs;
            _numberOfHMetrics = numberOfHMetrics;
            _hmtxOffset = hmtxOffset;
            LocaFormat = locaFormat;
            BBoxXMin = bboxXMin;
            BBoxYMin = bboxYMin;
            BBoxXMax = bboxXMax;
            BBoxYMax = bboxYMax;
            _hheaAscent = hheaAscent;
            _hheaDescent = hheaDescent;
            _capHeight = capHeight;
        }

        public string Key { get; }
        public int UnitsPerEm { get; }
        public int NumberOfGlyphs { get; }
        public int LocaFormat { get; }
        public int BBoxXMin { get; }
        public int BBoxYMin { get; }
        public int BBoxXMax { get; }
        public int BBoxYMax { get; }
        public int ScaledBBoxXMin => Scale(BBoxXMin);
        public int ScaledBBoxYMin => Scale(BBoxYMin);
        public int ScaledBBoxXMax => Scale(BBoxXMax);
        public int ScaledBBoxYMax => Scale(BBoxYMax);
        public int ScaledAscent => Scale(_hheaAscent);
        public int ScaledDescent => -Math.Abs(Scale(_hheaDescent));
        public int ScaledCapHeight => Scale(_capHeight > 0 ? _capHeight : (int)(_hheaAscent * 0.7));

        public static ParsedFont? TryLoad(string path, int face)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                var data = File.ReadAllBytes(path);
                var sfntOffset = SfntOffset(data, face);
                if (sfntOffset < 0 || sfntOffset + 12 > data.Length)
                {
                    return null;
                }

                var version = ReadU32(data, sfntOffset);
                if (version is not (0x00010000 or 0x74727565))
                {
                    return null;
                }

                var numberOfTables = ReadU16(data, sfntOffset + 4);
                if (numberOfTables == 0 || sfntOffset + 12 + numberOfTables * 16 > data.Length)
                {
                    return null;
                }

                var tables = new Dictionary<uint, (int Offset, int Length)>(numberOfTables);
                for (var index = 0; index < numberOfTables; index++)
                {
                    var record = sfntOffset + 12 + index * 16;
                    var tag = ReadU32(data, record);
                    var offset = (int)ReadU32(data, record + 8);
                    var length = (int)ReadU32(data, record + 12);
                    if (offset < 0 || length < 0 || (long)offset + length > data.Length)
                    {
                        return null;
                    }

                    tables[tag] = (offset, length);
                }

                if (!tables.TryGetValue(Tag("head"), out var head) ||
                    !tables.TryGetValue(Tag("hhea"), out var hhea) ||
                    !tables.TryGetValue(Tag("maxp"), out var maxp) ||
                    !tables.TryGetValue(Tag("hmtx"), out var hmtx) ||
                    !tables.TryGetValue(Tag("loca"), out _) ||
                    !tables.TryGetValue(Tag("glyf"), out _) ||
                    !tables.TryGetValue(Tag("cmap"), out var cmapTable)
                    || head.Length < 54 || hhea.Length < 36 || maxp.Length < 6 || hmtx.Length < 4)
                {
                    return null;
                }

                var unitsPerEm = ReadU16(data, head.Offset + 18);
                var locaFormat = (short)ReadU16(data, head.Offset + 50);
                var numberOfGlyphs = ReadU16(data, maxp.Offset + 4);
                var numberOfHMetrics = ReadU16(data, hhea.Offset + 34);
                if (unitsPerEm == 0 || numberOfGlyphs == 0 || numberOfHMetrics == 0 ||
                    numberOfGlyphs > 0xFFFF)
                {
                    return null;
                }

                var cmap = ReadCmap(data, cmapTable.Offset, cmapTable.Length);
                if (cmap.Count == 0)
                {
                    return null;
                }

                var capHeight = ReadCapHeight(data, tables);
                var key = Path.GetFullPath(path) + "#" + face.ToString(CultureInfo.InvariantCulture);
                return new ParsedFont(
                    key, data, sfntOffset, tables, cmap, unitsPerEm, numberOfGlyphs,
                    numberOfHMetrics, hmtx.Offset, locaFormat,
                    (short)ReadU16(data, head.Offset + 36),
                    (short)ReadU16(data, head.Offset + 38),
                    (short)ReadU16(data, head.Offset + 40),
                    (short)ReadU16(data, head.Offset + 42),
                    (short)ReadU16(data, hhea.Offset + 4),
                    (short)ReadU16(data, hhea.Offset + 6),
                    capHeight);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool Covers(int codepoint) => _cmap.ContainsKey(codepoint);

        public int GlyphId(int codepoint) => _cmap.TryGetValue(codepoint, out var glyph) ? glyph : 0;

        public int ScaledWidth(int glyph)
        {
            var width = AdvanceWidth(glyph);
            return Scale(width);
        }

        public byte[] BuildSubset(IReadOnlyList<int> glyphs)
        {
            var used = new HashSet<int>();
            var pending = new Stack<int>(glyphs);
            pending.Push(0);
            var loca = ReadLoca();
            while (pending.Count > 0)
            {
                var glyph = pending.Pop();
                if (glyph < 0 || glyph >= NumberOfGlyphs || !used.Add(glyph))
                {
                    continue;
                }

                foreach (var component in CompositeGlyphs(glyph, loca))
                {
                    pending.Push(component);
                }
            }

            using var glyf = new MemoryStream();
            var offsets = new int[NumberOfGlyphs + 1];
            for (var glyph = 0; glyph < NumberOfGlyphs; glyph++)
            {
                offsets[glyph] = (int)glyf.Length;
                if (used.Contains(glyph))
                {
                    var start = loca[glyph];
                    var end = loca[glyph + 1];
                    if (start >= 0 && end > start && end <= _data.Length)
                    {
                        glyf.Write(_data, start, end - start);
                    }
                }

                while (glyf.Length % 4 != 0)
                {
                    glyf.WriteByte(0);
                }
            }

            offsets[NumberOfGlyphs] = (int)glyf.Length;
            var locaBytes = new byte[offsets.Length * 4];
            for (var index = 0; index < offsets.Length; index++)
            {
                WriteU32(locaBytes, index * 4, (uint)offsets[index]);
            }

            var tables = new SortedDictionary<uint, byte[]>();
            CopyTable(tables, Tag("hhea"));
            CopyTable(tables, Tag("maxp"));
            CopyTable(tables, Tag("hmtx"));
            CopyTable(tables, Tag("cmap"));
            CopyTable(tables, Tag("OS/2"));
            CopyTable(tables, Tag("post"));
            CopyTable(tables, Tag("name"));
            CopyTable(tables, Tag("cvt "));
            CopyTable(tables, Tag("fpgm"));
            CopyTable(tables, Tag("prep"));
            CopyTable(tables, Tag("gasp"));
            if (!_tables.TryGetValue(Tag("head"), out var headTable))
            {
                return [];
            }

            var head = new byte[headTable.Length];
            Array.Copy(_data, headTable.Offset, head, 0, head.Length);
            WriteU32(head, 8, 0);
            WriteU16(head, 50, 1);
            tables[Tag("head")] = head;
            tables[Tag("glyf")] = glyf.ToArray();
            tables[Tag("loca")] = locaBytes;

            return BuildSfnt(version: 0x00010000, tables);
        }

        private IEnumerable<int> CompositeGlyphs(int glyph, int[] loca)
        {
            if (glyph + 1 >= loca.Length || !_tables.ContainsKey(Tag("glyf")))
            {
                yield break;
            }

            var start = loca[glyph];
            var end = loca[glyph + 1];
            if (start < 0 || end <= start || end > _data.Length || start + 10 > end)
            {
                yield break;
            }

            if ((short)ReadU16(_data, start) >= 0)
            {
                yield break;
            }

            var position = start + 10;
            while (position + 4 <= end)
            {
                var flags = ReadU16(_data, position);
                var component = ReadU16(_data, position + 2);
                position += 4;
                yield return component;
                position += (flags & 0x0001) != 0 ? 4 : 2;
                if ((flags & 0x0008) != 0)
                {
                    position += 2;
                }
                else if ((flags & 0x0040) != 0)
                {
                    position += 4;
                }
                else if ((flags & 0x0080) != 0)
                {
                    position += 8;
                }

                if ((flags & 0x0020) == 0)
                {
                    yield break;
                }
            }
        }

        private int AdvanceWidth(int glyph)
        {
            if (glyph < 0 || glyph >= NumberOfGlyphs || !_tables.TryGetValue(Tag("hmtx"), out var hmtx))
            {
                return UnitsPerEm / 2;
            }

            var index = Math.Min(glyph, _numberOfHMetrics - 1);
            var offset = hmtx.Offset + index * 4;
            if (offset + 2 > _data.Length)
            {
                return UnitsPerEm / 2;
            }

            return ReadU16(_data, offset);
        }

        private int[] ReadLoca()
        {
            if (!_tables.TryGetValue(Tag("loca"), out var locaTable) ||
                !_tables.TryGetValue(Tag("glyf"), out var glyfTable))
            {
                return new int[NumberOfGlyphs + 1];
            }

            var result = new int[NumberOfGlyphs + 1];
            for (var index = 0; index < result.Length; index++)
            {
                if (LocaFormat == 0)
                {
                    var offset = locaTable.Offset + index * 2;
                    result[index] = offset + 2 <= _data.Length
                        ? glyfTable.Offset + ReadU16(_data, offset) * 2
                        : glyfTable.Offset;
                }
                else
                {
                    var offset = locaTable.Offset + index * 4;
                    result[index] = offset + 4 <= _data.Length
                        ? glyfTable.Offset + (int)ReadU32(_data, offset)
                        : glyfTable.Offset;
                }
            }

            return result;
        }

        private int Scale(int value) =>
            (int)Math.Round(value * 1000.0 / UnitsPerEm, MidpointRounding.AwayFromZero);

        private void CopyTable(SortedDictionary<uint, byte[]> destination, uint tag)
        {
            if (!_tables.TryGetValue(tag, out var table) || table.Length == 0)
            {
                return;
            }

            var bytes = new byte[table.Length];
            Array.Copy(_data, table.Offset, bytes, 0, bytes.Length);
            destination[tag] = bytes;
        }

        private static byte[] BuildSfnt(uint version, IReadOnlyDictionary<uint, byte[]> tables)
        {
            var count = tables.Count;
            var headerSize = 12 + count * 16;
            var totalSize = headerSize;
            foreach (var table in tables.Values)
            {
                totalSize = Align4(totalSize) + table.Length;
            }

            totalSize = Align4(totalSize);
            var output = new byte[totalSize];
            WriteU32(output, 0, version);
            WriteU16(output, 4, (ushort)count);
            var power = 1;
            var selector = 0;
            while (power * 2 <= count)
            {
                power *= 2;
                selector++;
            }

            WriteU16(output, 6, (ushort)(power * 16));
            WriteU16(output, 8, (ushort)selector);
            WriteU16(output, 10, (ushort)(count * 16 - power * 16));

            var dataOffset = headerSize;
            var record = 12;
            var headOutputOffset = -1;
            foreach (var (tag, table) in tables)
            {
                dataOffset = Align4(dataOffset);
                WriteU32(output, record, tag);
                WriteU32(output, record + 4, Checksum(table));
                WriteU32(output, record + 8, (uint)dataOffset);
                WriteU32(output, record + 12, (uint)table.Length);
                if (tag == Tag("head"))
                {
                    headOutputOffset = dataOffset;
                }

                table.CopyTo(output, dataOffset);
                dataOffset += table.Length;
                record += 16;
            }

            if (headOutputOffset >= 0)
            {
                var adjustment = 0xB1B0AFBAu - Checksum(output);
                WriteU32(output, headOutputOffset + 8, adjustment);
            }

            return output;
        }

        private static uint Checksum(ReadOnlySpan<byte> data)
        {
            var sum = 0u;
            for (var index = 0; index < data.Length; index += 4)
            {
                var value = 0u;
                for (var part = 0; part < 4; part++)
                {
                    value <<= 8;
                    if (index + part < data.Length)
                    {
                        value |= data[index + part];
                    }
                }

                sum = unchecked(sum + value);
            }

            return sum;
        }

        private static int Align4(int value) => (value + 3) & ~3;

        private static int SfntOffset(byte[] data, int face)
        {
            if (data.Length >= 12 && data[0] == 't' && data[1] == 't' && data[2] == 'c' && data[3] == 'f')
            {
                var count = (int)ReadU32(data, 8);
                if (face < 0 || face >= count || 12 + face * 4 + 4 > data.Length)
                {
                    return -1;
                }

                return (int)ReadU32(data, 12 + face * 4);
            }

            return face == 0 ? 0 : -1;
        }

        private static Dictionary<int, int> ReadCmap(byte[] data, int offset, int length)
        {
            var result = new Dictionary<int, int>();
            if (length < 4)
            {
                return result;
            }

            var count = ReadU16(data, offset + 2);
            var best = -1;
            var bestScore = -1;
            for (var index = 0; index < count; index++)
            {
                var record = offset + 4 + index * 8;
                if (record + 8 > offset + length || record + 8 > data.Length)
                {
                    break;
                }

                var platform = ReadU16(data, record);
                var encoding = ReadU16(data, record + 2);
                var subtable = offset + (int)ReadU32(data, record + 4);
                if (subtable + 2 > data.Length)
                {
                    continue;
                }

                var format = ReadU16(data, subtable);
                var score = format switch
                {
                    12 when platform == 3 && encoding == 10 => 100,
                    12 when platform == 0 => 90,
                    4 when platform == 3 && encoding == 1 => 80,
                    4 when platform == 0 => 70,
                    4 when platform == 3 && encoding == 0 => 60,
                    6 when platform == 3 && encoding == 1 => 50,
                    0 => 40,
                    _ => -1
                };
                if (score > bestScore)
                {
                    bestScore = score;
                    best = subtable;
                }
            }

            if (best < 0)
            {
                return result;
            }

            switch (ReadU16(data, best))
            {
                case 12:
                    ReadCmap12(data, best, result);
                    break;
                case 4:
                    ReadCmap4(data, best, result);
                    break;
                case 6:
                    ReadCmap6(data, best, result);
                    break;
                case 0:
                    ReadCmap0(data, best, result);
                    break;
            }

            return result;
        }

        private static void ReadCmap12(byte[] data, int offset, Dictionary<int, int> result)
        {
            if (offset + 16 > data.Length)
            {
                return;
            }

            var groups = (int)ReadU32(data, offset + 12);
            if (groups < 0 || offset + 16L + groups * 12L > data.Length)
            {
                return;
            }

            for (var index = 0; index < groups; index++)
            {
                var group = offset + 16 + index * 12;
                var start = (int)ReadU32(data, group);
                var end = (int)ReadU32(data, group + 4);
                var glyph = (int)ReadU32(data, group + 8);
                if (end < start || end - start > 0x20000)
                {
                    continue;
                }

                for (var codepoint = start; codepoint <= end; codepoint++)
                {
                    var glyphId = glyph + (codepoint - start);
                    if (glyphId is >= 0 and <= 0xFFFF)
                    {
                        result[codepoint] = glyphId;
                    }
                }
            }
        }

        private static void ReadCmap4(byte[] data, int offset, Dictionary<int, int> result)
        {
            if (offset + 14 > data.Length)
            {
                return;
            }

            var segments = ReadU16(data, offset + 6) / 2;
            var endCodes = offset + 14;
            var startCodes = endCodes + segments * 2 + 2;
            var deltas = startCodes + segments * 2;
            var ranges = deltas + segments * 2;
            if (ranges + segments * 2 > data.Length)
            {
                return;
            }

            for (var segment = 0; segment < segments; segment++)
            {
                var end = ReadU16(data, endCodes + segment * 2);
                var start = ReadU16(data, startCodes + segment * 2);
                var delta = (short)ReadU16(data, deltas + segment * 2);
                var range = ReadU16(data, ranges + segment * 2);
                for (var codepoint = start; codepoint <= end && codepoint != 0xFFFF; codepoint++)
                {
                    int glyph;
                    if (range == 0)
                    {
                        glyph = (codepoint + delta) & 0xFFFF;
                    }
                    else
                    {
                        var address = ranges + segment * 2 + range + (codepoint - start) * 2;
                        if (address + 2 > data.Length)
                        {
                            break;
                        }

                        glyph = ReadU16(data, address);
                        if (glyph != 0)
                        {
                            glyph = (glyph + delta) & 0xFFFF;
                        }
                    }

                    if (glyph != 0)
                    {
                        result[codepoint] = glyph;
                    }
                }
            }
        }

        private static void ReadCmap6(byte[] data, int offset, Dictionary<int, int> result)
        {
            if (offset + 10 > data.Length)
            {
                return;
            }

            var first = ReadU16(data, offset + 6);
            var count = ReadU16(data, offset + 8);
            for (var index = 0; index < count; index++)
            {
                var address = offset + 10 + index * 2;
                if (address + 2 > data.Length)
                {
                    break;
                }

                var glyph = ReadU16(data, address);
                if (glyph != 0)
                {
                    result[first + index] = glyph;
                }
            }
        }

        private static void ReadCmap0(byte[] data, int offset, Dictionary<int, int> result)
        {
            if (offset + 262 > data.Length)
            {
                return;
            }

            for (var codepoint = 0; codepoint < 256; codepoint++)
            {
                var glyph = data[offset + 6 + codepoint];
                if (glyph != 0)
                {
                    result[codepoint] = glyph;
                }
            }
        }

        private static int ReadCapHeight(byte[] data, IReadOnlyDictionary<uint, (int Offset, int Length)> tables)
        {
            if (tables.TryGetValue(Tag("OS/2"), out var os2) && os2.Length >= 90)
            {
                var version = ReadU16(data, os2.Offset);
                if (version >= 2)
                {
                    return (short)ReadU16(data, os2.Offset + 88);
                }
            }

            return 0;
        }

        private static uint Tag(string text) =>
            (uint)(text[0] << 24 | text[1] << 16 | text[2] << 8 | text[3]);

        private static ushort ReadU16(byte[] data, int offset) =>
            (ushort)(data[offset] << 8 | data[offset + 1]);

        private static uint ReadU32(byte[] data, int offset) =>
            (uint)(data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3]);

        private static void WriteU16(byte[] data, int offset, ushort value)
        {
            data[offset] = (byte)(value >> 8);
            data[offset + 1] = (byte)value;
        }

        private static void WriteU32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)(value >> 24);
            data[offset + 1] = (byte)(value >> 16);
            data[offset + 2] = (byte)(value >> 8);
            data[offset + 3] = (byte)value;
        }
    }
}
