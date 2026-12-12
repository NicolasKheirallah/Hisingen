using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Hisingen.App.Views.Car;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Car page design and UX review. The page has no live WinUI host in the unit run, so each fix
/// is pinned at the pure model seam or, for XAML and code-behind wiring, at the source the
/// compiler turns into the control tree.
/// </summary>
[TestClass]
public sealed class CarPageDesignReviewTests
{
    // ---------------------------------------------------------------- Keyboard and focus

    [TestMethod]
    public void HeroPictureIsAFocusableButtonNotAGrid()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var host = Slice(xaml, "x:Name=\"HeroPictureHost\"", "<artwork:CarArtwork x:Name=\"CarPicture\"");
        // A Grid takes no keyboard focus, so Enter and Space on the picture never fired. The
        // button owns focus, Click covers pointer, Enter and Space, and a drawing is disabled.
        StringAssert.Contains(xaml, "<Button\n                        x:Name=\"HeroPictureHost\"");
        StringAssert.Contains(host, "Click=\"HeroPictureClick\"");
        StringAssert.Contains(host, "IsEnabled=\"{x:Bind HasHeroPhoto, Mode=OneTime}\"");
        Assert.IsFalse(host.Contains("Tapped=", StringComparison.Ordinal), "Tapped is pointer-only.");
        Assert.IsFalse(host.Contains("KeyDown=", StringComparison.Ordinal), "Click already covers the keys.");

