using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Checks the nine shipped palettes against the Swift source and the WCAG text floor the project's
/// contrast gate uses (Scripts/verify-app-contrast.py, 4.5:1).
/// </summary>
[TestClass]
public sealed class ShippedPaletteTests
{
    // One 8-bit step. Swift writes colours as doubles, and the hex values in DESIGN.md round to 1/255.
    private const double Tolerance = 1d / 255d;
    private const double TextFloor = 4.5;

    [TestMethod]
    public void EveryShippedThemeHasAPaletteInCatalogOrder()
    {
        CollectionAssert.AreEqual(
            ThemeCatalog.All.ToArray(),
            ShippedPalettes.All.Select(palette => palette.Theme).ToArray());
        Assert.AreEqual(9, ShippedPalettes.All.Count);
        foreach (var theme in ThemeCatalog.All)
        {
            Assert.AreEqual(theme, ShippedPalettes.Get(theme).Theme);
        }
    }

    [TestMethod]
    public void DesignDocumentedValuesMatchThePalettes()
    {
        // DESIGN.md names these values directly, so they anchor the copy to the reference.
        AssertClose(Hex("#A3390A"), ShippedPalettes.Hisingen.Light.Accent);
        AssertClose(Hex("#FFAA7A"), ShippedPalettes.Hisingen.Dark.Accent);
        AssertClose(Hex("#F7F7F7"), ShippedPalettes.Hisingen.Light.Canvas);
        AssertClose(Hex("#151515"), ShippedPalettes.Hisingen.Dark.Canvas);
        AssertClose(Hex("#EFEFEF"), ShippedPalettes.MonochromePrecision.Light.Studio);
        AssertClose(Hex("#1A1A1A"), ShippedPalettes.MonochromePrecision.Dark.Studio);
        AssertClose(Hex("#B5770F"), ShippedPalettes.MonochromePrecision.Light.ActiveFill);
        AssertClose(Hex("#E8A93A"), ShippedPalettes.MonochromePrecision.Dark.ActiveFill);
    }

    [TestMethod]
    public void PolestarPaletteKeepsItsBlackAndWhiteSurfaces()
    {
        var polestar = ShippedPalettes.MonochromePrecision;
        AssertClose(Hex("#FFFFFF"), polestar.Light.Canvas);
        AssertClose(Hex("#000000"), polestar.Dark.Canvas);
        AssertClose(Hex("#000000"), polestar.Light.Ink);
        AssertClose(Hex("#FFFFFF"), polestar.Dark.Ink);
        Assert.AreEqual(0.12, polestar.Light.Hairline.Alpha, 1e-9);
        Assert.AreEqual(0.16, polestar.Dark.Hairline.Alpha, 1e-9);
    }

    [TestMethod]
    public void TextAndAccentsReadOnEverySurface()
    {
        foreach (var palette in ShippedPalettes.All)
        {
            foreach (var (name, appearance) in Appearances(palette))
            {
                var card = appearance.Card;
                var chip = appearance.Chip;
                var wash = card.Mix(appearance.Accent, 0.12);

                AssertReadable(appearance.Ink, appearance.Canvas, palette, name, "ink on canvas");
                AssertReadable(appearance.Ink, card, palette, name, "ink on card");
                AssertReadable(appearance.InkMuted, appearance.Canvas, palette, name, "muted on canvas");
                AssertReadable(appearance.InkMuted, card, palette, name, "muted on card");
                AssertReadable(appearance.InkMuted, chip, palette, name, "muted on chip");
                AssertReadable(appearance.Accent, card, palette, name, "accent on card");
                AssertReadable(appearance.Accent, wash, palette, name, "accent on its 12 % wash");
            }
        }
    }

    [TestMethod]
    public void LiveFillCarriesReadableText()
    {
        foreach (var palette in ShippedPalettes.All)
        {
            foreach (var (name, appearance) in Appearances(palette))
            {
                AssertReadable(appearance.ActiveOn, appearance.ActiveFill, palette, name, "text on live fill");
            }
        }
    }

    [TestMethod]
    public void ChartSeriesStayDistinctFromTheCanvas()
    {
        // Chart series are graphics, so they need 3:1 against the card they are drawn on.
        foreach (var palette in ShippedPalettes.All)
        {
            foreach (var (name, appearance) in Appearances(palette))
            {
                foreach (var series in new[]
                {
                    appearance.Chart.Positive,
                    appearance.Chart.Info,
                    appearance.Chart.Attention,
                    appearance.Chart.Health
                })
                {
                    Assert.IsTrue(
                        ThemeContrast.Ratio(series, appearance.Card) >= 3d,
                        $"{palette.Theme} {name} chart series is below 3:1 on the card.");
                }
            }
        }
    }

    private static IEnumerable<(string Name, ShippedPaletteAppearance Appearance)> Appearances(ShippedPalette palette)
    {
        yield return ("light", palette.Light);
        yield return ("dark", palette.Dark);
    }

    private static void AssertReadable(
        ThemeRgb foreground,
        ThemeRgb surface,
        ShippedPalette palette,
        string appearance,
        string pair)
    {
        var ratio = ThemeContrast.Ratio(foreground, surface);
        Assert.IsTrue(
            ratio >= TextFloor,
            $"{palette.Theme} {appearance} {pair} is {ratio:F2}:1, below {TextFloor}:1.");
    }

    private static ThemeRgb Hex(string hex) => ThemeRgb.FromHex(hex);

    private static void AssertClose(ThemeRgb expected, ThemeRgb actual)
    {
        Assert.AreEqual(expected.R, actual.R, Tolerance, $"Red differs for {expected.Hex}.");
        Assert.AreEqual(expected.G, actual.G, Tolerance, $"Green differs for {expected.Hex}.");
        Assert.AreEqual(expected.B, actual.B, Tolerance, $"Blue differs for {expected.Hex}.");
    }
}
