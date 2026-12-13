using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Hisingen.App.Views;
using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 124 runtime-cost regressions (live122: D3/D6/panel CPU). The defects were all
/// "the same work runs again although nothing changed": full-resolution hero decodes retained
/// per Car visit, a full Car rebuild on every projection while the page was off-screen (then
/// again at the tab switch), and two panel renders per Present even when the panel figures
/// were unchanged. These tests pin the mechanisms: the bounded decode cache, the artwork
/// redraw/outline caches, the Car dirty-deferral, and the panel coalesced signature render.
/// </summary>
[TestClass]
public sealed class RuntimeCostTests
{
    // ---------------------------------------------------------------- BoundedLruCache

    [TestMethod]
    public void BoundedCacheEvictsLeastRecentlyUsedPastCapacity()
    {
        var cache = new BoundedLruCache<object>(capacity: 3);
        cache.GetOrAdd("a", () => new object());
        cache.GetOrAdd("b", () => new object());
        cache.GetOrAdd("c", () => new object());
        cache.GetOrAdd("d", () => new object());

        Assert.AreEqual(3, cache.Count);
        Assert.IsNull(cache.Get("a"), "The oldest entry is evicted past capacity.");
        Assert.IsNotNull(cache.Get("d"));
    }

    [TestMethod]
    public void BoundedCacheTouchProtectsShownSurfacesFromEviction()
    {
        var cache = new BoundedLruCache<object>(capacity: 2);
        var first = cache.GetOrAdd("first", () => new object());
        cache.GetOrAdd("second", () => new object());

        // Re-reading the shown surface makes it most-recently-used.
        Assert.AreSame(first, cache.GetOrAdd("first", () => new object()));
        cache.GetOrAdd("third", () => new object());

        Assert.AreSame(first, cache.Get("first"));
        Assert.IsNull(cache.Get("second"));
        Assert.AreEqual(2, cache.Count);
    }

