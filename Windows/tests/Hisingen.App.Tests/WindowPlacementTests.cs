using Hisingen.App.Platform;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Multi-monitor, DPI and taskbar placement cases as pure geometry: the build machine has one
/// monitor, so these are the evidence for layouts it cannot show.
/// </summary>
[TestClass]
public sealed class WindowPlacementTests
{
    // Primary 4K at 150% with a bottom taskbar, a 1080p display to its left at 100%.
    private static readonly ShellRect Primary = new(0, 0, 3840, 2088);
    private static readonly ShellRect Left = new(-1920, 0, 1920, 1040);

    [TestMethod]
    public void SavedMainWindowFrameSurvivesThePreferenceStore()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-frame-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            foreach (var frame in new[] { "1,2,1100,720", "-1800,40,1650,1080,144", "10,20,1650,1080,144,1" })
            {
                store.Set(PreferenceKeys.MainWindowFrame, frame);
                Assert.AreEqual(frame, store.Get(PreferenceKeys.MainWindowFrame));
            }

            store.Set(PreferenceKeys.MainWindowFrame, "1,2,1100,720,nope");
            Assert.AreEqual(string.Empty, store.Get(PreferenceKeys.MainWindowFrame));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [TestMethod]
    public void FrameTextRoundTripsAndReadsOlderValues()
    {
        var maximized = new SavedWindowFrame(new ShellRect(-1800, 40, 1100, 720), 96, true);
        Assert.IsTrue(WindowGeometry.TryParseFrame(WindowGeometry.FormatFrame(maximized), out var read));
        Assert.AreEqual(maximized, read);

        Assert.IsTrue(WindowGeometry.TryParseFrame("5,6,1100,720", out read));
        Assert.AreEqual(new SavedWindowFrame(new ShellRect(5, 6, 1100, 720), 0, false), read);

        foreach (var junk in new[] { null, "", "1,2,3", "1,2,0,720", "a,b,c,d", "1,2,3,4,5,1,7" })
        {
            Assert.IsFalse(WindowGeometry.TryParseFrame(junk, out _), junk);
        }
    }

    [TestMethod]
    public void RestoreAfterTheSavedMonitorIsGoneLandsOnTheSurvivingOne()
    {
        var saved = new ShellRect(-1700, 100, 1100, 720);
        Assert.IsFalse(MainWindow.NeedsRelocation(saved, new[] { Primary, Left }));
        Assert.IsTrue(MainWindow.NeedsRelocation(saved, new[] { Primary }));

        var restored = ShellViewModel.ResolveInitialBounds(
            Primary, 144, MainWindow.ScaleSavedFrameForDpi(saved, 96, 144));
        Assert.AreEqual(new ShellRect(0, 100, 1650, 1080), restored);
    }

    [TestMethod]
    public void TitleBarMustBeReachableOnSomeMonitor()
    {
        // Lots of overlap, but the title bar is above the only screen.
        Assert.IsTrue(MainWindow.NeedsRelocation(new ShellRect(100, -600, 1100, 1400), new[] { Primary }));
        // Stacked monitors: the title bar sits on the upper one.
        var upper = new ShellRect(0, -1080, 1920, 1040);
        Assert.IsFalse(MainWindow.NeedsRelocation(new ShellRect(100, -600, 1100, 1400), new[] { Primary, upper }));
        // The invisible resize border may sit a few pixels above the work area.
        Assert.IsFalse(MainWindow.NeedsRelocation(new ShellRect(100, -8, 1100, 720), new[] { Primary }));
        Assert.IsFalse(MainWindow.NeedsRelocation(new ShellRect(100, 100, 1100, 720), []));
    }

    [TestMethod]
    public void ASavedFrameThatFilledASmallMonitorKeepsItsPlace()
    {
        // 1366x768 at 150%: the 720x560 DIP minimum is taller than the work area.
        var small = new ShellRect(0, 0, 1366, 720);
        var saved = new ShellRect(100, 0, 1200, 720);
        Assert.AreEqual(saved, ShellViewModel.ResolveInitialBounds(small, 144, saved));
    }

