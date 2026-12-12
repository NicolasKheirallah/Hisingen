using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Graphics;

namespace Hisingen.App.Tests;

/// <summary>
/// Window-management regression tests: a frame stranded off-screen must be pulled back when
/// the window is shown again, saved physical pixels must follow a DPI change, and a tray
/// double-click must not toggle the panel twice into a no-op flicker.
/// </summary>
[TestClass]
public sealed class WindowFrameAndTrayTests
{
    private static readonly ShellRect PrimaryWork = new(0, 0, 3840, 2088);

    [TestMethod]
    public void FullyOffScreenWindowNeedsRelocation()
    {
        Assert.IsTrue(MainWindow.NeedsRelocation(
            new ShellRect(-5000, 100, 2400, 1500), new[] { PrimaryWork }));
        Assert.IsTrue(MainWindow.NeedsRelocation(
            new ShellRect(100, -1600, 1100, 720), new[] { PrimaryWork }));
    }

    [TestMethod]
    public void DeliberatelyPartialOverlapIsLeftAlone()
    {
        // Parked half off the left edge: most of the window is reachable, so a hide/show
        // cycle must not yank it back.
        Assert.IsFalse(MainWindow.NeedsRelocation(
            new ShellRect(-510, 83, 2400, 1500), new[] { PrimaryWork }));
        Assert.IsFalse(MainWindow.NeedsRelocation(
            new ShellRect(100, 100, 1100, 720), new[] { PrimaryWork }));
    }

    [TestMethod]
    public void TitleBarSliverStillNeedsRelocation()
    {
        // Only 40 px visible: not grabbable, so the window counts as stranded.
        Assert.IsTrue(MainWindow.NeedsRelocation(
            new ShellRect(-2360, 100, 2400, 1500), new[] { PrimaryWork }));
        Assert.IsTrue(MainWindow.NeedsRelocation(
            new ShellRect(100, 2060, 1100, 720), new[] { PrimaryWork }));
    }

    [TestMethod]
    public void NegativeCoordinateMonitorIsAValidHome()
    {
        var leftWork = new ShellRect(-3840, 0, 3840, 2088);
        Assert.IsFalse(MainWindow.NeedsRelocation(
            new ShellRect(-3700, 100, 1100, 720), new[] { leftWork }));
        Assert.IsTrue(MainWindow.NeedsRelocation(
            new ShellRect(-3700, 100, 1100, 720), new[] { PrimaryWork }));
    }

    [TestMethod]
    public void DegenerateInputsNeverRelocate()
    {
        Assert.IsFalse(MainWindow.NeedsRelocation(
            new ShellRect(-5000, 100, 2400, 1500), new[] { new ShellRect(0, 0, 0, 0) }));
        Assert.IsFalse(MainWindow.NeedsRelocation(
            new ShellRect(-5000, 100, 0, 1500), new[] { PrimaryWork }));
    }

    [TestMethod]
    public void SavedFrameScalesWithDpiRatio()
    {
        var frame = new ShellRect(-510, 83, 2400, 1500);
        // The size follows the scale; the position stays in monitor coordinates.
        Assert.AreEqual(new ShellRect(-510, 83, 4800, 3000),
            MainWindow.ScaleSavedFrameForDpi(frame, 96, 192));
        Assert.AreEqual(frame,
            MainWindow.ScaleSavedFrameForDpi(new ShellRect(-510, 83, 4800, 3000), 192, 96));
        Assert.AreEqual(new ShellRect(100, 100, 1500, 1050),
            MainWindow.ScaleSavedFrameForDpi(new ShellRect(100, 100, 1000, 700), 96, 144));
    }

    [TestMethod]
    public void SavedFrameIsUnchangedWithoutUsableDpi()
    {
        var frame = new ShellRect(-510, 83, 2400, 1500);
        Assert.AreEqual(frame, MainWindow.ScaleSavedFrameForDpi(frame, 144, 144));
        Assert.AreEqual(frame, MainWindow.ScaleSavedFrameForDpi(frame, 0, 192));
        Assert.AreEqual(frame, MainWindow.ScaleSavedFrameForDpi(frame, 192, 0));
    }

