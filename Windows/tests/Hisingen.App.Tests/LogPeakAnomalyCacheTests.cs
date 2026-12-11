using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The Log detail panel's peak-anomaly memoization: the full anomaly computation runs once
/// per applied session list, not on every detail refresh, and a new list (or a changed
/// saved-location list) recomputes it. No page is constructed.
/// </summary>
[TestClass]
public sealed class LogPeakAnomalyCacheTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static HistoryChargingSession[] Sessions() =>
    [
        new("a", Start, LocationName: "Home", PeakPowerKw: 50),
        new("b", Start.AddDays(1), LocationName: "Home", PeakPowerKw: 50),
        new("c", Start.AddDays(2), LocationName: "Home", PeakPowerKw: 50),
        new("d", Start.AddDays(3), LocationName: "Home", PeakPowerKw: 12)
    ];

    private static SessionPeakAnomalyCache CountingCache(out Func<int> computations)
    {
        var count = 0;
        var cache = new SessionPeakAnomalyCache((sessions, _) =>
        {
            count++;
            return new HashSet<string>(StringComparer.Ordinal) { "d" };
        });
        computations = () => count;
        return cache;
    }

    [TestMethod]
    public void SameListsComputeOnceAcrossManyDetailRefreshes()
    {
        var sessions = Sessions();
        var savedLocations = Array.Empty<HistoryInsights.SavedChargingLocation>();
        var cache = CountingCache(out var computations);

        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));
        Assert.IsFalse(cache.Contains("a", sessions, savedLocations));
        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));

        Assert.AreEqual(1, computations());
    }

    [TestMethod]
    public void NewSessionListReferenceRecomputes()
    {
        var sessions = Sessions();
        var savedLocations = Array.Empty<HistoryInsights.SavedChargingLocation>();
        var cache = CountingCache(out var computations);

        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));
        Assert.IsTrue(cache.Contains("d", sessions.ToArray(), savedLocations));

        Assert.AreEqual(2, computations());
    }

    [TestMethod]
    public void SessionListThatGrowsInPlaceRecomputes()
    {
        var sessions = Sessions().ToList();
        var savedLocations = Array.Empty<HistoryInsights.SavedChargingLocation>();
        var cache = CountingCache(out var computations);

        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));
        sessions.Add(new HistoryChargingSession(
            "e", Start.AddDays(4), LocationName: "Home", PeakPowerKw: 50));
        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));

        Assert.AreEqual(2, computations());
    }

    [TestMethod]
    public void NewSavedLocationsReferenceRecomputes()
    {
        var sessions = Sessions();
        var savedLocations = Array.Empty<HistoryInsights.SavedChargingLocation>();
        var cache = CountingCache(out var computations);

        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));
        var withHome = new[] { new HistoryInsights.SavedChargingLocation("Home") };
        Assert.IsTrue(cache.Contains("d", sessions, withHome));

        Assert.AreEqual(2, computations());
    }

    [TestMethod]
    public void DefaultCacheFlagsTheSameSessionsAsTheDomainComputation()
    {
        var cache = new SessionPeakAnomalyCache();
        var sessions = Sessions();
        var savedLocations = Array.Empty<HistoryInsights.SavedChargingLocation>();

        Assert.IsTrue(cache.Contains("d", sessions, savedLocations));
        Assert.IsFalse(cache.Contains("a", sessions, savedLocations));
        Assert.IsFalse(cache.Contains("missing", sessions, savedLocations));
    }
}
