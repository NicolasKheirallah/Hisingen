using System;
using System.IO;
using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 134 UI polish (independent UX/UI scoring, both 8/10 BLOCKED): the Now/Car hero was
/// blank for render-less vehicles (Volvo XC40 on every live screenshot), the openings
/// schematic sat small inside its card, compact-panel card reasons ellipsized on one line
/// at compact width, and the stale-reading banner intruded on the sign-in surface. These
/// tests pin each fix at the pure/source seam the repo uses where no live WinUI host exists:
/// the outline-asset selection, the stretch sizing on both schematic pipelines, the card
/// text wrap settings, and the banner gate keyed to the hosted sign-in surface.
/// </summary>
[TestClass]
public sealed class UiPolishRegressionTests
{
    // ---------------------------------------------------------------- Body shape and axis labels

    [TestMethod]
    public void UprightTailedVolvosDrawTheUtilityOutline()
    {
        foreach (var model in new[] { "XC40", "Volvo XC90", "EX30", "EX90", "C40", "V60", "Volvo V90" })
        {
            Assert.IsTrue(CarArtwork.IsUtilityBody(model), model);
        }

        foreach (var model in new[] { "S60", "ES90", "Polestar 2", "Polestar 4", null, "" })
        {
            Assert.IsFalse(CarArtwork.IsUtilityBody(model), model ?? "(null)");
        }
    }

    [TestMethod]
    public void ExplicitlySizedArtworkIsRevealedSoItsDeferredDrawCanFlush()
    {
        // A collapsed element never measures, so the schematic and Car hero stayed blank.
        Assert.IsTrue(CarArtwork.NeedsRevealForLayout(196.8, 92));
        Assert.IsTrue(CarArtwork.NeedsRevealForLayout(double.NaN, 260));
        Assert.IsFalse(CarArtwork.NeedsRevealForLayout(double.NaN, double.NaN));
    }

    [TestMethod]
    public void DateAxisLabelsNeverRepeatOrCrowd()
    {
        var positions = new double[] { 0, 1500, 1600, 2000 };
        var texts = new[] { "11 dec.", "11 dec.", "11 dec.", "12 dec." };
        CollectionAssert.AreEqual(
            new[] { 0, 3 },
            (System.Collections.ICollection)Views.History.HistoryChartRendering.VisibleAxisLabels(positions, texts, 64));

        CollectionAssert.AreEqual(
            new[] { 0, 1, 2 },
            (System.Collections.ICollection)Views.History.HistoryChartRendering.VisibleAxisLabels(
                new double[] { 0, 100, 200 }, new[] { "1", "2", "3" }, 64));
    }

    [TestMethod]
    public void AxisTicksDropEmptyDecimalsOnlyWhenEveryTickIsWhole()
    {
        CollectionAssert.AreEqual(
            new[] { "10000 km", "60000 km" },
            (System.Collections.ICollection)Views.History.HistoryChartRendering.TrimZeroDecimals(
                new[] { "10000,0 km", "60000,0 km" }, ","));
        CollectionAssert.AreEqual(
            new[] { "0,0 kWh", "0,5 kWh" },
            (System.Collections.ICollection)Views.History.HistoryChartRendering.TrimZeroDecimals(
                new[] { "0,0 kWh", "0,5 kWh" }, ","));
    }

