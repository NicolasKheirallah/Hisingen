using System;
using System.IO;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Live-observed consistency defects (AGENT 118): the Diagnostics provider line must use
/// the same connection outcome as the Accounts banner; the shell notice's age must refresh
/// with each projection like Now's FreshnessLine; a UIA SelectionItem Select() on a main
/// tab must activate the tab like a click even while Settings is showing; and the compact
/// panel root must announce the tab it is actually showing. The WinUI wiring has no seam
/// reachable from a test, so it is pinned by source assertion like the other app-layer
/// sites, with the pure derivations exercised directly.
/// </summary>
[TestClass]
public sealed class StatusConsistencyTests
{
    // D5: one connection truth for Accounts and Diagnostics

    [TestMethod]
    public void DiagnosticsConnectedFollowsTheAccountHealthOutcome()
    {
        Assert.IsTrue(DiagnosticsProviderStatus
            .FromAccountHealth("polestar", signedIn: true, new[] { SettingsAccountHealthState.Connected })
            .Connected);
        Assert.IsTrue(DiagnosticsProviderStatus
            .FromAccountHealth("polestar", signedIn: true, new[] { SettingsAccountHealthState.ReadOnly })
            .Connected);
        Assert.IsFalse(DiagnosticsProviderStatus
            .FromAccountHealth("polestar", signedIn: true, new[] { SettingsAccountHealthState.SignInRequired })
            .Connected);
        Assert.IsFalse(DiagnosticsProviderStatus
            .FromAccountHealth("polestar", signedIn: true, new[] { SettingsAccountHealthState.Unavailable })
            .Connected);
        Assert.IsFalse(DiagnosticsProviderStatus
            .FromAccountHealth("polestar", signedIn: false, Array.Empty<SettingsAccountHealthState>())
            .Connected);
    }

    [TestMethod]
    public void DiagnosticsLineKeepsTheConsistentVolvoLine()
    {
        var volvo = DiagnosticsProviderStatus.FromAccountHealth(
            "volvo", signedIn: true, new[] { SettingsAccountHealthState.Connected });

        Assert.AreEqual(new DiagnosticsProviderStatus("volvo", Connected: true, SignedIn: true), volvo);
    }

    [TestMethod]
    public void DiagnosticsSnapshotDerivesConnectedFromAccountHealthNotTheFleet()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.ShellSettings.cs");
        var snapshot = Slice(
            source,
            "private DiagnosticsSnapshot BuildDiagnosticsSnapshot()",
            "The reader's clock cycle");