    [TestMethod]
    public void SessionEndMessagesAreRecognised()
    {
        // WM_QUERYENDSESSION / WM_ENDSESSION.
        Assert.IsTrue(MainWindow.IsQueryEndSessionMessage(0x0011));
        Assert.IsTrue(MainWindow.IsEndSessionMessage(0x0016));
        Assert.IsFalse(MainWindow.IsQueryEndSessionMessage(0x0016));
        Assert.IsFalse(MainWindow.IsEndSessionMessage(0x0011));
        Assert.IsFalse(MainWindow.IsQueryEndSessionMessage(0x0010));
        Assert.IsFalse(MainWindow.IsEndSessionMessage(0x0010));
        Assert.IsFalse(MainWindow.IsQueryEndSessionMessage(0));
        Assert.IsFalse(MainWindow.IsEndSessionMessage(0));
    }

    [TestMethod]
    public void ClosingHidesToTrayOnlyForReaderClose()
    {
        // Reader close with a live tray icon: hide, do not quit.
        Assert.IsTrue(MainWindow.ShouldHideToTrayOnClosing(
            quitting: false, sessionEnding: false, trayRegistered: true));
        // Explicit quit and Windows session end (shutdown or logoff) let the close proceed.
        Assert.IsFalse(MainWindow.ShouldHideToTrayOnClosing(
            quitting: true, sessionEnding: false, trayRegistered: true));
        Assert.IsFalse(MainWindow.ShouldHideToTrayOnClosing(
            quitting: false, sessionEnding: true, trayRegistered: true));
        Assert.IsFalse(MainWindow.ShouldHideToTrayOnClosing(
            quitting: true, sessionEnding: true, trayRegistered: true));
        // No tray icon: nothing to hide to.
        Assert.IsFalse(MainWindow.ShouldHideToTrayOnClosing(
            quitting: false, sessionEnding: false, trayRegistered: false));
        Assert.IsFalse(MainWindow.ShouldHideToTrayOnClosing(
            quitting: false, sessionEnding: true, trayRegistered: false));
    }

    [TestMethod]
    public void TrayDoubleClickCompletesWithinInterval()
    {
        Assert.IsTrue(TrayIcon.CompletesDoubleClick(1000, 1300, 500));
        Assert.IsTrue(TrayIcon.CompletesDoubleClick(1000, 1500, 500));
        Assert.IsFalse(TrayIcon.CompletesDoubleClick(1000, 1501, 500));
        Assert.IsFalse(TrayIcon.CompletesDoubleClick(0, 100, 500));
        Assert.IsFalse(TrayIcon.CompletesDoubleClick(1000, 900, 500));
    }

    [TestMethod]
    public void TrayDoubleClickFallsBackToWindowsDefaultInterval()
    {
        Assert.IsTrue(TrayIcon.CompletesDoubleClick(1000, 1400, 0));
        Assert.IsFalse(TrayIcon.CompletesDoubleClick(1000, 1600, 0));
    }

    [TestMethod]
    public void TraySelectDefersFirstClickAndOpensOnSecondInWindow()
    {
        // First Select: nothing pending, so the toggle is deferred, never immediate.
        Assert.AreEqual(TraySelectAction.DeferToggle,
            TrayIcon.DecideSelectAction(false, 0, 1000, 500));
        // Second Select completing the deferred click opens the main window instead.
        Assert.AreEqual(TraySelectAction.OpenMainWindow,
            TrayIcon.DecideSelectAction(true, 1000, 1300, 500));
        // A second Select after the interval is a new single click: defer again.
        Assert.AreEqual(TraySelectAction.DeferToggle,
            TrayIcon.DecideSelectAction(true, 1000, 1600, 500));
        // Triple-click: the double-click reset the tick and cleared the pending
        // defer, so the third click starts a fresh defer rather than toggling.
        Assert.AreEqual(TraySelectAction.DeferToggle,
            TrayIcon.DecideSelectAction(false, 0, 1400, 500));
        Assert.AreEqual(500, TrayIcon.DoubleClickIntervalMs(0));
        Assert.AreEqual(250, TrayIcon.DoubleClickIntervalMs(250));
    }

