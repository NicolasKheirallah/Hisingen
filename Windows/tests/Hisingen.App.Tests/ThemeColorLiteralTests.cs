using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Hisingen.App.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.UI;

namespace Hisingen.App.Tests;

/// <summary>
/// Dark theme and High Contrast correctness for colour. UI chrome takes its colour from the
/// theme dictionaries (Light, Dark, HighContrast) or from <see cref="ThemeFallbackColors"/>,
/// which mirrors them. A literal colour in view code ignores the theme, so new ones fail here
/// unless the file is on the allowlist with a reason.
/// </summary>
[TestClass]
public sealed class ThemeColorLiteralTests
{
    private static readonly Color Window = Color.FromArgb(255, 0, 0, 0);
    private static readonly Color WindowText = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Highlight = Color.FromArgb(255, 0x1A, 0xEB, 0xFF);

    // Files allowed to hold colour literals, with the reason. Paths are relative to src/Hisingen.App.
    private static readonly Dictionary<string, string> LiteralAllowlist = new(StringComparer.Ordinal)
    {
        ["Platform/ThemeFallbackColors.cs"] = "Mirrors the Light, Dark and HighContrast dictionaries.",
        ["Platform/ThemeService.cs"] = "Owns the live palette and writes it into the resources.",
        ["Platform/ThemeSelection.cs"] = "Theme token resolution for the saved custom theme.",
        ["Views/Settings/CustomThemeSection.cs"] = "Colour picker editing the user's custom theme tokens.",
        ["Views/Settings/ThemeDefinitionStore.cs"] = "Persists the user's custom theme colours."
    };

    // Named colours (Colors.Black, Colors.Gray, ...) used as the unknown-key argument of a brush
    // look-up. Palette keys never reach them: ThemeFallbackColors answers first.
    private static readonly Dictionary<string, string> NamedColourAllowlist = new(StringComparer.Ordinal)
    {
        ["Views/NowPage.xaml.cs"] = "BrushFor look-ups; palette keys resolve through ThemeFallbackColors.",
        ["Views/NowChargingCard.xaml.cs"] = "Brush look-ups; palette keys resolve through ThemeFallbackColors.",
        ["Views/HomeChargerCard.xaml.cs"] = "Charger card summary text; owned by the charger card work."
    };

    private static readonly Regex[] LiteralPatterns =
    {
        new(@"Color\.FromArgb\(\s*(?!0\s*,\s*0\s*,\s*0\s*,\s*0\s*\))", RegexOptions.Compiled),
        new(@"\bColorHelper\b", RegexOptions.Compiled),
        new(@"ThemeRgb\.FromHex\(", RegexOptions.Compiled)
    };

    private static readonly Regex NamedColour = new(
        @"\bColors\.(?!Transparent\b)[A-Z]\w+", RegexOptions.Compiled);

    [TestMethod]
    public void ViewAndPlatformCodeHasNoColourLiteralsOutsideTheAllowlist()
    {
        var root = Path.Combine(RepositoryRoot(), "Windows", "src", "Hisingen.App");
        var offenders = new List<string>();
        foreach (var file in SourceFiles(root))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var text = File.ReadAllLines(file);
            for (var index = 0; index < text.Length; index++)
            {
                var line = text[index];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!LiteralAllowlist.ContainsKey(relative) && LiteralPatterns.Any(p => p.IsMatch(line)))
                {
                    offenders.Add($"{relative}:{index + 1}: {line.Trim()}");
                }

                if (!LiteralAllowlist.ContainsKey(relative)
                    && !NamedColourAllowlist.ContainsKey(relative)
                    && NamedColour.IsMatch(line))
                {
                    offenders.Add($"{relative}:{index + 1}: {line.Trim()}");
                }
            }
        }

        Assert.AreEqual(
            0,
            offenders.Count,
            "Use a Hisingen*Brush theme resource or ThemeFallbackColors instead of a colour literal:\n"
            + string.Join("\n", offenders));
    }

    [TestMethod]
    public void NoGreyFallbackLiteralRemains()
    {
        var root = Path.Combine(RepositoryRoot(), "Windows", "src", "Hisingen.App");
        var hits = SourceFiles(root)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"102,\s*102,\s*102"))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();
        Assert.AreEqual(0, hits.Count, string.Join(", ", hits));
    }

    [TestMethod]
    public void HighContrastFallbacksResolveThroughSystemColours()
    {
        var context = new ThemeFallbackContext(true, true, Window, WindowText, Highlight);
        Assert.AreEqual(Window, ThemeFallbackColors.ForKey("HisingenCanvasBrush", context));
        Assert.AreEqual(WindowText, ThemeFallbackColors.ForKey("HisingenInkBrush", context));
        Assert.AreEqual(WindowText, ThemeFallbackColors.ForKey("HisingenMutedBrush", context));
        Assert.AreEqual(Highlight, ThemeFallbackColors.ForKey("HisingenLiveBrush", context));
        Assert.AreEqual(WindowText, ThemeFallbackColors.ForKey("HisingenWarningBrush", context));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TextFallbacksKeepFourPointFiveContrastOnTheCanvas(bool dark)
    {
        var context = new ThemeFallbackContext(dark, false, Window, WindowText, Highlight);
        var canvas = ThemeFallbackColors.ForKey("HisingenCanvasBrush", context);
        foreach (var key in new[]
                 {
                     "HisingenInkBrush", "HisingenMutedBrush", "HisingenWarningBrush", "HisingenCriticalBrush"
                 })
        {
            var ratio = Contrast(ThemeFallbackColors.ForKey(key, context), canvas);
            Assert.IsTrue(ratio >= 4.5, $"{key} {(dark ? "dark" : "light")} contrast {ratio:0.00}");
        }
    }

    [TestMethod]
    public void DarkAndLightFallbacksDiffer()
    {
        var light = new ThemeFallbackContext(false, false, Window, WindowText, Highlight);
        var dark = new ThemeFallbackContext(true, false, Window, WindowText, Highlight);
        foreach (var key in new[] { "HisingenCanvasBrush", "HisingenInkBrush", "HisingenMutedBrush", "HisingenLiveBrush" })
        {
            Assert.AreNotEqual(ThemeFallbackColors.ForKey(key, light), ThemeFallbackColors.ForKey(key, dark), key);
        }
    }

    [TestMethod]
    public void EveryFallbackPaletteKeyIsDefinedInAllThreeThemeDictionaries()
    {
        var xaml = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App", "Themes", "HisingenStyles.xaml"));
        foreach (var key in new[]
                 {
                     "HisingenCanvasBrush", "HisingenInkBrush", "HisingenStudioBrush", "HisingenLiveBrush",
                     "HisingenMutedBrush", "HisingenHairlineBrush", "HisingenLiveOnBrush", "HisingenLiveWashBrush",
                     "HisingenWarningBrush", "HisingenWarningWashBrush", "HisingenCriticalBrush"
                 })
        {
            Assert.IsTrue(ThemeFallbackColors.IsPaletteKey(key), key);
            Assert.AreEqual(3, Regex.Matches(xaml, $"x:Key=\"{key}\"").Count, key);
        }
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

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file =>
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                return !relative.StartsWith("obj/", StringComparison.Ordinal)
                    && !relative.StartsWith("bin/", StringComparison.Ordinal);
            });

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