    [TestMethod]
    public void BoundedCacheFactoryRunsOnceWhileCached()
    {
        var cache = new BoundedLruCache<object>(capacity: 4);
        var calls = 0;
        var one = cache.GetOrAdd("k", () => { calls++; return new object(); });
        var two = cache.GetOrAdd("k", () => { calls++; return new object(); });

        Assert.AreSame(one, two);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void BoundedCacheRejectsZeroCapacity()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BoundedLruCache<object>(0));
    }

    // ---------------------------------------------------------------- Car artwork identity

    [TestMethod]
    public void ArtworkDrawKeyIsStableAcrossUriInstancesAndTracksModel()
    {
        var one = CarArtwork.DrawKey(new Uri("file:///C:/cars/hero-1.jpg"), "XC40");
        var two = CarArtwork.DrawKey(new Uri("file:///C:/cars/hero-1.jpg"), "XC40");

        Assert.AreEqual(one, two, "A fresh Uri for the same file is the same picture.");
        Assert.AreNotEqual(one, CarArtwork.DrawKey(new Uri("file:///C:/cars/hero-2.jpg"), "XC40"));
        Assert.AreNotEqual(one, CarArtwork.DrawKey(new Uri("file:///C:/cars/hero-1.jpg"), "Polestar 2"));
        Assert.AreNotEqual(
            CarArtwork.DrawKey(null, "XC40"),
            CarArtwork.DrawKey(new Uri("file:///C:/cars/hero-1.jpg"), "XC40"));
    }

    [TestMethod]
    public void ArtworkDecodesBoundedAndCachesOutlines()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "Controls", "CarArtwork.cs");

        StringAssert.Contains(source, "DecodePixelWidth = HeroDecodePixelWidth");
        StringAssert.Contains(source, "MaxCachedHeroImages = 4");
        StringAssert.Contains(source, "HeroImages.GetOrAdd");
        StringAssert.Contains(source, "drawnKey");
        StringAssert.Contains(source, "OutlineCache");
        StringAssert.Contains(source, "ParseOutline");
        Assert.IsFalse(source.Contains("new BitmapImage(render)", StringComparison.Ordinal),
            "The hero must not mint a fresh full-resolution decode for the same URI.");
    }

    // Agent 128: the outline cache must hold markup specs, never shared Geometry instances.
    // A WinUI Geometry is a DependencyObject parented to a single Shape, so agent 124's
    // shared geometries threw E_INVALIDARG on the second drawing's assignment and the catch
    // logged a WARN per draw (~210/min live126). Each assignment parses a fresh geometry
    // from the cached spec instead.

    [TestMethod]
    public void OutlineMaterializationCreatesFreshInstancePerSpecPerDraw()
    {
        var matrix = new CarArtwork.OutlineMatrix(0.1, 0, 0, -0.1, 10, 20);
        var specs = new[]
        {
            new CarArtwork.OutlinePathSpec("F1 M0 0 L1 1", null),
            new CarArtwork.OutlinePathSpec("F0 M2 2 L3 3", matrix)
        };
        var requested = new List<CarArtwork.OutlinePathSpec>();

        object Create(CarArtwork.OutlinePathSpec spec)
        {
            requested.Add(spec);
            return new object();
        }

        // Two draws of the same cached outline (hero fallback, then an openings diagram).
        var firstDraw = CarArtwork.MaterializeGeometries(specs, Create);
        var secondDraw = CarArtwork.MaterializeGeometries(specs, Create);

        Assert.AreEqual(4, requested.Count, "The factory runs once per spec per draw.");
        CollectionAssert.AreEqual(
            new[] { specs[0], specs[1], specs[0], specs[1] }, requested,
            "Both draws are served from the same cached specs, in order.");
        var all = firstDraw.Concat(secondDraw).ToList();
        Assert.AreEqual(4, new HashSet<object>(all, ReferenceEqualityComparer.Instance).Count,
            "No two shapes share a geometry instance, within a draw or across draws.");
    }

    [TestMethod]
    public void OutlineFromSvgCachesMarkupAndTransformNumbers()
    {
        var svg = XDocument.Parse("""
            <svg viewBox="0 0 100 50">
              <g transform="translate(10,20) scale(0.1,-0.1)">
                <path fill-rule="evenodd" d="M0 0 L1 1" />
                <path d="M2 2 L3 3" />
              </g>
              <path d="" />
            </svg>
            """).Root!;

        var outline = CarArtwork.OutlineFromSvg(svg);

        Assert.IsNotNull(outline);
        var (width, height, paths) = outline!.Value;
        Assert.AreEqual(100.0, width);
        Assert.AreEqual(50.0, height);
        Assert.AreEqual(2, paths.Count, "The empty path carries no ink and is skipped.");
        Assert.AreEqual("F0 M0 0 L1 1", paths[0].Markup);
        Assert.AreEqual("F1 M2 2 L3 3", paths[1].Markup);
        var expected = new CarArtwork.OutlineMatrix(0.1, 0, 0, -0.1, 10, 20);
        Assert.AreEqual(expected, paths[0].Transform);
        Assert.AreEqual(expected, paths[1].Transform, "Both paths sit in the traced group.");
        Assert.IsNull(CarArtwork.OutlineFromSvg(XDocument.Parse("<svg />").Root!),
            "No usable viewBox means no outline, as before.");
    }

    [TestMethod]
    public void OutlineDrawsFreshGeometriesFromCachedMarkupAndLogsOncePerAsset()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "Controls", "CarArtwork.cs");

        StringAssert.Contains(source, "IReadOnlyList<OutlinePathSpec> Paths");
        Assert.IsFalse(source.Contains("IReadOnlyList<Geometry> Paths", StringComparison.Ordinal),
            "The cache must not retain Geometry instances: a shared instance throws on assignment.");

        var draw = Slice(source, "private void DrawOutline()", "Creates one fresh geometry per cached path spec");
        StringAssert.Contains(draw, "MaterializeGeometries(paths, CreateGeometry)");
        StringAssert.Contains(draw, "if (LoggedOutlineFailures.Add(asset))");
        Assert.AreEqual(1, CountOccurrences(source, "StartupLog.Write(\"car-outline\", exception);"),
            "The one remaining log is the deduped per-asset failure log.");

        var create = Slice(source, "private static Geometry CreateGeometry(", "Reads one shipped outline asset");
        StringAssert.Contains(create, "XamlBindingHelper.ConvertValue(typeof(Geometry), spec.Markup)");
        StringAssert.Contains(create, "new MatrixTransform");
    }

    [TestMethod]
    public void GalleryTilesReuseBoundedDecodes()
    {
        var source = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "CarGallery.cs");

        StringAssert.Contains(source, "TileImages.GetOrAdd");
        StringAssert.Contains(source, "DecodePixelWidth");
        StringAssert.Contains(source, "capacity: 32");
    }

    // ---------------------------------------------------------------- Car rebuild deferral

    [TestMethod]
    public void CarRebuildDefersWhileOffScreenAndFlushesOnReturn()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "CarPage.xaml.cs");
        var queue = Slice(source, "private void QueueRebuild()", "private void RunQueuedRebuild()");

        StringAssert.Contains(queue, "IsSurfaceActive");
        StringAssert.Contains(queue, "if (!active)");
        StringAssert.Contains(queue, "return;", "An inactive rebuild stays dirty instead of running.");

        var run = Slice(source, "private void RunQueuedRebuild()", "Runs a rebuild deferred while the page was off-screen");
        StringAssert.Contains(run, "if (!rebuildQueued)");

        StringAssert.Contains(source, "Loaded += OnPageLoaded;");
        StringAssert.Contains(source, "internal void FlushDeferredRebuild()");
        StringAssert.Contains(source, "internal void SetWindowShown(bool shown)");
    }

    [TestMethod]
    public void CarCommandCheckNeverAnswersFromDeferredCards()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "CarPage.xaml.cs");
        var check = Slice(source, "internal bool IsCommandAllowed(", "public void ApplyDetails(");

        // The deferred rebuild runs synchronously before the drawn cards are consulted.
        var flushAt = check.IndexOf("rebuildQueued", StringComparison.Ordinal);
        var cardsAt = check.IndexOf("commandCards", StringComparison.Ordinal);
        Assert.IsTrue(flushAt >= 0 && cardsAt > flushAt,
            "IsCommandAllowed must flush a deferred rebuild before reading the drawn cards.");
        StringAssert.Contains(check, "Rebuild();");
    }

    [TestMethod]
    public void CarHeroAssignmentSkipsUnchangedImageAndModel()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "CarPage.xaml.cs");
        var hero = Slice(source, "private void ShowHeroImage()", "public Visibility HeroSelectorVisibility");

        StringAssert.Contains(hero, "shownHeroUriKey");
        StringAssert.Contains(hero, "shownHeroModel");
        StringAssert.Contains(hero, "AbsoluteUri");
    }

    [TestMethod]
    public void WindowShowHideDrivesCarSurfaceActivity()
    {
        var lifecycle = ReadSource(
            "Windows", "src", "Hisingen.App", "MainWindow.Lifecycle.cs");

        StringAssert.Contains(lifecycle, "SetWindowShown(true)");
        StringAssert.Contains(lifecycle, "SetWindowShown(false)");
    }

    // ---------------------------------------------------------------- Compact panel signature

    private static SurfaceReadout Ready(string value) =>
        new(SurfaceDataState.Ready, value, "test");

    private static CompactReadouts Readouts(string battery = "62%") =>
        new(Ready(battery), Ready("Idle"), Ready("100%"), SurfaceReadouts.Unavailable("not-charging"))
        {
            Range = Ready("260 km"),
            BatteryPercent = 62,
            ModelName = "XC40",
            SelectedCarId = "car-1",
            Cars = new[] { new CompactCar("car-1", "XC40"), new CompactCar("car-2", "Polestar 2") },
            CheckedAt = new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero)
        };

    private static NowVehicleSnapshot Snapshot(
        IReadOnlyDictionary<NowQuickControl, string>? feedback = null,
        string? discoveryError = null) =>
        new(
            new NowPlacementContext(
                new NowVehicleContext(true, VehiclePowertrain.BatteryElectric),
                default),
            EnabledFeatures: Enum.GetValues<NowFeatureFlag>().ToHashSet(),
            Capabilities: Enum.GetValues<NowCapability>().ToHashSet(),
            ChosenControls: NowQuickControls.All,
            ControlFeedback: feedback,
            CommandDiscoveryError: discoveryError);

    private static CompactTabData TabData(string carLine = "Battery health") =>
        new(Car: new CompactCarData(new[] { new CompactTabLine("Health", carLine) }));

    private static string Signature(
        CompactReadouts? readouts = null,
        CompactTabData? tabData = null,
        IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents = null,
        NowVehicleSnapshot? controls = null,
        bool updateAvailable = false,
        string activeTab = "builtin:vehicle") =>
        CompactPanelWindow.RenderSignature(
            readouts ?? Readouts(),
            tabData,
            intents,
            controls,
            updateAvailable,
            "standard",
            activeTab,
            "builtin:vehicle\u001eNow");

    [TestMethod]
    public void PanelSignatureIsEqualForEqualContentAcrossInstances()
    {
        Assert.AreEqual(
            Signature(controls: Snapshot(), tabData: TabData()),
            Signature(controls: Snapshot(), tabData: TabData()),
            "A fresh snapshot object with the same panel content must not re-render the panel.");
    }

    [TestMethod]
    public void PanelSignatureChangesWithDrawnValues()
    {
        var baseline = Signature(controls: Snapshot(), tabData: TabData());

        Assert.AreNotEqual(baseline, Signature(readouts: Readouts("61%"), controls: Snapshot(), tabData: TabData()),
            "A battery figure change must re-render.");
        Assert.AreNotEqual(baseline, Signature(controls: Snapshot(), tabData: TabData("Battery health, good")),
            "A Car-tab line change must re-render.");
        Assert.AreNotEqual(baseline, Signature(controls: Snapshot(), tabData: TabData(), updateAvailable: true),
            "The update notice must re-render.");
        Assert.AreNotEqual(baseline, Signature(controls: Snapshot(), tabData: TabData(), activeTab: "builtin:info"),
            "A tab switch must re-render.");
    }

    [TestMethod]
    public void PanelSignatureChangesWithControlCardInputs()
    {
        var baseline = Signature(controls: Snapshot());

        var feedback = Signature(controls: Snapshot(
            feedback: new Dictionary<NowQuickControl, string> { [NowQuickControl.Locks] = "Sending..." }));
        Assert.AreNotEqual(baseline, feedback,
            "A control feedback change (e.g. command pending) must re-render its card.");

        Assert.AreNotEqual(baseline, Signature(controls: Snapshot(discoveryError: "discovery failed")),
            "A command discovery error names blocked cards, so it must re-render.");

        var intents = new Dictionary<NowQuickControl, NowCommandRequest>
        {
            [NowQuickControl.Locks] = new(
                NowQuickControl.Locks, CommandCase.Unlock,
                new Dictionary<string, string>(), RequiresValue: false)
        };
        Assert.AreNotEqual(baseline, Signature(controls: Snapshot(), intents: intents),
            "A new command intent makes a card executable, so it must re-render.");
    }

    [TestMethod]
    public void PanelProjectionsCoalesceIntoOneLowPriorityRender()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");

        StringAssert.Contains(panel, "private void RequestRender()");
        StringAssert.Contains(panel, "DispatcherQueuePriority.Low, RenderIfChanged");
        StringAssert.Contains(panel, "private void RenderIfChanged()");
        StringAssert.Contains(panel, "renderedSignature = CurrentRenderSignature()");

        var setReadouts = Slice(panel, "public void SetReadouts(", "/// <summary>Supplies the read-only Plan/Log/Car");
        StringAssert.Contains(setReadouts, "RequestRender();");
        var directRenders = CountOccurrences(setReadouts, "Render();")
            - CountOccurrences(setReadouts, "RequestRender();");
        Assert.AreEqual(0, directRenders,
            "SetReadouts must not render synchronously; the coalesced path owns that.");

        var setTabData = Slice(panel, "public void SetTabData(", "/// <summary>The in-panel content");
        StringAssert.Contains(setTabData, "RequestRender();");
    }

    // ---------------------------------------------------------------- source helpers

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine(parts);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, path)))
        {
            dir = dir.Parent;
        }

        Assert.IsNotNull(dir, "Repository root not found from test output directory.");
        return File.ReadAllText(Path.Combine(dir!.FullName, path));
    }

    private static int CountOccurrences(string source, string needle)
    {
        var count = 0;
        var at = 0;
        while ((at = source.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }

        return count;
    }

    private static string Slice(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.IsTrue(from >= 0, $"Slice start not found: {start}");
        var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.IsTrue(to > from, $"Slice end not found after {start}: {end}");
        return source[from..to];
    }
}
