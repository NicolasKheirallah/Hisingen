using System;
using System.IO;
using System.Text.RegularExpressions;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.UI;

namespace Hisingen.App.Tests;

/// <summary>
/// Regressions from the Plan, Log, Settings, compact panel and onboarding design review: live
/// accent text contrast, theme-aware brush fallbacks, switch hit target, Enter and Escape on the
/// sign-in page, and fingerprint literals that are not copy.
/// </summary>
[TestClass]
public sealed class UiReviewRegressionTests
{
    private static readonly ThemeFallbackContext Light =
        new(false, false, Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 0, 120, 215));

    private static readonly ThemeFallbackContext Dark =
        new(true, false, Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 26, 235, 255));

    [TestMethod]
    public void LiveTextFallbackReadsOnCanvasAndStudioInLightAndDark()
    {
        foreach (var context in new[] { Light, Dark })
        {
            var text = ThemeFallbackColors.ForKey("HisingenLiveTextBrush", context);
            foreach (var surface in new[] { "HisingenCanvasBrush", "HisingenStudioBrush" })
            {
                var ratio = Contrast(text, ThemeFallbackColors.ForKey(surface, context));
                Assert.IsTrue(ratio >= 4.5, $"{(context.Dark ? "dark" : "light")} on {surface}: {ratio:0.00}");
            }
        }
    }

    [TestMethod]
    public void LiveAccentAloneIsTooFaintForLightTextButLiveTextIsNot()
    {
        var accent = ThemeFallbackColors.ForKey("HisingenLiveBrush", Light);
        Assert.IsTrue(Contrast(accent, Color.FromArgb(255, 255, 255, 255)) < 4.5);
        Assert.AreNotEqual(accent, ThemeFallbackColors.ForKey("HisingenLiveTextBrush", Light));
    }

    [TestMethod]
    public void LiveTextFallbackFollowsSystemTextInHighContrast()
    {
        var hc = new ThemeFallbackContext(true, true, Dark.Window, Dark.WindowText, Dark.Highlight);
        Assert.AreEqual(hc.WindowText, ThemeFallbackColors.ForKey("HisingenLiveTextBrush", hc));
    }

    [TestMethod]
    public void ThemeServiceDarkensLiveAccentUntilItReadsAndLeavesReadableAccentAlone()
    {
        var canvas = ThemeRgb.FromHex("#FFFFFF");
        var studio = ThemeRgb.FromHex("#EFEFEF");
        var ink = ThemeRgb.FromHex("#000000");
        var amber = ThemeRgb.FromHex("#B5770F");
        var text = ThemeService.ReaderLiveText(amber, ink, canvas, studio);
        Assert.IsTrue(ThemeContrast.IsReadable(text, canvas));
        Assert.IsTrue(ThemeContrast.IsReadable(text, studio));

        var darkCanvas = ThemeRgb.FromHex("#000000");
        var darkStudio = ThemeRgb.FromHex("#1A1A1A");
        var darkAmber = ThemeRgb.FromHex("#E8A93A");
        Assert.AreEqual(
            darkAmber,
            ThemeService.ReaderLiveText(darkAmber, ThemeRgb.FromHex("#FFFFFF"), darkCanvas, darkStudio));
    }

    [TestMethod]
    public void LiveTextBrushIsDefinedInAllThreeThemeDictionariesAndTheServiceKeyList()
    {
        var xaml = Read("Themes/HisingenStyles.xaml");
        Assert.AreEqual(3, Regex.Matches(xaml, "x:Key=\"HisingenLiveTextBrush\"").Count);
        Assert.IsTrue(ThemeFallbackColors.IsPaletteKey("HisingenLiveTextBrush"));
        CollectionAssert.Contains(new System.Collections.Generic.List<string>(ThemeService.ResourceKeys), ThemeService.LiveTextKey);
    }

    [TestMethod]
    public void CompactPanelBrushFallbacksUseTheThemeFallbackColours()
    {
        var source = Read("Views/CompactPanelWindow.xaml.cs");
        Assert.IsFalse(Regex.IsMatch(source, @"Colors\.(Black|Gray|Goldenrod)"));
        StringAssert.Contains(source, "ThemeFallbackColors.Brush(key)");
    }

    [TestMethod]
    public void SettingsSwitchTemplateKeepsA32PixelHitTarget()
    {
        var xaml = Read("Views/SettingsPage.xaml");
        Assert.IsTrue(Regex.IsMatch(xaml, "x:Name=\"Root\" Background=\"Transparent\" MinHeight=\"32\""));
    }

    [TestMethod]
    public void SignInEntryFieldsSubmitOnEnterAndEscapeCancelsAPendingSignIn()
    {
        var code = Read("Views/SignInPage.xaml.cs");
        foreach (var field in new[] { "VolvoClientIdBox", "VolvoClientSecretBox", "VolvoApiKeyBox", "CallbackPasteBox", "PolestarVinBox" })
        {
            StringAssert.Contains(code, field + ".KeyDown +=");
        }

        Assert.IsTrue(Regex.IsMatch(code, @"viewModel\.IsWaiting\)\s*\{[^}]*OnDisconnectClick"));
    }

    [TestMethod]
    public void FingerprintAndFaultStageLiteralsAreNotEnglishWords()
    {
        StringAssert.DoesNotMatch(Read("Views/ContentFingerprint.cs"), new Regex("\"null;\""));
        StringAssert.DoesNotMatch(Read("Views/PlanPage.xaml.cs"), new Regex("FireAndForget\\(\"dispatch\""));
        StringAssert.DoesNotMatch(Read("Platform/CliEntryPoint.cs"), new Regex("FireAndForget\\(\"dispatch\""));
    }

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(RepositoryRoot(), "Windows", "src", "Hisingen.App", relative));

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

    private static string RepositoryRoot()
    {
        foreach (var start in new[] { Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"), AppContext.BaseDirectory })
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