        var code = AppSource("Views/CarPage.xaml.cs");
        StringAssert.Contains(code, "private void HeroPictureClick(object sender, RoutedEventArgs e)");
        Assert.IsFalse(code.Contains("HeroPictureKeyDown", StringComparison.Ordinal));
        Assert.IsFalse(code.Contains("HeroPictureTapped", StringComparison.Ordinal));
    }

    [TestMethod]
    public void HeroPictureButtonStyleDrawsNoChromeAndKeepsAFocusVisual()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var style = Slice(xaml, "x:Key=\"CarHeroPictureButtonStyle\"", "x:Key=\"CarKvValueStyle\"");
        StringAssert.Contains(style, "UseSystemFocusVisuals");
        StringAssert.Contains(style, "<ContentPresenter");
        // Only theme resources and transparency: no colour literal in the style.
        Assert.IsFalse(
            System.Text.RegularExpressions.Regex.IsMatch(style, "#[0-9A-Fa-f]{6,8}\\b"),
            "The hero button style must not carry a colour literal.");
    }

    [TestMethod]
    public void ChoosingAnAngleWithinTheExteriorViewKeepsTheFocusedRadioButton()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var click = Slice(code, "private void HeroAngleClick(", "private IReadOnlyList<CarRender> GalleryRenders()");
        // Rebuilding the angle collection replaced the focused RadioButton and dropped the
        // keyboard out of the list; the group already shows the choice, so only a return from
        // the interior view redraws it.
        StringAssert.Contains(click, "var wasExterior = heroView == \"exterior\";");
        StringAssert.Contains(click, "if (!wasExterior)");
        var rebuild = click.IndexOf("RebuildHeroAngles();", StringComparison.Ordinal);
        var guard = click.IndexOf("if (!wasExterior)", StringComparison.Ordinal);
        Assert.IsTrue(rebuild > guard, "RebuildHeroAngles must sit inside the wasExterior guard.");
        Assert.AreEqual(1, CountOccurrences(click, "RebuildHeroAngles();"));
    }

    [TestMethod]
    public void RenderlessCarsHeroIsNamedByModelNotCalledAStudioRender()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var name = Slice(code, "public string HeroPictureAutomationName =>", "public string HeroPictureHelpText");
        StringAssert.Contains(name, "HasHeroPhoto");
        StringAssert.Contains(name, ": ModelNameText;");
    }

    // ---------------------------------------------------------------- Localisation

    [TestMethod]
    public void GroupHeadingsAreLocalisedWhileTheGroupKeyStaysStable()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        StringAssert.Contains(xaml, "Text=\"{x:Bind GroupHeadingText}\"");
        Assert.IsFalse(xaml.Contains("{Binding Group}", StringComparison.Ordinal),
            "The raw English group key must not be bound to the screen.");

        foreach (var group in CarInfoText.Groups)
        {
            // The text is the localisable heading for the stable key; without resources it
            // falls back to the key itself.
            Assert.AreEqual(group, CarInfoText.GroupHeading(group));
        }

        Assert.AreEqual("Custom", CarInfoText.GroupHeading("Custom"));
        Assert.AreEqual(string.Empty, CarInfoText.GroupHeading(null));

        var section = new CarInfoSection("tyres", "Tyres", "Access", Array.Empty<CarInfoReading>());
        Assert.AreEqual("Access", section.Group);
        Assert.AreEqual("Access", section.GroupHeadingText);

        var keys = ReadStringTable("car_page_strings.json");
        foreach (var key in new[]
                 {
                     "Car.Info.Group.Specifications", "Car.Info.Group.Access",
                     "Car.Info.Group.Service", "Car.Info.Group.Battery",
                     "Car.Filter.Specs", "Car.Filter.Status",
                     "Car.Info.Segment.Specs", "Car.Info.Segment.Status",
                     "Car.Info.AboutSection", "Car.Info.ServiceDue"
                 })
        {
            Assert.IsTrue(keys.ContainsKey(key), $"Missing shell string {key}.");
        }
    }

    [TestMethod]
    public void HandoverMaintenanceLabelsComeFromResourcesNotEnglishLiterals()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var rows = Slice(code, "private static IReadOnlyList<CarHandoverMaintenance> MaintenanceRows(", "private void ExportPassportClick(");
        foreach (var literal in new[] { "\"Service due\"", "\"Preferred workshop\"", "\"In-service date\"" })
        {
            // Only as the English fallback of a Text(...) lookup, never as the label itself.
            Assert.IsFalse(
                rows.Contains("CarHandoverMaintenance(" + literal, StringComparison.Ordinal)
                || rows.Contains("?? " + literal, StringComparison.Ordinal),
                $"{literal} is a bare literal in the handover rows.");
        }
    }

    // ---------------------------------------------------------------- Accessible names

    [TestMethod]
    public void InfoButtonIsNamedByItsSectionAndCarriesTheNoteAsHelp()
    {
        var section = new CarInfoSection(
            "timestamp-details", "Reading times", "Service", Array.Empty<CarInfoReading>())
        {
            InfoText = "Readings come from the car service. A missing reading is shown as not reported, never as zero."
        };
        var name = section.InfoButtonAutomationName;
        StringAssert.Contains(name, "Reading times");
        Assert.AreNotEqual(section.InfoText, name);
        Assert.IsTrue(name.Length < 60, "The button name is a label, not the note.");

        var xaml = AppSource("Views/CarPage.xaml");
        var button = Slice(xaml, "ToolTipService.ToolTip=\"{x:Bind InfoButtonAutomationName}\"", "<FontIcon Glyph=\"&#xE946;\" FontSize=\"16\" />");
        StringAssert.Contains(button, "AutomationProperties.Name=\"{x:Bind InfoButtonAutomationName}\"");
        StringAssert.Contains(button, "AutomationProperties.HelpText=\"{x:Bind InfoText}\"");
    }

    [TestMethod]
    public void SignalHistoryIsOneNamedDrawingNotTwentyAccessibleBars()
    {
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var section = new CarInfoSection("connectivity", "Connectivity", "Access", Array.Empty<CarInfoReading>())
        {
            ConnectivitySamples =
            [
                new CarConnectivitySample(now.AddMinutes(-10), 2, null),
                new CarConnectivitySample(now, 4, null)
            ]
        };
        StringAssert.Contains(section.SignalChartAutomationName, "Signal history");
        StringAssert.Contains(section.SignalChartAutomationName, "4/4");
        StringAssert.Contains(
            new CarInfoSection("connectivity", "Connectivity", "Access", Array.Empty<CarInfoReading>())
                .SignalChartAutomationName,
            "Signal history");

        var xaml = AppSource("Views/CarPage.xaml");
        var chart = Slice(xaml, "AutomationProperties.Name=\"{x:Bind SignalChartAutomationName}\"", "x:DataType=\"car:CarCommandCard\"");
        StringAssert.Contains(chart, "AutomationProperties.AccessibilityView=\"Raw\"");
        Assert.IsFalse(chart.Contains("AutomationProperties.Name=\"{x:Bind AutomationName}\"", StringComparison.Ordinal),
            "Each bar was its own accessible stop.");
    }

    [TestMethod]
    public void ActionOutcomeLinesAreLiveRegions()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var report = Slice(xaml, "x:Name=\"ReportNotice\"", "<!-- Freshness is named");
        StringAssert.Contains(report, "AutomationProperties.LiveSetting=\"Polite\"");
        var feedback = Slice(xaml, "x:Name=\"CommandFeedback\"", "<!-- Sections in the order");
        StringAssert.Contains(feedback, "AutomationProperties.LiveSetting=\"Polite\"");
        var loading = Slice(xaml, "<ProgressRing", "/>");
        StringAssert.Contains(loading, "AutomationProperties.AccessibilityView=\"Raw\"");
    }

    // ---------------------------------------------------------------- Transient state

    [TestMethod]
    public void ActionOutcomeClearsItselfAfterItsLifetime()
    {
        Assert.IsTrue(
            Hisingen.App.Views.CarPage.NoticeLifetime >= TimeSpan.FromSeconds(6)
            && Hisingen.App.Views.CarPage.NoticeLifetime <= TimeSpan.FromSeconds(30),
            "Long enough to read and to hear, short enough not to outlive the action.");

        var code = AppSource("Views/CarPage.xaml.cs");
        var refresh = Slice(code, "private void Refresh()", "private void OnCardContentLoaded(");
        StringAssert.Contains(refresh, "ArmNoticeExpiry();");
        var expiry = Slice(code, "private void ArmNoticeExpiry()", "private void OnCardContentLoaded(");
        StringAssert.Contains(expiry, "reportNoticeText = string.Empty;");
        StringAssert.Contains(expiry, "noticeTimer.Stop();");
        StringAssert.Contains(code, "Unloaded += (_, _) => noticeTimer?.Stop();");
    }

    // ---------------------------------------------------------------- Theme

    [TestMethod]
    public void HeroOutlineInkIsAThemeResourceNotASnapshotBrush()
    {
        var artwork = AppSource("Views/Controls/CarArtwork.cs");
        Assert.IsFalse(
            artwork.Contains("Application.Current.Resources[\"HisingenMutedBrush\"]", StringComparison.Ordinal),
            "A brush read once goes stale at the first theme change and is null before the palette is applied.");
        StringAssert.Contains(artwork, "{ThemeResource HisingenMutedBrush}");
        StringAssert.Contains(artwork, "ThemeFallbackColors.Brush(\"HisingenMutedBrush\")");
        var draw = Slice(artwork, "private void DrawOutline()", "private const string OutlineShapeMarkup");
        StringAssert.Contains(draw, "OutlineShape(geometry)");
    }

    // ---------------------------------------------------------------- Helpers

    private static System.Collections.Generic.Dictionary<string, string> ReadStringTable(string name)
    {
        var path = Path.Combine(RepositoryRoot(), "Windows", "scripts", "shell-strings", name);
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(
                   File.ReadAllText(path))
               ?? [];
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
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker: {endMarker}");
        return source[start..end];
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)))
        .Replace("\r\n", "\n", StringComparison.Ordinal);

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