    [TestMethod]
    public void ChartTimesArePrintedInTheHomeZone()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "test+1", "test+1");
        var stored = new DateTimeOffset(2026, 12, 12, 6, 27, 0, TimeSpan.Zero);

        Assert.AreEqual(7, Views.History.HistoryChartRendering.InZone(stored, zone).Hour);
        Assert.AreEqual(6, Views.History.HistoryChartRendering.InZone(stored, null).Hour);
    }

    [TestMethod]
    public void ShellNoticesSpanThePageWithAnEdgeContentScrollsUnder()
    {
        var xaml = AppSource("MainWindow.xaml");
        var start = xaml.IndexOf("x:Name=\"ContentRoot\"", StringComparison.Ordinal);
        var band = xaml[start..xaml.IndexOf("x:Name=\"CommandNotice\"", StringComparison.Ordinal)];

        Assert.IsFalse(band.Contains("HorizontalAlignment=\"Center\"", StringComparison.Ordinal));
        StringAssert.Contains(band, "Visibility=\"{Binding Visibility, ElementName=ShellNoticeBanner}\"");
    }

    // ---------------------------------------------------------------- Hero outline fallback

    [TestMethod]
    public void HeroOutlineFallbackSelectsTheSpecAssetWhenTheModelHasNone()
    {
        // A known model with no Polestar outline of its own (Volvo XC40: no render and no
        // shipped asset) draws its openings-schematic spec's outline — Polestar 2 there —
        // instead of collapsing the hero to blank. Upright-tailed Volvos then draw their own
        // body shape over that selection (UprightTailedVolvosDrawTheUtilityOutline).
        Assert.AreEqual("polestar_outline.svg", CarArtwork.OutlineAssetFor("Volvo XC40"));
        Assert.AreEqual("polestar_outline.svg", CarArtwork.OutlineAssetFor("Volvo EX30"));
        Assert.AreEqual("polestar_outline.svg", CarArtwork.OutlineAssetFor("XC40"));
        Assert.AreEqual("polestar_outline.svg", CarArtwork.OutlineAssetFor("Polestar 2"));
        Assert.AreEqual("polestar_outline.svg", CarArtwork.OutlineAssetFor("Polestar 5"));

        // Models with their own outline keep it, byte for byte.
        Assert.AreEqual("Polestar3silhouette.svg", CarArtwork.OutlineAssetFor("Polestar 3"));
        Assert.AreEqual("Polestar4silhouette.svg", CarArtwork.OutlineAssetFor("Polestar 4"));

        // No model name draws no exterior outline: the Car page's interior placeholder and
        // a switched-off picture keep their current blank.
        Assert.IsNull(CarArtwork.OutlineAssetFor(null));
        Assert.IsNull(CarArtwork.OutlineAssetFor(string.Empty));
        Assert.IsNull(CarArtwork.OutlineAssetFor("   "));
    }

    [TestMethod]
    public void HeroDrawsTheOutlineWhenNoRenderExistsOrItFailsToDecode()
    {
        var artwork = ReadSource("Windows", "src", "Hisingen.App", "Views", "Controls", "CarArtwork.cs");
        var draw = Slice(artwork, "private void Draw()", "private void DrawOutline()");
        StringAssert.Contains(draw, "if (Image is { } render)");
        StringAssert.Contains(draw, "picture.ImageFailed += (_, _) => DrawOutline();");
        StringAssert.Contains(draw, "DrawOutline();");

        var outline = Slice(artwork, "private void DrawOutline()", "Creates one fresh geometry per cached path spec");
        StringAssert.Contains(outline, "OutlineAssetFor(ModelName)");
        StringAssert.Contains(outline, "new Viewbox { Child = canvas, Stretch = Stretch.Uniform }");

        // Both hero hosts keep binding the raw model + render; the fallback lives inside
        // CarArtwork, so Now and the Car page share it (render-present path unchanged).
        var now = ReadSource("Windows", "src", "Hisingen.App", "Views", "NowPage.xaml.cs");
        var renderVehicle = Slice(now, "private void RenderVehicleImage(", "The rule is 2 DIP");
        StringAssert.Contains(renderVehicle, "VehicleRender.ModelName = show ? modelName : null;");
        StringAssert.Contains(renderVehicle, "VehicleRender.Image = show ? image : null;");

        var car = ReadSource("Windows", "src", "Hisingen.App", "Views", "CarPage.xaml.cs");
        var showHero = Slice(car, "private void ShowHeroImage()", "The view choice appears whenever");
        StringAssert.Contains(showHero, "CarPicture.ModelName = model;");
        StringAssert.Contains(showHero, "CarPicture.Image = image;");
    }

    // ---------------------------------------------------------------- Schematic stretch

    [TestMethod]
    public void OpeningsSchematicStretchesUniformToCardWidthOnBothPages()
    {
        var nowPage = AppSource("Views/NowPage.xaml.cs");
        var schematic = Slice(
            nowPage, "private UIElement OpeningsSchematic", "private Border OpeningChip");
        StringAssert.Contains(schematic, "Stretch = Stretch.Uniform");
        StringAssert.Contains(schematic, "HorizontalAlignment = HorizontalAlignment.Stretch");
        StringAssert.Contains(schematic, "Width = 260");
        StringAssert.Contains(schematic, "Height = 92");
        Assert.IsFalse(schematic.Contains("MaxWidth = 340", StringComparison.Ordinal),
            "The Now schematic is capped below card width again.");
        Assert.IsFalse(
            schematic.Contains("HorizontalAlignment = HorizontalAlignment.Center", StringComparison.Ordinal),
            "The Now schematic is centred at a capped width again.");

        var xaml = AppSource("Views/CarPage.xaml");
        var start = xaml.IndexOf("DoorsSchematicVisibility", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "The doors schematic left the Car page.");
        var carSchematic = xaml[start..xaml.IndexOf("TyreSensorNote", start, StringComparison.Ordinal)];
        Assert.AreEqual(
            4,
            CountOccurrences(carSchematic, "<Viewbox Stretch=\"Uniform\" StretchDirection=\"Both\" HorizontalAlignment=\"Stretch\">"),
            "Every Car schematic drawing (Polestar 2/3/4 and utility) must stretch Uniform in both directions to the section width (live136: the DownOnly default capped the scale at the 260 canvas inside a wider card slot and distorted the drawing at every size).");
        StringAssert.Contains(carSchematic, "Width=\"260\"");
        StringAssert.Contains(carSchematic, "Height=\"92\"");
        Assert.IsFalse(
            carSchematic.Contains("HorizontalAlignment=\"Left\"", StringComparison.Ordinal),
            "A Car schematic canvas is pinned at 260 wide again.");
    }

    // ---------------------------------------------------------------- Compact card wrap

    [TestMethod]
    public void CompactCardStateAndReasonWrapToTwoLines()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        var card = Slice(panel, "private CompactControlCardParts BuildControlCard(", "A compact card uses the same projected state");

        Assert.AreEqual(2, CountOccurrences(card, "MaxLines = 2"),
            "Exactly the state and foot (reason) text blocks wrap to two lines.");
        Assert.AreEqual(2, CountOccurrences(card, "TextWrapping = TextWrapping.Wrap"));
        Assert.AreEqual(3, CountOccurrences(card, "TextTrimming = TextTrimming.CharacterEllipsis"),
            "Title, state and foot all trim; the wrapped state/foot trim only beyond two lines.");
        Assert.AreEqual(1, CountOccurrences(card, "TextWrapping = TextWrapping.NoWrap"),
            "Only the short control title stays single-line.");

        // Fixed card heights and the D2 bottom inset are untouched by the wrap change.
        StringAssert.Contains(card, "MinHeight = 112");
        StringAssert.Contains(card, "Height = 112");
        var density = Slice(panel, "private void ApplyContentDensity()", "private void OnTrayActionsOpening(");
        StringAssert.Contains(density, "PanelScrollContent.Margin = new Thickness(0, 0, 0, padding);");
        StringAssert.Contains(density, "card.Button.Height = cardHeight;");
    }

    // ---------------------------------------------------------------- Stale banner gate

    [TestMethod]
    public void StaleShellNoticeIsGatedToTheHostedSignInSurfaceOnly()
    {
        // Pure policy: suppressing the stale notice leaves the other kinds alone.
        Assert.AreEqual(ShellNoticeKind.None,
            ShellNoticePolicy.Choose(true, true, false, true, false, suppressStaleReading: true));
        Assert.AreEqual(ShellNoticeKind.SignInExpired,
            ShellNoticePolicy.Choose(true, false, false, true, false, suppressStaleReading: true));
        Assert.AreEqual(ShellNoticeKind.RetainedData,
            ShellNoticePolicy.Choose(true, true, true, true, false, suppressStaleReading: true));

        var host = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.Presentation.cs");
        var surface = Slice(host, "private bool SignInSurfaceShowing", "Hides a showing stale-reading banner");
        StringAssert.Contains(surface, "onboardingActive");
        StringAssert.Contains(surface, "OnboardingHost.Visibility == Visibility.Visible");
        StringAssert.Contains(surface, "OnboardingHost.Content is not null");

        var apply = Slice(host, "private void ApplyShellNotice(ShellSnapshot snapshot)", "private void OnShellNoticeDismissed()");
        StringAssert.Contains(apply, "suppressStaleReading: SignInSurfaceShowing");
        Assert.IsFalse(apply.Contains("ShellNoticeKind.None", StringComparison.Ordinal),
            "The blanket onboarding suppression is back; only the stale kind is gated now.");

        var hide = Slice(host, "private void HideStaleShellNoticeForSignInSurface()", "private void ApplyShellNotice(");
        StringAssert.Contains(hide, "shellNoticeKey == \"stale\"");

        // Entering the surface hides a frozen stale banner immediately, on every entry path.
        var onboarding = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.Onboarding.cs");
        Assert.AreEqual(2, CountOccurrences(onboarding, "HideStaleShellNoticeForSignInSurface();"));
        var signIn = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.SignIn.cs");
        Assert.AreEqual(1, CountOccurrences(signIn, "HideStaleShellNoticeForSignInSurface();"));
    }

    private static int CountOccurrences(string source, string marker)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += marker.Length;
        }

        return count;
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing source marker: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker: {endMarker}");
        return source[start..end];
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var roots = new System.Collections.Generic.List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
