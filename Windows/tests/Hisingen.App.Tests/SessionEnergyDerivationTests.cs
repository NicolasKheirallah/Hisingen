using Hisingen.App.Views.History;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Sample-derived session energy in <see cref="App"/>: the trapezoidal integration mirrors the
/// charging ledger's rules (900-second maximum gap, clamped powers, paused handling), and a
/// derived total is known-estimated, never metered.
/// </summary>
[TestClass]
public sealed class SessionEnergyDerivationTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static LogChargeSample Sample(double minutes, double? powerKw, bool paused = false) =>
        new(Start.AddMinutes(minutes), PowerKw: powerKw, IsPaused: paused);

    private static HistoryChargingSession UnknownSession(double minutes = 60) => new(
        "session-1",
        Start,
        EnergyKwh: 0,
        EndedAt: Start.AddMinutes(minutes),
        EnergyKnown: false);

    [TestMethod]
    public void ConstantPowerIntegratesToExactTrapezoidEnergy()
    {
        var readings = Enumerable.Range(0, 7)
            .Select(step => Sample(step * 10, 12))
            .ToArray();

        var derived = App.DeriveSessionEnergyKwh(readings, Start, Start.AddMinutes(60));

        Assert.IsNotNull(derived);
        Assert.AreEqual(12d, derived.Value, 1e-9);
    }

    [TestMethod]
    public void RampIntegratesWithTrapezoidAverage()
    {
        var readings = new[] { Sample(0, 0), Sample(10, 24) };

        var derived = App.DeriveSessionEnergyKwh(readings);

        Assert.IsNotNull(derived);
        Assert.AreEqual(2d, derived.Value, 1e-9);
    }

    [TestMethod]
    public void GapBeyondLedgerCutoffContributesNothingAcrossTheGap()
    {
        var readings = new[]
        {
            Sample(0, 10),
            Sample(10, 10),
            Sample(40, 10),
            Sample(50, 10)
        };

        var derived = App.DeriveSessionEnergyKwh(readings);

        Assert.IsNotNull(derived);
        Assert.AreEqual(10d / 6 * 2, derived.Value, 1e-9);
    }

    [TestMethod]
    public void AllGapsLeaveEnergyUnknown()
    {
        var readings = new[] { Sample(0, 10), Sample(20, 10) };

        Assert.IsNull(App.DeriveSessionEnergyKwh(readings));
    }

    [TestMethod]
    public void SingleSampleAndEmptyReadingsStayUnknown()
    {
        Assert.IsNull(App.DeriveSessionEnergyKwh(new[] { Sample(0, 10) }));
        Assert.IsNull(App.DeriveSessionEnergyKwh(Array.Empty<LogChargeSample>()));

        var session = UnknownSession();
        var resolved = App.WithSampleDerivedEnergy(session, new[] { Sample(0, 10) });

        Assert.AreSame(session, resolved);
        Assert.IsFalse(resolved.HasKnownEnergy);
    }

    [TestMethod]
    public void StoredEnergyWinsOverDerivation()
    {
        var readings = Enumerable.Range(0, 7)
            .Select(step => Sample(step * 10, 12))
            .ToArray();
        var stored = new HistoryChargingSession(
            "session-1",
            Start,
            EnergyKwh: 7.5,
            EndedAt: Start.AddMinutes(60),
            EnergyKnown: true,
            EnergySource: "manual");

        var resolved = App.WithSampleDerivedEnergy(stored, readings);

        Assert.AreSame(stored, resolved);
        Assert.AreEqual(7.5, resolved.EnergyKwh, 1e-12);
        Assert.AreEqual("manual", resolved.EnergySource);
    }

    [TestMethod]
    public void WallboxEnergyWinsOverDerivation()
    {
        var readings = Enumerable.Range(0, 7)
            .Select(step => Sample(step * 10, 12))
            .ToArray();
        var session = new HistoryChargingSession(
            "session-1",
            Start,
            EnergyKwh: 0,
            WallboxEnergyKwh: 20,
            EndedAt: Start.AddMinutes(60),
            EnergyKnown: false);

        var resolved = App.WithSampleDerivedEnergy(session, readings);

        Assert.AreSame(session, resolved);
        Assert.AreEqual(20d, HistoryInsights.SessionEnergy(resolved).Kwh, 1e-12);
        Assert.AreEqual(Attribution.Measured, HistoryInsights.SessionEnergy(resolved).Source);
    }

    [TestMethod]
    public void DerivedSessionIsKnownButEstimated()
    {
        var readings = Enumerable.Range(0, 7)
            .Select(step => Sample(step * 10, 12))
            .ToArray();

        var resolved = App.WithSampleDerivedEnergy(UnknownSession(), readings);

        Assert.IsTrue(resolved.HasKnownEnergy);
        Assert.AreEqual(12d, resolved.EnergyKwh, 1e-9);
        Assert.AreEqual("observedPowerIntegration", resolved.EnergySource);
        var attributed = HistoryInsights.SessionEnergy(resolved);
        Assert.AreEqual(Attribution.Estimated, attributed.Source);
        Assert.IsTrue(attributed.IsEstimated);
        Assert.AreEqual(12d, attributed.Kwh, 1e-9);
    }

    [TestMethod]
    public void PausedStretchIntegratesOnlyItsBoundaryIntervals()
    {
        var readings = new[]
        {
            Sample(0, 10),
            Sample(10, 10),
            Sample(20, 0, paused: true),
            Sample(30, 0, paused: true),
            Sample(40, 10)
        };

        var derived = App.DeriveSessionEnergyKwh(readings);

        Assert.IsNotNull(derived);
        // 0-10 active, 10-20 into the first paused sample, 20-30 paused (nothing), 30-40 resume.
        Assert.AreEqual(10d / 6 + 5d / 6 + 5d / 6, derived.Value, 1e-9);
    }

    [TestMethod]
    public void SamplesOutsideTheSessionBoundsAreExcluded()
    {
        var readings = new[]
        {
            Sample(-10, 100),
            Sample(0, 10),
            Sample(10, 10),
            Sample(70, 100)
        };

        var derived = App.DeriveSessionEnergyKwh(readings, Start, Start.AddMinutes(60));

        Assert.IsNotNull(derived);
        Assert.AreEqual(10d / 6, derived.Value, 1e-9);
    }

    [TestMethod]
    public void UnorderedReadingsDeriveTheSameEnergyAsOrderedOnes()
    {
        // The fast path validates monotonicity and falls back to the filtered sort only when
        // the input is unordered; the result must match the ordered computation exactly.
        var readings = Enumerable.Range(0, 7)
            .Select(step => Sample(step * 10, 12))
            .Reverse()
            .ToArray();

        var derived = App.DeriveSessionEnergyKwh(readings, Start, Start.AddMinutes(60));

        Assert.IsNotNull(derived);
        Assert.AreEqual(12d, derived.Value, 1e-9);
    }

    [TestMethod]
    public void UnorderedReadingsStillRespectTheSessionBounds()
    {
        var readings = new[]
        {
            Sample(70, 100),
            Sample(10, 10),
            Sample(-10, 100),
            Sample(0, 10)
        };

        var derived = App.DeriveSessionEnergyKwh(readings, Start, Start.AddMinutes(60));

        Assert.IsNotNull(derived);
        Assert.AreEqual(10d / 6, derived.Value, 1e-9);
    }

    [TestMethod]
    public void DerivedEnergyMemoReusesUnchangedSampleSets()
    {
        var cache = new HistoryCoreCache((_, _) => "fp");
        var readings = Enumerable.Range(0, 7)
            .Select(step => Sample(step * 10, 12))
            .ToArray();
        var computes = 0;
        double? Compute()
        {
            computes++;
            return App.DeriveSessionEnergyKwh(readings, Start, Start.AddMinutes(60));
        }

        HistoryCoreCache.DerivedEnergyKey Key(int count, long lastTicks) => new(
            "example", "account-1", "TEST-VIN", "session-1",
            Start.UtcTicks, Start.AddMinutes(60).UtcTicks,
            count, Start.UtcTicks, lastTicks);

        var first = cache.GetOrComputeDerivedEnergy(Key(7, Start.AddMinutes(60).UtcTicks), Compute);
        var second = cache.GetOrComputeDerivedEnergy(Key(7, Start.AddMinutes(60).UtcTicks), Compute);

        Assert.AreEqual(1, computes);
        Assert.AreEqual(first, second);
        Assert.AreEqual(12d, first!.Value, 1e-9);

        // A grown sample set (the active session gained a sample) recomputes under a new key.
        cache.GetOrComputeDerivedEnergy(Key(8, Start.AddMinutes(70).UtcTicks), Compute);
        Assert.AreEqual(2, computes);
    }
}
