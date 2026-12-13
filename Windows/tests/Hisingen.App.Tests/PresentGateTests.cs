using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 135: seams for the present-level gate. <see cref="App.PresentFingerprint"/> covers
/// everything a projection consumes (refresh result, history, enrich/preference probes, the
/// current minute), so an unchanged fingerprint means Project+Present would only re-render the
/// same snapshot. The gate fails open: a missing or over-budget fingerprint always presents.
/// The artwork deferral predicates pin when a CarArtwork may stay geometry-free, and the
/// gallery intersection test pins which tiles decode. Pages/controls cannot be instantiated
/// in this host, so the wiring itself is pinned by source checks.
/// </summary>
[TestClass]
public sealed class PresentGateTests
{
    private static readonly TripHistoryScope Scope = new("Polestar", "default", "VIN123");
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 30, 15, TimeSpan.Zero);
    private static readonly ShellHistoryData EmptyHistory = new([], [], [], null);
    private static readonly object?[] NoProbes = [];

    private static SessionRefreshResult Result(double battery, DateTimeOffset fetchedAt, double reportedAt) =>
        new(
            Scope,
            RefreshStatus.Fresh,
            new CachedReading(
                RefreshStatus.Fresh,
                new ReadingSnapshot(fetchedAt, new Dictionary<string, double?>
                {
                    ["batteryChargeLevelPercent"] = battery,
                    ["reportedAtUnixSeconds"] = reportedAt,
                }, []),
                fetchedAt,
                7),
            [],
            default,
            false,
            false,
            false,
            VehiclePowertrain.BatteryElectric);

    private static string? Fingerprint(SessionRefreshResult result, DateTimeOffset nowUtc, object?[]? probes = null) =>
        App.PresentFingerprint(result, EmptyHistory, nowUtc, probes ?? NoProbes);

    [TestMethod]
    public void UnchangedInputsFingerprintIdenticallyAndSkip()
    {
        // A re-fetch of the same vehicle report carries a new fetch stamp but the same
        // reported values: fetch stamps are not content, so the present is skipped.
        var first = Fingerprint(Result(55, Now, reportedAt: 1_700_000_000), Now);
        var second = Fingerprint(Result(55, Now.AddMinutes(3), reportedAt: 1_700_000_000), Now);

        Assert.IsNotNull(first);
        Assert.AreEqual(first, second);
        Assert.IsFalse(App.ShouldPresent(first, second));
    }

    [TestMethod]
    public void AChangedReadingValuePresents()
    {
        var first = Fingerprint(Result(55, Now, reportedAt: 1_700_000_000), Now);
        var changed = Fingerprint(Result(56, Now, reportedAt: 1_700_000_000), Now);

        Assert.AreNotEqual(first, changed);
        Assert.IsTrue(App.ShouldPresent(first, changed));
    }

    [TestMethod]
    public void ANewReportTimePresentsImmediatelyWithinTheSameMinute()
    {
        var first = Fingerprint(Result(55, Now, reportedAt: 1_700_000_000), Now);
        var reported = Fingerprint(Result(55, Now.AddSeconds(20), reportedAt: 1_700_000_030), Now);

        Assert.AreNotEqual(first, reported);
        Assert.IsTrue(App.ShouldPresent(first, reported));
    }

    [TestMethod]
    public void MinuteRolloverPresentsSoAgesAdvance()
    {
        var result = Result(55, Now, reportedAt: 1_700_000_000);
        var before = Fingerprint(result, Now);
        var after = Fingerprint(result, Now.AddSeconds(50));

        Assert.AreNotEqual(before, after);
        Assert.IsTrue(App.ShouldPresent(before, after));
    }

    [TestMethod]
    public void AChangedProbePresents()
    {
        var result = Result(55, Now, reportedAt: 1_700_000_000);
        var first = Fingerprint(result, Now, [1L]);
        var changed = Fingerprint(result, Now, [2L]);

        Assert.AreNotEqual(first, changed);
        Assert.IsTrue(App.ShouldPresent(first, changed));
    }

    [TestMethod]
    public void OverBudgetAndMissingFingerprintsFailOpen()
    {
        var result = Result(55, Now, reportedAt: 1_700_000_000);

        Assert.IsNull(App.PresentFingerprint(result, EmptyHistory, Now, NoProbes, budget: 1));
        Assert.IsTrue(App.ShouldPresent("hash", null));
        Assert.IsTrue(App.ShouldPresent(null, "hash"));
        Assert.IsTrue(App.ShouldPresent(null, null));
    }

    [TestMethod]
    public void ArtworkDeferralKeepsCollapsedExplicitArtworkUndrawn()
    {
        // Not loaded yet: always defer (XAML may not have applied the sizes either).
        Assert.IsTrue(CarArtwork.ShouldDeferDraw(false, double.NaN, double.NaN, 0, 0));
        Assert.IsTrue(CarArtwork.ShouldDeferDraw(false, 196, 92, 0, 0));
        // Loaded but the explicit box is collapsed to zero: off-spec diagram grids.
        Assert.IsTrue(CarArtwork.ShouldDeferDraw(true, 196, 92, 0, 0));
        Assert.IsTrue(CarArtwork.ShouldDeferDraw(true, double.NaN, 260, 0, 0));
        // Loaded and sized: draw now.
        Assert.IsFalse(CarArtwork.ShouldDeferDraw(true, 196, 92, 196, 92));
        Assert.IsFalse(CarArtwork.ShouldDeferDraw(true, double.NaN, 260, 700, 260));
        // Loaded auto-size draws at once: its size comes from its content, so deferring
        // until sized would deadlock it at zero height.
        Assert.IsFalse(CarArtwork.ShouldDeferDraw(true, double.NaN, double.NaN, 0, 0));
    }

    [TestMethod]
    public void ArtworkFlushWaitsForTheExplicitDimensions()
    {
        Assert.IsFalse(CarArtwork.IsSizedForDraw(196, 92, 196, 0));
        Assert.IsTrue(CarArtwork.IsSizedForDraw(196, 92, 196, 92));
        Assert.IsTrue(CarArtwork.IsSizedForDraw(double.NaN, 260, 0, 260));
        Assert.IsTrue(CarArtwork.IsSizedForDraw(double.NaN, double.NaN, 500, 0));
        Assert.IsFalse(CarArtwork.IsSizedForDraw(double.NaN, double.NaN, 0, 0));
    }

    [TestMethod]
    public void GalleryTileVisibilityIsRootIntersection()
    {
        Assert.IsTrue(CarGallery.TileOnScreen(10, 10, 200, 112, 800, 600));
        Assert.IsTrue(CarGallery.TileOnScreen(700, 500, 200, 112, 800, 600));
        Assert.IsFalse(CarGallery.TileOnScreen(10, 600, 200, 112, 800, 600));
        Assert.IsFalse(CarGallery.TileOnScreen(800, 10, 200, 112, 800, 600));
        Assert.IsFalse(CarGallery.TileOnScreen(-200, 10, 200, 112, 800, 600));
        Assert.IsTrue(CarGallery.TileOnScreen(-100, 10, 200, 112, 800, 600));
    }

    [TestMethod]
    public void GatesAreWiredIntoPresentAndDrawPaths()
    {
        var refresh = AppSource("App.Refresh.cs");
        StringAssert.Contains(refresh, "var fingerprint = BuildPresentFingerprint(result, historyForPresent);");
        StringAssert.Contains(refresh, "if (!ShouldPresent(lastPresentFingerprint, fingerprint)");
        StringAssert.Contains(refresh, "skipped unchanged present");
        StringAssert.Contains(refresh, "lastPresentGateSnapshot = cleared;");
        StringAssert.Contains(refresh, "internal void InvalidatePresentGate()");

        var presentation = AppSource("MainWindow.Presentation.cs");
        StringAssert.Contains(presentation, "EnsurePresentGateWindowHook();");
        StringAssert.Contains(presentation, "app.InvalidatePresentGate();");

        var artwork = AppSource("Views/Controls/CarArtwork.cs");
        StringAssert.Contains(artwork, "ShouldDeferDraw(IsLoaded, Width, Height, ActualWidth, ActualHeight)");
        StringAssert.Contains(artwork, "HeroDecodePixelWidth = 1920");

        var gallery = AppSource("Views/Controls/CarGallery.cs");
        StringAssert.Contains(gallery, "TileImages.Get(render.Image.AbsoluteUri)");
        StringAssert.Contains(gallery, "TryDecodeTile(image, render)");
        StringAssert.Contains(gallery, "image.LayoutUpdated += OnLayout;");
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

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

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