    [TestMethod]
    public void CompactToggleLabelFollowsPanelVisibility()
    {
        Assert.AreEqual("Open compact panel",
            TrayMenuModel.CompactToggleLabel(false, "Open compact panel", "Close compact panel"));
        Assert.AreEqual("Close compact panel",
            TrayMenuModel.CompactToggleLabel(true, "Open compact panel", "Close compact panel"));
    }

    [TestMethod]
    public void TrayMenuModelCarriesCompactToggleState()
    {
        var hidden = TrayMenuModel.Empty;
        Assert.IsFalse(hidden.CompactPanelVisible);
        Assert.IsNull(hidden.CompactPanelLabel);

        var shown = new TrayMenuModel([], [], [], null, CompactPanelVisible: true,
            CompactPanelLabel: "Close compact panel");
        Assert.IsTrue(shown.CompactPanelVisible);
        Assert.AreEqual("Close compact panel", shown.CompactPanelLabel);
    }

    [TestMethod]
    public void DeferredToggleTokenMatchesOnlyAnUnchangedShell()
    {
        var activated = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
        var token = new CompactPanelController.DeferredToggleToken(ShellSurface.Hidden, activated);

        Assert.IsTrue(CompactPanelController.TokenMatches(token, ShellSurface.Hidden, activated));
        // Another path opened the main window while the toggle was queued: stale, drop it.
        Assert.IsFalse(CompactPanelController.TokenMatches(token, ShellSurface.Expanded, activated));
        // Same surface but a newer activation intervened: also stale.
        Assert.IsFalse(CompactPanelController.TokenMatches(
            token, ShellSurface.Hidden, activated.AddMilliseconds(1)));
        Assert.IsFalse(CompactPanelController.TokenMatches(token, ShellSurface.Hidden, null));
        Assert.IsTrue(CompactPanelController.TokenMatches(
            new CompactPanelController.DeferredToggleToken(ShellSurface.Compact, null),
            ShellSurface.Compact, null));
    }

    [TestMethod]
    public void TrayCompactRowTogglesAndDeferredToggleIsGuarded()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.Tray.cs");