        StringAssert.Contains(snapshot, "ReadSettingsAccountHealth");
        StringAssert.Contains(snapshot, "DiagnosticsProviderStatus.FromAccountHealth(");
        Assert.IsFalse(snapshot.Contains("discoveredVehicles.Any"),
            "Diagnostics Connected must not be derived from fleet discovery again.");
    }

    // D7: the stale banner ages with the projection, like FreshnessLine

    [TestMethod]
    public void AChangedAgeDetailIsAChangedNoticeContent()
    {
        var tenMinutes = NoticePresets.StaleReading("Reported 10 min ago");
        var seventeenMinutes = NoticePresets.StaleReading("Reported 17 min ago");

        Assert.AreNotEqual(tenMinutes, seventeenMinutes);
        Assert.AreEqual(tenMinutes, NoticePresets.StaleReading("Reported 10 min ago"));
        Assert.AreEqual(
            NoticePresets.RetainedData("Reported 1 h ago"),
            NoticePresets.RetainedData("Reported 1 h ago"));
    }

    [TestMethod]
    public void BannerRefreshesItsAgeInPlaceWithoutReplayingTheReveal()
    {
        var banner = ReadSource("Windows", "src", "Hisingen.App", "Views", "NoticeBanner.xaml.cs");
        var update = Slice(
            banner,
            "public void UpdateContent(NoticeContent content)",
            "private void ApplyContent(NoticeContent content)");
        var set = Slice(
            banner,
            "public void SetContent(NoticeContent content)",
            "public void UpdateContent(NoticeContent content)");

        StringAssert.Contains(update, "ApplyContent(content);");
        Assert.IsFalse(update.Contains("Reveal()"),
            "An age refresh must not replay the reveal animation.");
        StringAssert.Contains(set, "Reveal();");
    }

    [TestMethod]
    public void ShellNoticeHostRefreshesTheShowingNoticeFromFreshnessText()
    {
        var host = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.Presentation.cs");
        var apply = Slice(
            host,
            "private void ApplyShellNotice(ShellSnapshot snapshot)",
            "private void OnShellNoticeDismissed()");

        StringAssert.Contains(apply, "snapshot.Now.FreshnessText");
        StringAssert.Contains(apply, "shellNoticeContent != content");
        StringAssert.Contains(apply, "ShellNoticeBanner.UpdateContent(content);");
    }

    // D6: programmatic tab selection activates the tab like a click

    [TestMethod]
    public void MainTabPeerSelectsThenActivatesThroughTheHost()
    {
        var item = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "MainTabItem.cs");

        StringAssert.Contains(
            item, "class MainTabItemAutomationPeer : SelectorBarItemAutomationPeer, ISelectionItemProvider");
        StringAssert.Contains(item, "public new void Select()");
        StringAssert.Contains(item, "base.Select();");
        StringAssert.Contains(item, "item.SelectionRequested?.Invoke(item);");
        StringAssert.Contains(item, "public new void AddToSelection()");
        // Deselecting by automation never navigates away from a page.
        var remove = Slice(item, "public new void RemoveFromSelection()", "}");
        Assert.IsFalse(remove.Contains("SelectionRequested"),
            "RemoveFromSelection must not activate a page.");
    }

    [TestMethod]
    public void MainTabsAreMainTabItemsWiredToTheHostActivation()
    {
        var pages = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.Pages.cs");

        Assert.AreEqual(2, CountOccurrences(pages, "new MainTabItem"));
        Assert.AreEqual(2, CountOccurrences(pages, "SelectionRequested = OnTabAutomationSelected,"));

        var activation = Slice(
            pages,
            "private void OnTabAutomationSelected(SelectorBarItem item)",
            "private void OnSettingsButtonClick");
        StringAssert.Contains(activation, "if (suppressTabSelection");
        StringAssert.Contains(activation, "MainTabs.SelectedItem = item;");
        StringAssert.Contains(activation, "ShowPage(page, settings: false);");
    }

    // Compact panel root announces the tab it shows

    [TestMethod]
    public void PanelRootNameFollowsTheActiveTab()
    {
        Assert.AreEqual("Now", CompactPanelWindow.PanelRootNameFor(CompactTabContent.Now, null));
        Assert.AreEqual("Plan", CompactPanelWindow.PanelRootNameFor(CompactTabContent.Plan, null));
        Assert.AreEqual("Log", CompactPanelWindow.PanelRootNameFor(CompactTabContent.Log, null));
        Assert.AreEqual("Car", CompactPanelWindow.PanelRootNameFor(CompactTabContent.Car, null));
        Assert.AreEqual(
            "Road trip",
            CompactPanelWindow.PanelRootNameFor(CompactTabContent.Plan, "Road trip"));
        Assert.AreEqual("Now", CompactPanelWindow.PanelRootNameFor(CompactTabContent.Now, "  "));
    }

    [TestMethod]
    public void PanelRootNameIsRefreshedOnRenderNotFrozenAtNow()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");

        StringAssert.Contains(panel, "AutomationProperties.SetName(PanelRoot, PanelRootNameFor(");

        var render = Slice(panel, "private void Render()", "private void RenderHeader(");
        StringAssert.Contains(render, "UpdatePanelRootName();");

        var localize = Slice(
            panel,
            "private void LocalizeChrome()",
            "public void SetReducedMotion");
        StringAssert.Contains(localize, "UpdatePanelRootName();");
        Assert.IsFalse(localize.Contains("Tab.Now.Header"),
            "LocalizeChrome must not freeze the panel root name at the Now tab again.");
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
