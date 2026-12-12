using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 136: the remaining idle UI-thread wakeups are gated by pure decisions pinned here.
/// An unchanged refresh must not re-present, a hidden or minimized window must not take page
/// projections, a hidden window must not run looping cues or shell polls, and a re-shown
/// compact panel must redraw and re-theme only when something changed.
/// </summary>
[TestClass]
public sealed class IdleWakeupGateTests
{
    private static readonly ShellHistoryData EmptyHistory = new(
        Array.Empty<TelemetrySample>(), Array.Empty<DetectedTrip>(),
        Array.Empty<HistoryChargingSession>(), null);

    private static readonly DateTimeOffset Noon = new(2026, 12, 12, 12, 0, 20, TimeSpan.Zero);

    [TestMethod]
    public void UnchangedRefreshInTheSameMinuteDoesNotPresentAgain()
    {
        var first = App.PresentFingerprint(
            SessionRefreshResult.NotSelected, EmptyHistory, Noon, new object?[] { "a", 1 });
        var second = App.PresentFingerprint(
            SessionRefreshResult.NotSelected, EmptyHistory, Noon.AddSeconds(30), new object?[] { "a", 1 });

        Assert.IsNotNull(first);
        Assert.IsFalse(App.ShouldPresent(first, second),
            "Identical inputs inside one minute must skip projection and present.");
    }

    [TestMethod]
    public void MinuteRolloverChangedProbeOrMissingFingerprintStillPresents()
    {
        var baseline = App.PresentFingerprint(
            SessionRefreshResult.NotSelected, EmptyHistory, Noon, new object?[] { "a" });
        var nextMinute = App.PresentFingerprint(
            SessionRefreshResult.NotSelected, EmptyHistory, Noon.AddSeconds(45), new object?[] { "a" });
        var changedProbe = App.PresentFingerprint(
            SessionRefreshResult.NotSelected, EmptyHistory, Noon, new object?[] { "b" });
        var changedResult = App.PresentFingerprint(
            SessionRefreshResult.NotSelected with { IsOffline = false }, EmptyHistory, Noon,
            new object?[] { "a" });

        Assert.IsTrue(App.ShouldPresent(baseline, nextMinute), "Ages advance at least once a minute.");
        Assert.IsTrue(App.ShouldPresent(baseline, changedProbe));
        Assert.IsTrue(App.ShouldPresent(baseline, changedResult));
        Assert.IsTrue(App.ShouldPresent(null, baseline), "Nothing presented yet always presents.");
        Assert.IsTrue(App.ShouldPresent(baseline, null), "An unbuildable fingerprint fails open.");
    }

    [TestMethod]
    public void HiddenOrMinimizedWindowDefersPagePresent()
    {
        Assert.IsFalse(MainWindow.ShouldDeferPagePresent(windowVisible: true, minimized: false));
        Assert.IsTrue(MainWindow.ShouldDeferPagePresent(windowVisible: false, minimized: false));
        Assert.IsTrue(MainWindow.ShouldDeferPagePresent(windowVisible: true, minimized: true));
        Assert.IsTrue(MainWindow.ShouldDeferPagePresent(windowVisible: false, minimized: true));
    }

    [TestMethod]
    public void LoopingCuesNeedMotionPreferenceSystemSettingAndAVisibleActiveWindow()
    {
        Assert.IsTrue(NowMotion.ContinuousMotionPermitted(false, true, true));
        Assert.IsFalse(NowMotion.ContinuousMotionPermitted(true, true, true));
        Assert.IsFalse(NowMotion.ContinuousMotionPermitted(false, false, true));
        Assert.IsFalse(NowMotion.ContinuousMotionPermitted(false, true, false),
            "A hidden or deactivated window must stop every looping pulse.");
    }

    [TestMethod]
    public void WindowMotionChangeNotifiesOnlyWhenTheStateFlips()
    {
        var raised = 0;
        void Count() => raised++;
        var original = NowMotion.WindowMotionAllowed;
        NowMotion.WindowMotionChanged += Count;
        try
        {
            NowMotion.SetWindowMotionAllowed(original);
            Assert.AreEqual(0, raised, "Re-publishing the same state must not wake the cards.");

            NowMotion.SetWindowMotionAllowed(!original);
            Assert.AreEqual(1, raised);
            Assert.AreEqual(!original, NowMotion.WindowMotionAllowed);

            NowMotion.SetWindowMotionAllowed(!original);
            Assert.AreEqual(1, raised);
        }
        finally
        {
            NowMotion.WindowMotionChanged -= Count;
            NowMotion.SetWindowMotionAllowed(original);
        }
    }

    [TestMethod]
    public void ComposedTabPollSkipsAHiddenHostAndIsNotFasterThanFourSeconds()
    {
        Assert.IsTrue(ComposedTabPage.ShouldPoll(true));
        Assert.IsFalse(ComposedTabPage.ShouldPoll(false));
        Assert.IsTrue(ComposedTabPage.PollInterval >= TimeSpan.FromSeconds(4));
    }

    [TestMethod]
    public void ReshownPanelRedrawsOnlyWhenStaleOrTheDataSignatureMoved()
    {
        Assert.IsFalse(CompactPanelWindow.ShowNeedsRender(false, "sig", "sig"),
            "Same stash and theme: the show reuses what is already drawn.");
        Assert.IsTrue(CompactPanelWindow.ShowNeedsRender(true, "sig", "sig"),
            "A theme flip while hidden restyles the stash on the next show.");
        Assert.IsTrue(CompactPanelWindow.ShowNeedsRender(false, "sig2", "sig"));
        Assert.IsTrue(CompactPanelWindow.ShowNeedsRender(false, "sig", null));
    }

    [TestMethod]
    public void ThemeAndBackdropWorkRunsOnlyWhenTheAppearanceMoved()
    {
        var light = new AppearanceSnapshot(Dark: false, HighContrast: false);
        var dark = new AppearanceSnapshot(Dark: true, HighContrast: false);
        var saver = new AppearanceSnapshot(Dark: false, HighContrast: false, BatterySaver: true);

        Assert.IsTrue(CompactPanelWindow.AppearanceNeedsApply(null, light), "First show applies.");
        Assert.IsFalse(CompactPanelWindow.AppearanceNeedsApply(light, light),
            "A repeat show must not recreate the acrylic backdrop.");
        Assert.IsTrue(CompactPanelWindow.AppearanceNeedsApply(light, dark));
        Assert.IsTrue(CompactPanelWindow.AppearanceNeedsApply(light, saver));
    }
}
