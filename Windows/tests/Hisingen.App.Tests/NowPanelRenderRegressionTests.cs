using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 117 live-observed rendering/perf regressions (live116b):
/// D1 — Now's control cards intermittently rendered pure white (UIA rects correct)
/// on initial show and on return from Log/Settings. The entrance fade held its end
/// value only through the storyboard's fill while the local Opacity stayed 0, so
/// any Stop (unload/tab swap/rebuild) reverted the card to invisible and the
/// already-shown early return in SetShown never restored it.
/// D2 — the compact panel's last row (Windows/Honk/Tailgate; the Car tab's Parking
/// line) ended flush under the foot's Open bar with no bottom inset in the scroll
/// extent. D3 — the panel re-rendered fully (and rebuilt its tab line stacks) on
/// every projection, including while hidden, keeping idle CPU far above the main
/// window's. Source-assertion seams follow PageConsumptionSmokeTests: no WinUI host
/// is available in this test host, so there is no pixel assertion.
/// </summary>
[TestClass]
public sealed class NowPanelRenderRegressionTests
{
    [TestMethod]
    public void EntranceCompletionCommitsTheRestingOpacity()
    {
        var card = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "NowControlCard.xaml.cs");
        var entrance = Slice(card, "private void PlayEntrance()", "private void PlaySymbolChange()");

        // Completion must write the resting value locally and drop the pending
        // entrance, not rely on the storyboard fill surviving a later Stop.
        StringAssert.Contains(entrance, "storyboard.Completed +=");
        StringAssert.Contains(entrance, "MotionRoot.Opacity = 1d;");
        StringAssert.Contains(entrance, "entranceIndex = null;");
        StringAssert.Contains(entrance, "entranceMotion = null;");
    }

    [TestMethod]
    public void UnloadRestoresOpacityInsteadOfLeavingTheEntranceStartValue()
    {
        var card = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "NowControlCard.xaml.cs");
        var unloaded = Slice(card, "private void OnUnloaded(", "private bool SetIcon(");

        // Stopping the entrance reverts to the local value PlayEntrance set to 0;
        // the unload must restore 1 and drop the pending entrance so the next
        // Loaded paints instead of replaying (or never replaying) a stale fade.
        StringAssert.Contains(unloaded, "entranceMotion?.Stop();");
        StringAssert.Contains(unloaded, "entranceIndex = null;");
        StringAssert.Contains(unloaded, "MotionRoot.Opacity = 1d;");
        StringAssert.Contains(unloaded, "StateText.Opacity = stateOpacity;");
    }

    [TestMethod]
    public void AlreadyShownCardsRestoreOpacityOnRepeatProjection()
    {
        var card = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "NowControlCard.xaml.cs");
        var shown = Slice(card, "public void SetShown(bool shown, int order = 0)", "/// <summary>Stops all continuous motion");

        // RenderControls calls SetShown(true) on every projection; the wasShown
        // early return is the path a Refresh click takes, so it must restore the
        // resting opacity once the entrance is finished.
        StringAssert.Contains(shown, "if (wasShown)");
        StringAssert.Contains(shown, "entranceIndex is null && entranceMotion is null");
        StringAssert.Contains(shown, "MotionRoot.Opacity = 1d;");
    }

    [TestMethod]
    public void PanelScrollContentCarriesBottomInsetAboveTheFootBar()
    {
        var xaml = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml");
        StringAssert.Contains(xaml, "x:Name=\"PanelScrollContent\"");
        StringAssert.Contains(xaml, "Margin=\"0,0,0,16\"");

        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        var density = Slice(panel, "private void ApplyContentDensity()", "private void OnTrayActionsOpening(");
        StringAssert.Contains(density, "PanelScrollContent.Margin = new Thickness(0, 0, 0, padding);");
    }

    [TestMethod]
    public void HiddenPanelStashesProjectionsWithoutRendering()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");

        var readouts = Slice(panel, "public void SetReadouts(", "/// <summary>Supplies the read-only Plan/Log/Car models");
        StringAssert.Contains(readouts, "if (shown)");
        StringAssert.Contains(readouts, "Render();");

        var tabData = Slice(panel, "public void SetTabData(CompactTabData? data)", "/// <summary>The in-panel content");
        StringAssert.Contains(tabData, "if (shown)");
        // The signatures must survive across projections: resetting them here made
        // every Present rebuild the Plan/Log/Car line stacks even when unchanged.
        Assert.IsFalse(tabData.Contains("planSignature = string.Empty"),
            "SetTabData resets the plan signature again: identical tab data would rebuild every projection.");
        Assert.IsFalse(tabData.Contains("logSignature = string.Empty"),
            "SetTabData resets the log signature again: identical tab data would rebuild every projection.");
        Assert.IsFalse(tabData.Contains("carSignature = string.Empty"),
            "SetTabData resets the car signature again: identical tab data would rebuild every projection.");
    }

    [TestMethod]
    public void AgeTickUpdatesOnlyTheFreshnessLine()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        var tick = Slice(panel, "private void OnAgeTick(", "private void ApplyTheme(");

        StringAssert.Contains(tick, "FreshnessLine.Text = freshness;");
        Assert.IsFalse(tick.Contains("Render();"),
            "The 30 s age tick renders the whole panel again; only the freshness line is time-dependent.");
    }

    [TestMethod]
    public void PanelRenderWritesOnlyChangedValues()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");

        var card = Slice(panel, "private void RenderControlCard(", "/// <summary>\n    /// The single reason a compact card cannot act");
        StringAssert.Contains(card, "parts.AppliedTitle");
        StringAssert.Contains(card, "parts.AppliedStateMissing");
        StringAssert.Contains(card, "parts.AppliedFoot");
        StringAssert.Contains(card, "parts.AppliedName");
        StringAssert.Contains(card, "parts.AppliedHelp");

        var chargeLine = Slice(panel, "private void RenderChargeLine(CompactReadouts current)", "private void RenderSpecs(");
        StringAssert.Contains(chargeLine, "appliedChargeFraction != fraction");
        StringAssert.Contains(chargeLine, "appliedTickGoal != goal");

        var spec = Slice(panel, "private static void SetSpec(", "private UIElement TabLineElement(");
        StringAssert.Contains(spec, "if (!string.Equals(value.Text, text, StringComparison.Ordinal))");
        StringAssert.Contains(spec, "if (!ReferenceEquals(value.Foreground, brush))");
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string Slice(string source, string start, string end)
    {
        var startIndex = source.IndexOf(start, StringComparison.Ordinal);
        Assert.IsTrue(startIndex >= 0, $"Missing slice start: {start}");
        var endIndex = source.IndexOf(end, startIndex + start.Length, StringComparison.Ordinal);
        Assert.IsTrue(endIndex > startIndex, $"Missing slice end: {end}");
        return source[startIndex..endIndex];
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
