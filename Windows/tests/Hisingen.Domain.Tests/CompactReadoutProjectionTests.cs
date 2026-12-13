using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class CompactReadoutProjectionTests
{
    [TestMethod]
    public void MissingReadingIsUnavailableEverywhere()
    {
        var readouts = CompactReadoutProjection.Project(null);

        Assert.IsFalse(readouts.Battery.HasValue);
        Assert.IsFalse(readouts.Charge.HasValue);
        Assert.IsFalse(readouts.Target.HasValue);
        Assert.IsFalse(readouts.Power.HasValue);
        Assert.IsFalse(readouts.IsLiveCharging);
        Assert.AreEqual("Unavailable", readouts.Battery.DisplayText);
    }

    [TestMethod]
    public void UnknownBatteryAndTargetStayUnknownNotZero()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            null, DomainChargingState.Idle, null, null));

        Assert.IsFalse(readouts.Battery.HasValue);
        Assert.IsFalse(readouts.Target.HasValue);
        Assert.AreEqual("Idle", readouts.Charge.DisplayText);
    }

    [TestMethod]
    public void NonFiniteOrOutOfRangeValuesAreUnknown()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            double.NaN, DomainChargingState.Idle, 120d, double.PositiveInfinity));

        Assert.IsFalse(readouts.Battery.HasValue);
        Assert.IsFalse(readouts.Target.HasValue);
        Assert.IsFalse(readouts.Power.HasValue);
    }

    [TestMethod]
    public void BatteryAndTargetAreRoundedPercentages()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            73.6, DomainChargingState.Idle, 80d, null));

        Assert.AreEqual("74%", readouts.Battery.DisplayText);
        Assert.AreEqual("80%", readouts.Target.DisplayText);
    }

    [TestMethod]
    public void ChargingShowsOnlyWithActiveStateAndPositivePower()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d));

        Assert.IsTrue(readouts.IsLiveCharging);
        Assert.AreEqual("Charging", readouts.Charge.DisplayText);
        Assert.AreEqual("11.0 kW", readouts.Power.DisplayText);
    }

    [TestMethod]
    public void SmartChargingWithPowerIsLive()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.SmartCharging, null, 800d));

        Assert.IsTrue(readouts.IsLiveCharging);
        Assert.AreEqual("800 W", readouts.Power.DisplayText);
    }

    [TestMethod]
    public void ChargingWithZeroOrUnknownPowerIsNotLive()
    {
        var zero = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, null, 0d));
        var unknown = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, null, null));

        Assert.IsFalse(zero.IsLiveCharging);
        Assert.IsFalse(zero.Charge.HasValue);
        Assert.IsFalse(zero.Power.HasValue);
        Assert.IsFalse(unknown.IsLiveCharging);
        Assert.IsFalse(unknown.Charge.HasValue);
    }

    [TestMethod]
    public void PowerWithoutActiveChargingStateIsNotLive()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            90d, DomainChargingState.Complete, null, 3_000d));

        Assert.IsFalse(readouts.IsLiveCharging);
        Assert.IsFalse(readouts.Power.HasValue);
        Assert.AreEqual("Complete", readouts.Charge.DisplayText);
    }

    [TestMethod]
    public void UnknownChargingStateIsUnavailable()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            40d, DomainChargingState.Unknown, null, null));

        Assert.IsFalse(readouts.Charge.HasValue);
        Assert.AreEqual("Unavailable", readouts.Charge.DisplayText);
    }

    private static readonly DateTimeOffset Checked = new(2026, 11, 29, 9, 30, 0, TimeSpan.FromHours(1));

    // A fixed zone keeps clock text independent of the machine running the tests.
    private static readonly TimeZoneInfo PlusOne =
        TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");

    [TestMethod]
    public void NoCarMeansNoCarState()
    {
        Assert.IsFalse(CompactReadoutProjection.Project(null).HasCar);
        Assert.IsTrue(CompactReadoutProjection.Project(new CompactVehicleReading(
            null, DomainChargingState.Unknown, null, null)).HasCar);
    }

    [TestMethod]
    public void MissingRangeAndDepartureStayUnavailable()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null));

        Assert.IsFalse(readouts.Range.HasValue);
        Assert.AreEqual("Unavailable", readouts.Range.DisplayText);
        Assert.IsFalse(readouts.Departure.HasValue);
    }

    [TestMethod]
    public void RangeAndDepartureAreFormatted()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, RangeKm: 312.4,
            NextDeparture: new DateTimeOffset(2026, 11, 30, 7, 5, 0, TimeSpan.FromHours(1)), Zone: PlusOne));

        Assert.AreEqual("312 km", readouts.Range.DisplayText);
        Assert.AreEqual("07:05", readouts.Departure.DisplayText);

        var imperial = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, RangeKm: 312.4,
            DistanceUnit: DistanceUnit.Miles));
        Assert.AreEqual("194 mi", imperial.Range.DisplayText);
    }

    [TestMethod]
    public void LastKnownTimeIsWhenTheCarReportedNotWhenItWasChecked()
    {
        var reported = new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
        var checkedAt = reported.AddHours(5);
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, CheckedAt: checkedAt, IsStale: true,
            Zone: PlusOne, ReportedAt: reported, Now: checkedAt));

        Assert.AreEqual("07:00", readouts.CheckedAtClock);
    }

    [TestMethod]
    public void LastKnownTimeCarriesTheDateWhenItIsNotToday()
    {
        var reported = new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, IsCached: true,
            Zone: PlusOne, ReportedAt: reported, Now: reported.AddDays(2)));

        StringAssert.StartsWith(readouts.CheckedAtClock, "30 ");
        StringAssert.EndsWith(readouts.CheckedAtClock, "07:00");
    }

    [TestMethod]
    public void LastKnownTimeIsAbsentWhenTheCarGaveNone()
    {
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null,
            CheckedAt: new DateTimeOffset(2026, 11, 30, 11, 0, 0, TimeSpan.Zero), IsCached: true));

        Assert.IsNull(readouts.CheckedAtClock);
    }

    [TestMethod]
    public void TimesFollowReaderZoneAndClockCycle()
    {
        var utcReading = new DateTimeOffset(2026, 11, 30, 18, 5, 0, TimeSpan.Zero);
        var twelve = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, CheckedAt: utcReading, ReportedAt: utcReading, IsOffline: true,
            NextDeparture: utcReading, Clock: ClockCycle.TwelveHour, Zone: PlusOne));
        var twentyFour = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, CheckedAt: utcReading, NextDeparture: utcReading,
            Zone: PlusOne));

        Assert.AreEqual("07:05 PM", twelve.Departure.DisplayText);
        Assert.AreEqual("07:05 PM", twelve.CheckedAtClock);
        Assert.AreEqual("19:05", twentyFour.Departure.DisplayText);
    }

    [TestMethod]
    public void NegativeOrNonFiniteRangeIsUnavailable()
    {
        foreach (var range in new[] { -1d, double.NaN, double.PositiveInfinity })
        {
            var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
                50d, DomainChargingState.Idle, null, null, RangeKm: range));
            Assert.IsFalse(readouts.Range.HasValue);
        }
    }

    [TestMethod]
    public void FinishShowsOnlyWhileCharging()
    {
        var charging = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d, CheckedAt: Checked, MinutesToTarget: 95d,
            Zone: PlusOne));
        var resting = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, 80d, null, CheckedAt: Checked, MinutesToTarget: 95d));
        var noEstimate = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d, CheckedAt: Checked));

        Assert.AreEqual("11:05", charging.Finish.DisplayText);
        Assert.IsFalse(resting.Finish.HasValue);
        Assert.IsFalse(noEstimate.Finish.HasValue);
    }

    [TestMethod]
    public void OfflineOrCachedReadingIsLastKnownAndNeverLive()
    {
        var offline = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d, IsOffline: true, CheckedAt: Checked,
            MinutesToTarget: 30d, IsLocked: true, ClimateActive: false));
        var cached = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d, IsCached: true));

        Assert.IsTrue(offline.IsLastKnown);
        Assert.IsTrue(offline.IsOffline);
        Assert.IsFalse(offline.IsLiveCharging);
        Assert.IsFalse(offline.Finish.HasValue);
        Assert.AreEqual(CompactControlVerb.None, offline.LockVerb);
        Assert.AreEqual(CompactControlVerb.None, offline.ClimateVerb);
        Assert.IsTrue(cached.IsLastKnown);
        Assert.IsFalse(cached.IsOffline);
        Assert.IsFalse(cached.IsLiveCharging);
    }

    [TestMethod]
    public void StaleByAgeReadingIsLastKnownNeverLiveAndNamesReportedState()
    {
        var stale = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, 11_000d, IsStale: true, CheckedAt: Checked,
            MinutesToTarget: 30d, IsLocked: true, ClimateActive: false));

        Assert.IsTrue(stale.IsStale);
        Assert.IsTrue(stale.IsLastKnown);
        Assert.IsFalse(stale.IsLiveCharging);
        Assert.IsFalse(stale.Power.HasValue);
        Assert.IsFalse(stale.Finish.HasValue);
        Assert.AreEqual("Charging", stale.Charge.DisplayText);
        Assert.AreEqual(CompactControlVerb.None, stale.LockVerb);
        Assert.AreEqual(CompactControlVerb.None, stale.ClimateVerb);
        Assert.AreEqual(CompactControlVerb.None, stale.ChargingVerb);
    }

    [TestMethod]
    public void StaleSmartChargingNamesSmartChargingButIsNotLive()
    {
        var stale = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.SmartCharging, 80d, 7_400d, IsStale: true));

        Assert.IsFalse(stale.IsLiveCharging);
        Assert.AreEqual("Smart charging", stale.Charge.DisplayText);
    }

    [TestMethod]
    public void StaleChargingWithoutPowerStaysUnavailable()
    {
        var stale = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, 80d, null, IsStale: true));

        Assert.IsFalse(stale.IsLiveCharging);
        Assert.IsFalse(stale.Charge.HasValue);
    }

    [TestMethod]
    public void ControlVerbsFollowReportedState()
    {
        var locked = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, null, null, IsLocked: true, ClimateActive: true));
        var unlocked = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Paused, null, null, IsLocked: false, ClimateActive: false));
        var unknown = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, null, null));
        var live = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Charging, null, 7_000d));

        Assert.AreEqual(CompactControlVerb.Unlock, locked.LockVerb);
        Assert.AreEqual(CompactControlVerb.StopClimate, locked.ClimateVerb);
        Assert.AreEqual(CompactControlVerb.Lock, unlocked.LockVerb);
        Assert.AreEqual(CompactControlVerb.StartClimate, unlocked.ClimateVerb);
        Assert.AreEqual(CompactControlVerb.ChargeNow, unlocked.ChargingVerb);
        Assert.AreEqual(CompactControlVerb.None, unknown.LockVerb);
        Assert.AreEqual(CompactControlVerb.None, unknown.ClimateVerb);
        Assert.AreEqual(CompactControlVerb.None, live.ChargingVerb);
    }

    [TestMethod]
    public void CarsAndSelectionPassThrough()
    {
        var cars = new[] { new CompactCar("a", "XC40"), new CompactCar("b", "Polestar 2") };
        var readouts = CompactReadoutProjection.Project(new CompactVehicleReading(
            50d, DomainChargingState.Idle, null, null, ModelName: " XC40 ", Cars: cars, SelectedCarId: "b"));

        Assert.AreEqual(2, readouts.Cars.Count);
        Assert.AreEqual("b", readouts.SelectedCarId);
        Assert.AreEqual("XC40", readouts.ModelName);
    }

    [TestMethod]
    public void FlagStaysNullWhenNotReported()
    {
        var values = new Dictionary<string, double?> { ["a"] = 1d, ["b"] = 0d, ["c"] = null };

        Assert.AreEqual(true, CompactVehicleReading.Flag(values, "a"));
        Assert.AreEqual(false, CompactVehicleReading.Flag(values, "b"));
        Assert.IsNull(CompactVehicleReading.Flag(values, "c", "missing"));
        Assert.IsNull(CompactVehicleReading.Flag(null, "a"));
    }
}
