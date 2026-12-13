using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class CarReportPdfUnicodeTests
{
    private static readonly DateTimeOffset GeneratedAt = new(2026, 12, 8, 15, 30, 0, TimeSpan.Zero);

    [TestMethod]
    public void UnicodeReportEmbedsAToUnicodeMapAndExtractsEverySample()
    {
        var bytes = CarReportPdf.FromText(
            "Fordonsrapport ÅÄÖ",
            "ÅÄÖ åäö Łódź é è ê Ç ç ñ € 25 °C 日本語 中文",
            GeneratedAt);
        var raw = Encoding.Latin1.GetString(bytes);

        StringAssert.Contains(raw, "/Subtype /Type0");
        StringAssert.Contains(raw, "/Encoding /Identity-H");
        StringAssert.Contains(raw, "/Subtype /CIDFontType2");
        StringAssert.Contains(raw, "/FontFile2");
        StringAssert.Contains(raw, "/ToUnicode");
        StringAssert.Contains(raw, "<00C5>");
        StringAssert.Contains(raw, "<0141>");
        StringAssert.Contains(raw, "<00E9>");
        StringAssert.Contains(raw, "<20AC>");
        StringAssert.Contains(raw, "<65E5>");

        var extracted = ExtractUnicodeText(raw);
        StringAssert.Contains(extracted, "ÅÄÖ");
        StringAssert.Contains(extracted, "åäö");
        StringAssert.Contains(extracted, "Łódź");
        StringAssert.Contains(extracted, "é è ê");
        StringAssert.Contains(extracted, "€");
        StringAssert.Contains(extracted, "°C");
        StringAssert.Contains(extracted, "日本語");
        StringAssert.Contains(extracted, "中文");
        Assert.IsFalse(extracted.Contains('?'), extracted);
    }

    [TestMethod]
    public void UnicodeReportKeepsTextAcrossPageBreaks()
    {
        var body = string.Join('\n',
            Enumerable.Range(0, 240).Select(index => $"Rad {index}: ÅÄÖ € °C 日本語"));
        var bytes = CarReportPdf.FromText("Rapport", body, GeneratedAt);
        var raw = Encoding.Latin1.GetString(bytes);

        var pageCount = raw.Split("/Type /Page ").Length - 1;
        Assert.IsTrue(pageCount > 1, "Expected a multi-page report.");
        var extracted = ExtractUnicodeText(raw);
        StringAssert.Contains(extracted, "Rad 0:");
        StringAssert.Contains(extracted, "Rad 239:");
        StringAssert.Contains(extracted, "日本語");
        Assert.IsFalse(extracted.Contains('?'), extracted);
    }

    [TestMethod]
    public void AsciiReportKeepsUsingHelveticaWithoutAFontProgram()
    {
        var raw = Encoding.ASCII.GetString(
            CarReportPdf.FromText("Vehicle report", "Battery: 92.5 %", GeneratedAt));
        StringAssert.Contains(raw, "/BaseFont /Helvetica");
        Assert.IsFalse(raw.Contains("/FontFile2", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SuggestedFileNameDropsAVinLikeModel()
    {
        var name = CarReportPdf.SuggestedFileName("Volvo YV1ABCDEFGH123456", GeneratedAt);
        Assert.IsFalse(name.Contains("YV1ABCDEFGH123456", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(name, "Volvo");
        StringAssert.EndsWith(name, "-report-2026-12-08.pdf");

        var vinOnly = CarReportPdf.SuggestedFileName("YV1ABCDEFGH123456", GeneratedAt);
        Assert.AreEqual("hisingen-vehicle-report-2026-12-08.pdf", vinOnly);

        foreach (var model in new[]
                 {
                     "Volvo-YV1ABCDEFGH123456",
                     "Volvo_YV1ABCDEFGH123456",
                     "Volvo/YV1ABCDEFGH123456"
                 })
        {
            var joined = CarReportPdf.SuggestedFileName(model, GeneratedAt);
            Assert.IsFalse(joined.Contains("YV1ABCDEFGH123456", StringComparison.OrdinalIgnoreCase),
                model);
        }

        var embedded = CarReportPdf.SuggestedFileName("VolvoYV1ABCDEFGH123456XC40", GeneratedAt);
        Assert.IsFalse(embedded.Contains("YV1ABCDEFGH123456", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(embedded, "Volvo");
        StringAssert.Contains(embedded, "XC40");

        foreach (var model in new[] { "RenaultMeganeETech", "BentleyBentaygaEWB", "TeslaCybertruckAWD" })
        {
            var plain = CarReportPdf.SuggestedFileName(model, GeneratedAt);
            StringAssert.Contains(plain, model);
        }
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

        var text = new StringBuilder();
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
                        text.Append(value);
                    }
                }
            }
        }

        return text.ToString();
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
