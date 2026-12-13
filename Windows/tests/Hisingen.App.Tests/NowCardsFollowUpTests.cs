using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.UI;

namespace Hisingen.App.Tests;

/// <summary>Follow-ups from the Now-cards design review: contrast, localization, tooltips, layout.</summary>
[TestClass]
public sealed class NowCardsFollowUpTests
{
    private static readonly Color Window = Color.FromArgb(255, 0, 0, 0);
    private static readonly Color WindowText = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Highlight = Color.FromArgb(255, 55, 255, 255);

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void PlannerBarsClearThreeToOneOnTheCanvasAndStudio(bool dark, bool highContrast)
    {
        var context = new ThemeFallbackContext(dark, highContrast, Window, WindowText, Highlight);
        var bar = ThemeFallbackColors.ForKey("HisingenChartBarBrush", context);
        foreach (var surface in new[] { "HisingenCanvasBrush", "HisingenStudioBrush" })
        {
            var ratio = Contrast(bar, ThemeFallbackColors.ForKey(surface, context));
            Assert.IsTrue(ratio >= 3d, $"bar on {surface} dark={dark} hc={highContrast}: {ratio:0.00}");
        }
    }

    [TestMethod]
    public void PlannerBarsUseASolidThemeBrushDefinedInAllThreeDictionaries()
    {
        var styles = File.ReadAllText(Path.Combine(AppDirectory(), "Themes", "HisingenStyles.xaml"));
        Assert.AreEqual(3, Regex.Matches(styles, "x:Key=\"HisingenChartBarBrush\"").Count);
        Assert.IsTrue(ThemeFallbackColors.IsPaletteKey("HisingenChartBarBrush"));
        CollectionAssert.Contains(ThemeService.ResourceKeys.ToList(), "HisingenChartBarBrush");

        var card = File.ReadAllText(Path.Combine(AppDirectory(), "Views", "ChargingPlannerCard.xaml"));
        var style = Regex.Match(card, "<Style x:Key=\"PlannerChartBarStyle\".*?</Style>", RegexOptions.Singleline).Value;
        StringAssert.Contains(style, "HisingenChartBarBrush");
        Assert.IsFalse(style.Contains("Opacity", StringComparison.Ordinal), "a translucent bar loses contrast");
    }

    [TestMethod]
    public void EveryNowAttentionFallbackKeyHasAnEnglishResourceAndATable()
    {
        var source = File.ReadAllText(Path.Combine(AppDirectory(), "Views", "NowAttentionPresentation.cs"));
        var keys = Regex.Matches(source, "Text\\(\\s*\"([A-Za-z.]+)\",\\s*\"").Select(match => match.Groups[1].Value)
            .Distinct().ToList();
        Assert.IsTrue(keys.Count >= 40, "expected the full set of fallback keys, found " + keys.Count);

        var resw = File.ReadAllText(Path.Combine(AppDirectory(), "Strings", "en-US", "Resources.resw"));
        var table = string.Concat(Directory.GetFiles(
                Path.Combine(AppDirectory(), "..", "..", "scripts", "shell-strings"), "*.json")
            .Select(File.ReadAllText));
        foreach (var key in keys)
        {
            StringAssert.Contains(resw, $"name=\"{key}\"", key);
            StringAssert.Contains(table, $"\"{key}\"", key);
        }
    }

    [TestMethod]
    public void AChargeTargetWithoutABatteryReadingDrawsNoFill()
    {
        Assert.IsFalse(NowChargingCard.ShowsProgressFill(null));
        Assert.IsFalse(NowChargingCard.ShowsProgressFill(double.NaN));
        Assert.IsTrue(NowChargingCard.ShowsProgressFill(0d));
        Assert.IsTrue(NowChargingCard.ShowsProgressFill(62d));
    }

    [TestMethod]
    public void TheControlCardResetsItsPressScaleWhenFocusIsLost()
    {
        var xaml = File.ReadAllText(Path.Combine(AppDirectory(), "Views", "Controls", "NowControlCard.xaml"));
        StringAssert.Contains(xaml, "LostFocus=\"OnCardLostFocus\"");
        StringAssert.Contains(xaml, "LostFocus=\"OnEditLostFocus\"");
        var code = File.ReadAllText(Path.Combine(AppDirectory(), "Views", "Controls", "NowControlCard.xaml.cs"));
        Assert.IsTrue(Regex.IsMatch(code, @"OnCardLostFocus\([^)]*\)\s*=>\s*ResetPress\(CardPressScale"));
        Assert.IsTrue(Regex.IsMatch(code, @"OnEditLostFocus\([^)]*\)\s*=>\s*ResetPress\(EditPressScale"));
    }