    [TestMethod]
    public void AutoHiddenTaskbarOnEveryEdgeKeepsThePanelBesideItsIcon()
    {
        // Auto-hide leaves the work area equal to the monitor, so the icon is inside it.
        var screen = new ShellRect(0, 0, 1920, 1080);
        Assert.AreEqual(new ShellRect(1400, 414, 440, 620), Panel(1600, 1040, screen));
        Assert.AreEqual(new ShellRect(1400, 54, 440, 620), Panel(1600, 8, screen));
        Assert.AreEqual(new ShellRect(46, 110, 440, 620), Panel(0, 400, screen));
        Assert.AreEqual(new ShellRect(1434, 110, 440, 620), Panel(1880, 400, screen));

        static ShellRect Panel(int x, int y, ShellRect work) => ShellViewModel.CompactBounds(
            new ShellPoint(x + 20, y + 20), new ShellRect(x, y, 40, 32 + 8), work, 96);
    }

    [TestMethod]
    public void PanelStaysOnTheIconsMonitorAtItsScale()
    {
        // Tray on a left-hand 100% monitor, negative coordinates.
        var bounds = ShellViewModel.CompactBounds(
            new ShellPoint(-200, 1060), new ShellRect(-220, 1040, 40, 40), Left, 96);
        Assert.AreEqual(new ShellRect(-440, 414, 440, 620), bounds);

        // The same panel on the 150% primary.
        bounds = ShellViewModel.CompactBounds(
            new ShellPoint(3600, 2124), new ShellRect(3580, 2088, 40, 72), Primary, 144);
        Assert.AreEqual(new ShellRect(3180, 1152, 660, 930), bounds);
    }

    [TestMethod]
    public void ChargingPanelKeepsItsDipSizeAndDefaultCornerPerMonitor()
    {
        Assert.AreEqual(new ShellRect(10, 20, 320, 180), WindowGeometry.FloatingFrame(10, 20, 96));
        Assert.AreEqual(new ShellRect(10, 20, 480, 270), WindowGeometry.FloatingFrame(10, 20, 144));
        Assert.AreEqual(new ShellRect(10, 20, 320, 180), WindowGeometry.FloatingFrame(10, 20, 0));
        Assert.AreEqual(new ShellRect(3336, 1794, 480, 270),
            WindowGeometry.DefaultFloatingFrame(Primary, 144));
        Assert.AreEqual(new ShellRect(-336, 844, 320, 180),
            WindowGeometry.DefaultFloatingFrame(Left, 96));
    }

    [TestMethod]
    public void PanelReturnsTheMainWindowOnlyWhenItWasOnScreen()
    {
        var policy = new CompactReturnPolicy();
        policy.CompactOpened(expandedOnScreen: false);
        Assert.IsFalse(policy.Take(), "Closed to the tray or minimized stays that way.");

        policy.CompactOpened(expandedOnScreen: true);
        policy.CompactOpened(expandedOnScreen: false);
        Assert.IsTrue(policy.Take());
        Assert.IsFalse(policy.Take());

        policy.CompactOpened(expandedOnScreen: true);
        policy.Reset();
        Assert.IsFalse(policy.Take());
    }

    [TestMethod]
    public void CloseToTrayLeavesNothingShowing()
    {
        var shell = new ShellViewModel();
        shell.OpenExpanded();
        Assert.IsTrue(shell.NotifyExpandedHidden());
        Assert.AreEqual(ShellSurface.Hidden, shell.Surface);

        shell.OpenCompact();
        Assert.IsFalse(shell.NotifyExpandedHidden(), "The panel is not the expanded window.");
        Assert.IsTrue(shell.CompactVisible);
    }

    [TestMethod]
    public void TrayClickThatDismissedThePanelDoesNotReopenItAfterTheDoubleClickDefer()
    {
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var shell = new ShellViewModel(() => now);
        shell.OpenCompact();

        // Mouse down on the tray takes focus; the button comes up 100 ms later; the toggle
        // runs after the 500 ms double-click interval.
        shell.OnFocusLost();
        var clicked = now.AddMilliseconds(100);
        shell.RestoreExpanded();
        now = now.AddMilliseconds(600);

        Assert.IsFalse(shell.Toggle(clicked));
        Assert.IsTrue(shell.ExpandedVisible);
        Assert.IsTrue(shell.Toggle(now), "A later click opens the panel again.");
        Assert.IsTrue(shell.CompactVisible);
    }

    [TestMethod]
    public void DisplayAndWorkAreaChangesAreRecognised()
    {
        Assert.IsTrue(MainWindow.IsDisplayChangeMessage(0x007E, 0));
        Assert.IsTrue(MainWindow.IsDisplayChangeMessage(0x001A, 0x002F));
        Assert.IsFalse(MainWindow.IsDisplayChangeMessage(0x001A, 0));
        Assert.IsFalse(MainWindow.IsDisplayChangeMessage(0x0024, 0x002F));
    }
}
