using System.IO;
using Hisingen.App;
using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 123 (live122): returning to Now from Log/Settings could show blank hero figures
/// (Battery/Range elements absent from UIA) and a blank controls grid until an unrelated
/// refresh projection landed. The page swap never re-presented the stored snapshot, a present
/// stored before the tab bar existed was never applied, and wiring a fresh Now page overwrote
/// that stored snapshot with the blank no-car state. The presenter now re-presents the latest
/// snapshot on return when the page does not already carry it; no refresh is requested.
/// </summary>
[TestClass]
public sealed class NowReturnRePresentTests
{
    private static NowVehicleSnapshot Snapshot(string? battery = null, string? range = null, string? carId = null) =>
        new(
            new NowPlacementContext(null, default(NowCardTelemetry), false),
            BatteryText: battery,
            RangeText: range,
            SelectedCarId: carId);

    [TestMethod]
    public void HasNowFiguresReadsEitherHeroValue()
    {
        Assert.IsTrue(MainWindow.HasNowFigures(Snapshot(battery: "62 %")));
        Assert.IsTrue(MainWindow.HasNowFigures(Snapshot(range: "310 km")));
        Assert.IsFalse(MainWindow.HasNowFigures(Snapshot()));
        Assert.IsFalse(MainWindow.HasNowFigures(Snapshot(battery: "  ")));
        Assert.IsFalse(MainWindow.HasNowFigures(null));
    }

    [TestMethod]
    public void ReturnRePresentsWhenPageNeverAppliedLatest()
    {
        var latest = Snapshot(battery: "62 %", range: "310 km", carId: "car-1");

        Assert.IsTrue(MainWindow.ShouldRePresentNowOnShow(null, latest),
            "A stored present that arrived before the tabs existed must land on return.");
        Assert.IsTrue(MainWindow.ShouldRePresentNowOnShow(Snapshot(), latest),
            "The blank wire-up snapshot must not survive a return to Now.");
    }

    [TestMethod]
    public void ReturnRePresentsWhenShownSnapshotLacksFiguresLatestHas()
    {
        var shown = Snapshot(carId: "car-1");
        var latest = Snapshot(battery: "62 %", carId: "car-1");

        Assert.IsTrue(MainWindow.ShouldRePresentNowOnShow(shown, latest),
            "Hero figures present in the latest snapshot but missing on the page must be realized.");
    }

    [TestMethod]
    public void ReturnRePresentsOnCarChange()
    {
        var shown = Snapshot(battery: "62 %", carId: "car-1");
        var latest = Snapshot(battery: "80 %", carId: "car-2");

        Assert.IsTrue(MainWindow.ShouldRePresentNowOnShow(shown, latest));
    }

    [TestMethod]
    public void ReturnKeepsPageWhenItAlreadyCarriesLatestOrLatestIsFigureless()
    {
        var latest = Snapshot(battery: "62 %", range: "310 km", carId: "car-1");

        Assert.IsFalse(MainWindow.ShouldRePresentNowOnShow(latest, latest),
            "The page already applied this exact snapshot; returning must not re-render it.");
        Assert.IsFalse(MainWindow.ShouldRePresentNowOnShow(Snapshot(carId: "car-1"), Snapshot(carId: "car-1")),
            "Neither snapshot carries figures and the car matches: nothing is missing to realize.");
        Assert.IsFalse(MainWindow.ShouldRePresentNowOnShow(Snapshot(), null),
            "No stored snapshot means no re-present and no fabricated state.");
        Assert.IsFalse(MainWindow.ShouldRePresentNowOnShow(
                Snapshot(battery: "62 %", carId: "car-1"), Snapshot(battery: "63 %", carId: "car-1")),
            "A newer value for the same car arrives through the next projection, not a return.");
    }

    [TestMethod]
    public void ShowPageRePresentsNowAndWireUpKeepsStoredSnapshot()
    {
        var pages = ReadSource("MainWindow.Pages.cs");
        var show = Slice(pages, "private void ShowPage(UIElement page, bool settings)", "private void SelectSettings()");

        StringAssert.Contains(show, "if (page is NowPage now)");
        StringAssert.Contains(show, "RePresentNowOnShow(now);");

        var presentation = ReadSource("MainWindow.Presentation.cs");
        var represent = Slice(presentation,
            "private void RePresentNowOnShow(NowPage now)",
            "private void SetControlSending(NowQuickControl control, bool sending)");
        StringAssert.Contains(represent, "ShouldRePresentNowOnShow(now.Snapshot, latest)");
        StringAssert.Contains(represent, "now.ApplySnapshot(latest);");

        var wire = Slice(pages, "case NowPage now:", "break;");
        StringAssert.Contains(wire, "lastNowSnapshot ?? new NowVehicleSnapshot(");
    }

    private static string ReadSource(string name)
    {
        var path = Path.Combine(RepositoryRoot(), "Windows", "src", "Hisingen.App", name);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing slice start: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing slice end: {endMarker}");
        return source[start..end];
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
