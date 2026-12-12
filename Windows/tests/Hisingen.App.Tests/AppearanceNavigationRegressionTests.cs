using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Live136: applying Appearance in Settings exited Settings and landed on the tab selected
/// before Settings opened (Plan in one trial, Car in another) instead of staying on the
/// Appearance destination. The apply path runs OnSettingsPreferencesChanged (theme
/// re-apply plus any tab-bar rebuild), and ComposeTabBar restored the previously selected
/// tab even while Settings was the hosted surface; that selection surfacing after the
/// suppression lifts swaps PageHost out of Settings. These source pins hold both halves
/// of the fix: the rebuild never restores a tab over a hosted Settings page, and the
/// preferences-changed handler puts the same SettingsPage back if the hosted surface
/// changed underneath it.
/// </summary>
[TestClass]
public sealed class AppearanceNavigationRegressionTests
{
    [TestMethod]
    public void TabBarRebuildDoesNotRestoreATabOverHostedSettings()
    {
        var pages = ReadAppSource("MainWindow.Pages.cs");
        var compose = Slice(pages, "private void ComposeTabBar()", "below 620 DIP of header width");

        StringAssert.Contains(compose, "var settingsShowing = PageHost.Content is SettingsPage;");
        StringAssert.Contains(compose, "var previous = !settingsShowing");
        // The generic restore stays for the tab-hosted case.
        StringAssert.Contains(compose, "MainTabs.SelectedItem = tabPages.First(pair => ReferenceEquals(pair.Value, previous)).Key;");
    }

    [TestMethod]
    public void PreferencesChangedRestoresHostedSettingsAfterThemeApply()
    {
        var host = ReadAppSource("MainWindow.SettingsHost.cs");
        var handler = Slice(host, "private void OnSettingsPreferencesChanged()", "Host-owned services and action delegates");

        StringAssert.Contains(handler, "var settingsShowing = PageHost.Content is SettingsPage;");
        StringAssert.Contains(handler, "ApplyAppearancePreference();");
        StringAssert.Contains(handler, "ApplyTheme();");
        StringAssert.Contains(handler, "ReloadTabComposition();");
        StringAssert.Contains(handler,
            "if (settingsShowing && PageHost.Content is not SettingsPage && settingsPage is not null)");
        StringAssert.Contains(handler, "MainTabs.SelectedItem = null;");
        StringAssert.Contains(handler, "PageHost.Content = settingsPage;");
        StringAssert.Contains(handler, "SettingsUnderline.Opacity = 1;");
        // The restore runs before the settings-changed present, never instead of it.
        StringAssert.Contains(handler, "SettingsChanged?.Invoke();");
    }

    [TestMethod]
    public void APresentWithTheSameAccountContextDoesNotRebuildSettings()
    {
        var shown = new HashSet<string> { "a", "b" };

        // A present supplies a new set instance with the same members.
        Assert.IsFalse(MainWindow.SettingsContextChanged(true, shown, true, new HashSet<string> { "b", "a" }));
        Assert.IsTrue(MainWindow.SettingsContextChanged(true, shown, false, shown));
        Assert.IsTrue(MainWindow.SettingsContextChanged(true, shown, true, new HashSet<string> { "a" }));
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing source marker: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker after {startMarker}: {endMarker}");
        return source[start..end];
    }

    private static string ReadAppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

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