    [TestMethod]
    public void IconOnlyButtonsShowTheirLocalizedNameAsATooltip()
    {
        Assert.AreEqual("Dismiss", NowResources.ToolTipFor("  Dismiss "));
        Assert.IsNull(NowResources.ToolTipFor(null));
        Assert.IsNull(NowResources.ToolTipFor("   "));

        foreach (var (file, call) in new[]
                 {
                     ("Controls/NowControlCard.xaml.cs", "SyncToolTip(EditButton)"),
                     ("NoticeBanner.xaml.cs", "SyncToolTip(HelpButton)"),
                     ("CommandReceiptCard.xaml.cs", "SyncToolTip(DismissButton)"),
                     ("CommandReceiptCard.xaml.cs", "SyncToolTip(DismissFeedbackButton)"),
                     ("FloatingChargingPanel.xaml.cs", "SyncToolTip(CloseButton)")
                 })
        {
            var text = File.ReadAllText(Path.Combine(AppDirectory(), "Views", file));
            StringAssert.Contains(text, call, file);
        }
    }

    [TestMethod]
    public void TheCardGridCachesItsDrawnCardsAndDoesNotFilterTwicePerPass()
    {
        var source = File.ReadAllText(Path.Combine(AppDirectory(), "Views", "Controls", "NowCardGrid.cs"));
        Assert.AreEqual(0, Regex.Matches(source, @"Children\s*\.Where").Count);
        Assert.AreEqual(1, Regex.Matches(source, @"foreach \(var child in Children\)").Count);
    }

    [TestMethod]
    [DataRow(3, 2, 0, 1)]
    [DataRow(3, 2, 1, 1)]
    [DataRow(3, 2, 2, 2)]
    [DataRow(3, 3, 2, 1)]
    [DataRow(4, 2, 3, 1)]
    [DataRow(3, 1, 2, 1)]
    [DataRow(5, 2, 4, 2)]
    [DataRow(7, 3, 6, 3)]
    public void ALoneLastCardSpansTheRow(int count, int columns, int index, int expected) =>
        Assert.AreEqual(expected, NowCardGrid.SpanFor(index, count, columns));

    [TestMethod]
    public void TheNarrowThreeCardLayoutLeavesNoOrphanCell()
    {
        var columns = NowCardGrid.ColumnsFor(3, 480d, 1d);
        Assert.AreEqual(2, columns);
        Assert.AreEqual(columns, NowCardGrid.SpanFor(2, 3, columns));
    }

    [TestMethod]
    public void UnreportedFiguresUseTheMutedBrushNotOpacity()
    {
        Assert.IsFalse(NowResources.FigureIsReported(null));
        Assert.IsFalse(NowResources.FigureIsReported(" "));
        Assert.IsTrue(NowResources.FigureIsReported("11 kW"));

        foreach (var file in new[] { "HomeChargerCard", "ChargingPlannerCard" })
        {
            var xaml = File.ReadAllText(Path.Combine(AppDirectory(), "Views", file + ".xaml"));
            var code = File.ReadAllText(Path.Combine(AppDirectory(), "Views", file + ".xaml.cs"));
            Assert.IsFalse(xaml.Contains("FigureOpacity", StringComparison.Ordinal), file);
            Assert.IsFalse(code.Contains("FigureOpacity", StringComparison.Ordinal), file);
            StringAssert.Contains(xaml, "DashVisible(");
            Assert.IsTrue(Regex.IsMatch(xaml, "Foreground=\"\\{ThemeResource HisingenMutedBrush\\}\"\\s+(Text=\"—\"|TextWrapping)"), file);
        }
    }

    [TestMethod]
    public void TheNoticeBannerNamesItsTextOnlyOnceForAssistiveTechnology()
    {
        var code = File.ReadAllText(Path.Combine(AppDirectory(), "Views", "NoticeBanner.xaml.cs"));
        StringAssert.Contains(code, "SetName(TextStack, accessible)");
        Assert.IsFalse(code.Contains("SetName(BannerRoot", StringComparison.Ordinal));
    }

    private static string AppDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Hisingen.App");
            if (Directory.Exists(Path.Combine(candidate, "Views")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("App directory not found");
    }

    private static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte value)
        {
            var s = value / 255d;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}
