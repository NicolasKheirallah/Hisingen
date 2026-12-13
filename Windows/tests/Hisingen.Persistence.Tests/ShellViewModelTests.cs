using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ShellViewModelTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan StaleWindow = TimeSpan.FromMilliseconds(300);
    private DateTimeOffset now;

    [TestInitialize]
    public void SetUp() => now = Start;

    [TestMethod]
    public void AFreshShellHasNoSurfaceActivationOrMotionPreference()
    {
        var shell = Shell();

        Assert.IsFalse(shell.CompactVisible);
        Assert.IsFalse(shell.ExpandedVisible);
        Assert.AreEqual(ShellSurface.Hidden, shell.Surface);
        Assert.IsNull(shell.LastActivation);
        Assert.IsFalse(shell.ReducedMotion);
    }

    [TestMethod]
    public void OpenCompactShowsOnlyCompactAndRecordsActivation()
    {
        var shell = Shell();

        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.CompactVisible);
        Assert.IsFalse(shell.ExpandedVisible);
        Assert.AreEqual(ShellSurface.Compact, shell.Surface);
        Assert.AreEqual<DateTimeOffset?>(Start, shell.LastActivation);
    }

    [TestMethod]
    public void OpenExpandedReplacesCompactAndUpdatesActivation()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        Advance(TimeSpan.FromMinutes(1));

        Assert.IsTrue(shell.OpenExpanded());
        Assert.IsFalse(shell.CompactVisible);
        Assert.IsTrue(shell.ExpandedVisible);
        Assert.AreEqual(ShellSurface.Expanded, shell.Surface);
        Assert.AreEqual<DateTimeOffset?>(Start.AddMinutes(1), shell.LastActivation);
    }

    [TestMethod]
    public void RepeatingAnOpenOnTheActiveSurfaceChangesNothing()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        var compactActivation = shell.LastActivation;
        Advance(TimeSpan.FromMinutes(1));

        Assert.IsFalse(shell.OpenCompact());
        Assert.IsTrue(shell.CompactVisible);
        Assert.AreEqual(compactActivation, shell.LastActivation);

        Assert.IsTrue(shell.OpenExpanded());
        var expandedActivation = shell.LastActivation;
        Advance(TimeSpan.FromMinutes(1));
        Assert.IsFalse(shell.OpenExpanded());
        Assert.IsTrue(shell.ExpandedVisible);
        Assert.AreEqual(expandedActivation, shell.LastActivation);
    }

    [TestMethod]
    public void ToggleOpensFromHiddenClosesFromCompactAndMovesFromExpanded()
    {
        var shell = Shell();

        Assert.IsTrue(shell.Toggle());
        Assert.IsTrue(shell.CompactVisible);
        Assert.IsTrue(shell.Toggle());
        Assert.IsFalse(shell.CompactVisible);

        Advance(StaleWindow + TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(shell.OpenExpanded());
        Assert.IsTrue(shell.Toggle());
        Assert.IsTrue(shell.CompactVisible);
        Assert.IsFalse(shell.ExpandedVisible);
    }

    [TestMethod]
    public void CloseHidesWhicheverSurfaceIsVisibleAndIsIdempotent()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenExpanded());
        Assert.IsTrue(shell.Close());
        Assert.IsFalse(shell.ExpandedVisible);
        Assert.IsFalse(shell.Close());

        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.Close());
        Assert.IsFalse(shell.CompactVisible);
        Assert.AreEqual(ShellSurface.Hidden, shell.Surface);
    }

    [TestMethod]
    public void FocusLossAndEscapeCloseCompactOnly()
    {
        var shell = Shell();

        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.OnFocusLost());
        Assert.IsFalse(shell.CompactVisible);
        Assert.IsFalse(shell.OnEscape());

        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.OnEscape());
        Assert.IsFalse(shell.CompactVisible);

        Assert.IsTrue(shell.OpenExpanded());
        Assert.IsFalse(shell.OnFocusLost());
        Assert.IsFalse(shell.OnEscape());
        Assert.IsTrue(shell.ExpandedVisible);
    }

    [TestMethod]
    public void ATransientCloseSwallowsTheTrayClickThatCausedIt()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        Advance(TimeSpan.FromMilliseconds(40));

        Assert.IsTrue(shell.OnFocusLost());
        Assert.IsFalse(shell.Toggle());
        Assert.IsFalse(shell.CompactVisible);
        Assert.IsFalse(shell.ExpandedVisible);
    }

    [TestMethod]
    public void EscapeAlsoSuppressesAnImmediateToggle()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());

        Assert.IsTrue(shell.OnEscape());
        Assert.IsFalse(shell.Toggle());
        Assert.IsFalse(shell.CompactVisible);
    }

    [TestMethod]
    public void AfterTheStaleWindowAToggleReopensCompact()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.OnFocusLost());
        Assert.IsFalse(shell.Toggle());

        Advance(StaleWindow + TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(shell.Toggle());
        Assert.IsTrue(shell.CompactVisible);
    }

    [TestMethod]
    public void AnExplicitOpenOverridesTheTransientClickGuard()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        var first = shell.LastActivation;
        Assert.IsTrue(shell.OnFocusLost());
        Advance(TimeSpan.FromMilliseconds(10));

        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.CompactVisible);
        Assert.IsTrue(shell.LastActivation > first);
        Assert.IsTrue(shell.Toggle());
        Assert.IsFalse(shell.CompactVisible);
    }

    [TestMethod]
    public void ExplorerRestartClosesOnlyCompactAndClearsTheClickGuard()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.OnFocusLost());
        Assert.IsFalse(shell.Toggle());

        Assert.IsFalse(shell.RecreateTrayAfterExplorerRestart());
        Assert.IsTrue(shell.Toggle());
        Assert.IsTrue(shell.CompactVisible);

        Assert.IsTrue(shell.OpenExpanded());
        Assert.IsFalse(shell.RecreateTrayAfterExplorerRestart());
        Assert.IsTrue(shell.ExpandedVisible);
        Assert.IsFalse(shell.CompactVisible);
    }

    [TestMethod]
    public void ActivationHistorySurvivesCloseAndExplorerRestart()
    {
        var shell = Shell();
        Assert.IsTrue(shell.OpenCompact());
        var activated = shell.LastActivation;
        Advance(TimeSpan.FromMinutes(5));

        Assert.IsTrue(shell.Close());
        Assert.AreEqual(activated, shell.LastActivation);
        Assert.IsFalse(shell.RecreateTrayAfterExplorerRestart());
        Assert.AreEqual(activated, shell.LastActivation);
    }

    [TestMethod]
    public void ReducedMotionIsIndependentOfVisibility()
    {
        var shell = Shell();
        shell.ReducedMotion = true;

        Assert.IsTrue(shell.OpenCompact());
        Assert.IsTrue(shell.ReducedMotion);
        Assert.IsTrue(shell.OnFocusLost());
        Assert.IsTrue(shell.ReducedMotion);
        Assert.IsTrue(shell.OpenExpanded());
        Assert.IsTrue(shell.ReducedMotion);
        Assert.IsTrue(shell.Close());
        Assert.IsTrue(shell.ReducedMotion);

        shell.ReducedMotion = false;
        Assert.IsFalse(shell.ReducedMotion);
    }

    [TestMethod]
    public void CompactBoundsScaleWithDpiAndNeverLeaveTheWorkArea()
    {
        var area = new ShellRect(0, 0, 1920, 1032);
        var icon = new ShellRect(1600, 1032, 40, 24);
        var anchor = new ShellPoint(1620, 1044);

        Assert.AreEqual(new ShellRect(1400, 406, 440, 620),
            ShellViewModel.CompactBounds(anchor, icon, area, 96));
        Assert.AreEqual(new ShellRect(1260, 96, 660, 930),
            ShellViewModel.CompactBounds(anchor, icon, area, 144));
        Assert.AreEqual(new ShellRect(1040, 0, 880, 1032),
            ShellViewModel.CompactBounds(anchor, icon, area, 192));

        var small = new ShellRect(0, 0, 320, 200);
        Assert.AreEqual(new ShellRect(0, 0, 320, 200),
            ShellViewModel.CompactBounds(new ShellPoint(160, 210), new ShellRect(150, 200, 20, 10), small, 200));
    }

    [TestMethod]
    public void CompactBoundsFollowTopLeftAndRightTaskbars()
    {
        var width = 440;
        var height = 620;

        Assert.AreEqual(new ShellRect(1400, 54, width, height),
            ShellViewModel.CompactBounds(
                new ShellPoint(1620, 24), new ShellRect(1600, 0, 40, 48),
                new ShellRect(0, 48, 1920, 984), 96));
        Assert.AreEqual(new ShellRect(48, 110, width, height),
            ShellViewModel.CompactBounds(
                new ShellPoint(24, 420), new ShellRect(0, 400, 48, 40),
                new ShellRect(48, 0, 1152, 1056), 96));
        Assert.AreEqual(new ShellRect(712, 110, width, height),
            ShellViewModel.CompactBounds(
                new ShellPoint(1176, 420), new ShellRect(1152, 400, 48, 40),
                new ShellRect(0, 0, 1152, 1056), 96));
    }

    [TestMethod]
    public void ClampToWorkAreaShrinksOversizedAndOffscreenRectangles()
    {
        var area = new ShellRect(200, 200, 600, 400);

        // An oversized window takes the work area's size; it does not collapse to 0x0.
        Assert.AreEqual(new ShellRect(200, 200, 600, 400),
            ShellViewModel.ClampToWorkArea(new ShellRect(100, 50, 1000, 1000), area));
        Assert.AreEqual(new ShellRect(200, 200, 600, 400),
            ShellViewModel.ClampToWorkArea(new ShellRect(-400, -300, 3000, 2000), area));
        Assert.AreEqual(new ShellRect(780, 580, 20, 20),
            ShellViewModel.ClampToWorkArea(new ShellRect(5000, 5000, 20, 20), area));
        // Only a genuinely degenerate work area yields an empty rectangle.
        Assert.AreEqual(new ShellRect(200, 200, 0, 0),
            ShellViewModel.ClampToWorkArea(new ShellRect(0, 0, 10, 10), new ShellRect(area.X, area.Y, 0, 0)));
    }

    [TestMethod]
    public void DefaultBoundsAreCenteredAndDpiAware()
    {
        var area = new ShellRect(0, 0, 1920, 1032);

        Assert.AreEqual(new ShellRect(740, 412, 440, 620),
            ShellViewModel.DefaultCompactBounds(area, 96));
        Assert.AreEqual(new ShellRect(410, 156, 1100, 720),
            ShellViewModel.DefaultExpandedBounds(area, 96));
        Assert.AreEqual(new ShellRect(0, 0, 1920, 1032),
            ShellViewModel.DefaultExpandedBounds(area, 192));
    }

    [TestMethod]
    public void ResolveInitialBoundsUsesStandardPresetWhenNothingIsSaved()
    {
        var area = new ShellRect(0, 0, 1920, 1032);

        var bounds = ShellViewModel.ResolveInitialBounds(area, 96, null);

        Assert.AreEqual(new ShellRect(410, 156, 1100, 720), bounds);
        Assert.AreEqual(bounds, ShellViewModel.DefaultExpandedBounds(area, 96));
    }

    [TestMethod]
    public void ResolveInitialBoundsUpgradesTooSmallSavedBounds()
    {
        var area = new ShellRect(0, 0, 1920, 1032);
        var tinyLegacy = new ShellRect(30, 40, 660, 348);

        Assert.AreEqual(new ShellRect(410, 156, 1100, 720),
            ShellViewModel.ResolveInitialBounds(area, 96, tinyLegacy));

        // Below the threshold in either dimension is enough to reject a saved size.
        Assert.AreEqual(new ShellRect(410, 156, 1100, 720),
            ShellViewModel.ResolveInitialBounds(area, 96, new ShellRect(0, 0, 1200, 300)));
        // A height in the old 480-559 gap was accepted here and clamped up by the window's
        // enforced 560 minimum; the restore floor now rejects it up front.
        Assert.AreEqual(new ShellRect(410, 156, 1100, 720),
            ShellViewModel.ResolveInitialBounds(area, 96, new ShellRect(0, 0, 1200, 500)));
        Assert.AreEqual(new ShellRect(410, 156, 1100, 720),
            ShellViewModel.ResolveInitialBounds(area, 96, new ShellRect(0, 0, 500, 600)));
    }

    [TestMethod]
    public void ResolveInitialBoundsKeepsAReadableSavedSizeAndPosition()
    {
        var area = new ShellRect(0, 0, 1920, 1032);
        var saved = new ShellRect(120, 80, 1280, 800);

        Assert.AreEqual(saved, ShellViewModel.ResolveInitialBounds(area, 96, saved));
    }

    [TestMethod]
    public void ResolveInitialBoundsClampsOversizedSavedBoundsToTheWorkArea()
    {
        var area = new ShellRect(200, 200, 600, 400);

        var bounds = ShellViewModel.ResolveInitialBounds(
            area, 96, new ShellRect(-100, -50, 3000, 2000));

        Assert.AreEqual(new ShellRect(200, 200, 600, 400), bounds);
        Assert.AreEqual(ShellViewModel.MaximumWindowSize(area), (bounds.Width, bounds.Height));
        Assert.IsTrue(bounds.Width >= Math.Min(720, area.Width));
        Assert.IsTrue(bounds.Height >= Math.Min(560, area.Height));
    }

    [TestMethod]
    public void ResolveInitialBoundsScalesForSecondaryMonitorDpi()
    {
        var secondMonitor = new ShellRect(1920, 0, 2560, 1440);

        var standard = ShellViewModel.ResolveInitialBounds(secondMonitor, 192, null);
        Assert.AreEqual(new ShellRect(2100, 0, 2200, 1440), standard);

        // The wide preset exceeds the 2560x1440 monitor at 192 DPI, so it shrinks to fit.
        var wide = ShellViewModel.ResolveInitialBounds(secondMonitor, 192, null, ShellWindowPreset.Wide);
        Assert.AreEqual(new ShellRect(1920, 0, 2560, 1440), wide);

        // A size that is readable at 96 DPI is below the 192 DPI floor and must be replaced.
        Assert.AreEqual(standard,
            ShellViewModel.ResolveInitialBounds(secondMonitor, 192, new ShellRect(0, 0, 1100, 720)));
    }

    [TestMethod]
    public void ResolveInitialBoundsHandlesDegenerateAndTinyWorkAreas()
    {
        Assert.AreEqual(new ShellRect(30, 40, 0, 0),
            ShellViewModel.ResolveInitialBounds(new ShellRect(30, 40, 0, 0), 96, null));
        Assert.AreEqual(new ShellRect(-100, -200, 0, 0),
            ShellViewModel.ResolveInitialBounds(new ShellRect(-100, -200, -20, -30), 96, new ShellRect(0, 0, 1100, 720)));
        Assert.AreEqual(new ShellRect(5, 7, 200, 150),
            ShellViewModel.ResolveInitialBounds(new ShellRect(5, 7, 200, 150), 96, null));
        Assert.AreEqual(new ShellRect(5, 7, 200, 150),
            ShellViewModel.ResolveInitialBounds(new ShellRect(5, 7, 200, 150), 96, new ShellRect(0, 0, 3000, 2000)));
    }

    [TestMethod]
    public void FiveTabMinimumFitsEveryExpandedPreset()
    {
        Assert.AreEqual(660, ShellViewModel.FiveTabMinimumWidthDip);
        Assert.AreEqual(720, ShellViewModel.MinimumWindowWidthDip);
        // 560 is the height the window enforces via MINMAXINFO (MainWindow.MinimumHeightDip);
        // the restore floor must match it, or saved heights of 480-559 round-trip into an
        // OS clamp on the first frame.
        Assert.AreEqual(560, ShellViewModel.MinimumWindowHeightDip);
        Assert.AreEqual(1100, ShellViewModel.StandardWidthDip);
        Assert.AreEqual(1440, ShellViewModel.WideWidthDip);

        Assert.AreEqual((720, 560), ShellViewModel.MinimumWindowSize(96));
        Assert.AreEqual((1440, 1120), ShellViewModel.MinimumWindowSize(192));
        Assert.AreEqual((1100, 720), ShellViewModel.PresetSize(ShellWindowPreset.Standard, 96));
        Assert.AreEqual((1440, 900), ShellViewModel.PresetSize(ShellWindowPreset.Wide, 96));
        Assert.AreEqual((420, 260), ShellViewModel.PresetSize(ShellWindowPreset.Compact, 96));
    }

    private ShellViewModel Shell(TimeSpan? window = null) => new(() => now, window ?? StaleWindow);

    private void Advance(TimeSpan by) => now += by;
}