        // The menu row toggles compact instead of only ever opening it...
        StringAssert.Contains(source, "panelController?.ToggleCompact(");
        // ...the deferred single-click toggle is captured at fire time and replayed
        // through the unchanged-shell guard on dispatch...
        StringAssert.Contains(source, "CaptureDeferredToggleToken()");
        StringAssert.Contains(source, "ToggleDeferredIfUnchanged(");
        // ...and the row label is refreshed from live visibility on every menu build.
        StringAssert.Contains(source, "RefreshCompactTrayLabel()");
        StringAssert.Contains(source, "CloseCompactPanel");
    }

    [TestMethod]
    public void MinimumTrackSideIsCappedAtTheWorkArea()
    {
        Assert.AreEqual(400, MainWindow.MinimumTrackDip(560, 400));
        Assert.AreEqual(560, MainWindow.MinimumTrackDip(560, 560));
        Assert.AreEqual(560, MainWindow.MinimumTrackDip(560, 900));
        // A failed monitor probe reports no work height and keeps the minimum.
        Assert.AreEqual(560, MainWindow.MinimumTrackDip(560, 0));
        Assert.AreEqual(560, MainWindow.MinimumTrackDip(560, -5));
    }

    [TestMethod]
    public void FloatingDragIsSkippedOnlyForNonMousePressesInsideAScrollViewer()
    {
        Assert.IsTrue(FloatingChargingPanel.ShouldSkipDragForScrollViewer(
            true, PointerDeviceType.Touch));
        Assert.IsTrue(FloatingChargingPanel.ShouldSkipDragForScrollViewer(
            true, PointerDeviceType.Pen));
        Assert.IsFalse(FloatingChargingPanel.ShouldSkipDragForScrollViewer(
            true, PointerDeviceType.Mouse));
        Assert.IsFalse(FloatingChargingPanel.ShouldSkipDragForScrollViewer(
            false, PointerDeviceType.Touch));
    }

    [TestMethod]
    public void FloatingClampRelocatesADeadZoneFrameAndKeepsPartialOverlap()
    {
        var work = new RectInt32(0, 0, 1920, 1040);
        // Centre in the dead zone past this monitor's right edge, only 20 px inside:
        // stranded, so it clamps fully into the work area at its native size.
        Assert.AreEqual(new RectInt32(1600, 0, 320, 180),
            FloatingChargingPanel.ClampFrameToWorkArea(new RectInt32(1900, -400, 320, 180), work));
        // Parked partly off the left edge but grabbable: left alone.
        var parked = new RectInt32(-100, 100, 320, 180);
        Assert.AreEqual(parked, FloatingChargingPanel.ClampFrameToWorkArea(parked, work));
        // Degenerate work area: nothing to clamp against.
        var frame = new RectInt32(1900, -400, 320, 180);
        Assert.AreEqual(frame, FloatingChargingPanel.ClampFrameToWorkArea(
            frame, new RectInt32(0, 0, 0, 0)));
    }

    [TestMethod]
    public void StartupPendingDistinguishesTimeoutFromCompletion()
    {
        Assert.IsTrue(App.IsStartupPending(new TaskCompletionSource<bool>().Task));
        Assert.IsFalse(App.IsStartupPending(Task.FromResult(true)));
        Assert.IsFalse(App.IsStartupPending(Task.FromResult(false)),
            "A completed-but-failed startup is not pending: no continuation is attached.");
    }

    [TestMethod]
    public void CompactBlockedReasonIsTrimmedVerbatimOrNull()
    {
        Assert.AreEqual("Not reported by the car",
            CompactPanelWindow.CompactBlockedReasonText(
                new NowControlDetail { BlockReason = "  Not reported by the car  " }));
        Assert.IsNull(CompactPanelWindow.CompactBlockedReasonText(null));
        Assert.IsNull(CompactPanelWindow.CompactBlockedReasonText(new NowControlDetail()));
        Assert.IsNull(CompactPanelWindow.CompactBlockedReasonText(
            new NowControlDetail { BlockReason = "   " }));
    }

    [TestMethod]
    public void CompactBlockedCardShowsTheReasonWithTheOpenNowAffordance()
    {
        var source = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        var card = Slice(source, "private void RenderControlCard(", "private NowControlDetail? ControlDetail(");

        // The specific reason stands in the foot (with the arrow, and the click still
        // opens Now) instead of the generic Open Now line, and it is the help text.
        StringAssert.Contains(card, "CompactBlockedReasonText(detail)");
        StringAssert.Contains(card, "blockedReason +");
        StringAssert.Contains(card, "blockedReason ??");
        StringAssert.Contains(source, "detail?.BlockReason?.Trim()");
    }

    [TestMethod]
    public void KeyboardFocusScrollsIntoViewIsWiredInCompactAndSettings()
    {
        var compact = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        StringAssert.Contains(compact, "PanelRoot.GotFocus += OnPanelGotFocus;");
        StringAssert.Contains(compact, "focused.StartBringIntoView(");

        var settings = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "SettingsPage.xaml.cs");
        StringAssert.Contains(settings, "DetailScroll.GotFocus += OnDetailGotFocus;");
        StringAssert.Contains(settings, "focused.StartBringIntoView(");
    }

    [TestMethod]
    public void TintCacheReusesOneCreationPerGlyphColorAndTheme()
    {
        var creations = 0;
        var cache = new TintIconCache();
        nint Create()
        {
            creations++;
            return (nint)(0x1000 + creations);
        }

        var key = new TintCacheKey("normal", 0x00112233, false);
        var first = cache.GetOrCreate(key, Create);
        var second = cache.GetOrCreate(key, Create);

        Assert.AreNotEqual(nint.Zero, first);
        Assert.AreEqual(first, second);
        Assert.AreEqual(1, creations, "A repeated SetTint for the same glyph/colour/theme must not recreate the icon.");
        Assert.AreEqual(1, cache.Count);
    }

    [TestMethod]
    public void TintCacheCreatesSeparatelyPerGlyphColorAndTheme()
    {
        var creations = 0;
        var cache = new TintIconCache();
        nint Create()
        {
            creations++;
            return (nint)(0x2000 + creations);
        }

        var baseline = new TintCacheKey("normal", 0x00112233, false);
        var otherGlyph = new TintCacheKey("charging", 0x00112233, false);
        var otherColor = new TintCacheKey("normal", 0x00445566, false);
        var otherTheme = new TintCacheKey("normal", 0x00112233, true);

        var handles = new[]
        {
            cache.GetOrCreate(baseline, Create),
            cache.GetOrCreate(otherGlyph, Create),
            cache.GetOrCreate(otherColor, Create),
            cache.GetOrCreate(otherTheme, Create),
        };

        Assert.AreEqual(4, creations);
        Assert.AreEqual(4, handles.Distinct().Count());
        Assert.AreEqual(4, cache.Count);
        // Repeats of every combination are cache hits.
        foreach (var key in new[] { baseline, otherGlyph, otherColor, otherTheme })
        {
            cache.GetOrCreate(key, Create);
        }

        Assert.AreEqual(4, creations);
    }

    [TestMethod]
    public void TintCacheDoesNotCacheAFailedCreation()
    {
        var cache = new TintIconCache();
        var attempts = 0;
        var key = new TintCacheKey("normal", 0x00FFFFFF, false);

        Assert.AreEqual(nint.Zero, cache.GetOrCreate(key, () =>
        {
            attempts++;
            return nint.Zero;
        }));
        Assert.AreEqual(0, cache.Count, "A zero handle from a failed tint must not be cached.");

        var created = cache.GetOrCreate(key, () =>
        {
            attempts++;
            return (nint)0x3001;
        });

        Assert.AreEqual((nint)0x3001, created);
        Assert.AreEqual(2, attempts, "The request after a failure must retry the creation.");
        Assert.AreEqual(created, cache.GetOrCreate(key, () =>
        {
            attempts++;
            return (nint)0x3002;
        }));
        Assert.AreEqual(2, attempts);
    }

    [TestMethod]
    public void TintCacheHandsEveryHandleBackExactlyOnceAtDispose()
    {
        var cache = new TintIconCache();
        var creations = 0;
        nint Create()
        {
            creations++;
            return (nint)(0x4000 + creations);
        }

        var first = cache.GetOrCreate(new TintCacheKey("normal", 1, false), Create);
        var second = cache.GetOrCreate(new TintCacheKey("offline", 2, true), Create);

        var handles = cache.HandlesAndClear();

        CollectionAssert.AreEquivalent(new[] { first, second }, handles);
        Assert.AreEqual(0, cache.Count);
        Assert.AreEqual(0, cache.HandlesAndClear().Length, "A second Dispose snapshot must be empty.");
    }

    [TestMethod]
    public void SetTintReusesCachedTintedIconsAndDestroysOnlyAnimationFrames()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Platform", "TrayIcon.cs");
        var setTint = Slice(source, "public void SetTint(", "private static uint AccentColorRef()");

        // SetTint no longer destroys cached tinted glyphs: that churn is gone, and the
        // cached icons live until Dispose (after NIM_DELETE) via HandlesAndClear.
        StringAssert.Contains(setTint, "staleFrames");
        StringAssert.Contains(source, "tintedCache.GetOrCreate(");
        StringAssert.Contains(source, "tintedCache.HandlesAndClear()");
        Assert.IsFalse(setTint.Contains("tray-tint-dispose", StringComparison.Ordinal),
            "SetTint must not destroy tinted icons any more; the cache owns their lifetime.");
        Assert.IsFalse(source.Contains("tintedGlyphIcons", StringComparison.Ordinal));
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
        var roots = new List<string?>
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
