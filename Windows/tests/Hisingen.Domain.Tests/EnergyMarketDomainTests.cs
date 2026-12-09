using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>The market, forecast, carbon and plan shapes the energy adapters fill.</summary>
[TestClass]
public sealed class EnergyMarketDomainTests
{
    [TestMethod]
    public void EuropeanZonesCarryTheirEicCalendarAndCurrency()
    {
        Assert.AreEqual("10YNO-1--------2", EuropeanSpotZone.No1.Eic());
        Assert.AreEqual("NO1", EuropeanSpotZone.No1.RawValue());
        Assert.AreEqual("10Y1001A1001A82H", EuropeanSpotZone.DeLu.Eic());
        Assert.AreEqual("NOK", EuropeanSpotZone.No5.CurrencyCode());
        Assert.AreEqual("DKK", EuropeanSpotZone.Dk2.CurrencyCode());
        Assert.AreEqual("EUR", EuropeanSpotZone.Fi.CurrencyCode());
        Assert.AreEqual("Europe/Helsinki", EuropeanSpotZone.Fi.TimeZoneId());
        Assert.AreEqual(EuropeanSpotZone.DeLu, EuropeanSpotZones.FromRaw("de-lu"));
        Assert.IsNull(EuropeanSpotZones.FromRaw("SE3"), "A Swedish elspot zone is not a European A44 zone.");
    }

    [TestMethod]
    public void SpotPointRefusesAZeroLengthSlot()
    {
        var start = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.IsTrue(new SpotPricePoint(start, start.AddHours(1), 0.42).IsUsable);
        Assert.IsFalse(new SpotPricePoint(start, start, 0.42).IsUsable);
        Assert.IsFalse(new SpotPricePoint(start, start.AddHours(1), double.NaN).IsUsable);
        Assert.AreEqual(0.42, new SpotPricePoint(start, start.AddHours(1), 0.42).ToPlannerSlot().SekPerKwh);
    }

    [TestMethod]
    public void SolarForecastWindowKeepsOnlyIntersectingHours()
    {
        var start = new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero);
        var forecast = new SolarForecast(new[]
        {
            new SolarForecastPoint(start, 0, null),
            new SolarForecastPoint(start.AddHours(1), 120, 140),
            new SolarForecastPoint(start.AddHours(2), 300, null)
        }, TimeZoneInfo.Utc);

        var window = forecast.PointsBetween(start.AddMinutes(30), start.AddHours(2).AddMinutes(1));

        Assert.AreEqual(3, window.Count, "An hour that overlaps the window is kept whole.");
        Assert.AreEqual(0d, window[0].WattsPerSquareMeter, 1e-9);
        Assert.AreEqual(120d, window[1].WattsPerSquareMeter, 1e-9);
        Assert.AreEqual(140d, window[1].TiltedWattsPerSquareMeter ?? -1, 1e-9);
        Assert.IsNull(window[2].TiltedWattsPerSquareMeter,
            "A missing tilted hour is never taken from the flat figure.");
        Assert.AreEqual(SolarForecastPoint.Interval, window[1].End - window[1].Start);
    }

    [TestMethod]
    public void GridCarbonBandsAndUsabilityFollowTheFigure()
    {
        var at = new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
        Assert.AreEqual(GridCarbonBand.VeryLow, Reading(49).Band); Assert.AreEqual(GridCarbonBand.Low, Reading(50).Band);
        Assert.AreEqual(GridCarbonBand.Moderate, Reading(150).Band);
        Assert.AreEqual(GridCarbonBand.High, Reading(300).Band);
        Assert.AreEqual(GridCarbonBand.VeryHigh, Reading(500).Band);
        Assert.IsTrue(Reading(123).IsUsable);
        Assert.IsFalse(new GridCarbonReading("SE-SE3", -1, at, "x").IsUsable);
        Assert.IsFalse(new GridCarbonReading(string.Empty, 10, at, "x").IsUsable);

        static GridCarbonReading Reading(double grams) =>
            new("SE-SE3", grams, null, GridCarbonReading.ElectricityMapsSource);
    }

    [TestMethod]
    public void PlanPhasesParseOnlyKnownTokensAndNameTheirTerminals()
    {
        Assert.AreEqual(HomePlanPhase.WaitingForPower, HomePlanPhases.FromRaw("waiting_for_power"));
        Assert.AreEqual(HomePlanPhase.Holding, HomePlanPhases.FromRaw("holding"));
        Assert.IsNull(HomePlanPhases.FromRaw("something_new"));
        Assert.AreEqual("waiting_for_power", HomePlanPhase.WaitingForPower.RawValue());
        Assert.IsTrue(HomePlanPhase.Complete.IsTerminal());
        Assert.IsTrue(HomePlanPhase.Cancelled.IsTerminal());
        Assert.IsTrue(HomePlanPhase.Expired.IsTerminal());
        Assert.IsFalse(HomePlanPhase.Charging.IsTerminal());
        Assert.AreEqual(HomePlanTargetKind.AddKwh, HomePlanTargetKinds.FromRaw("add_kwh"));
        Assert.AreEqual("reach_percent", HomePlanTargetKind.ReachPercent.RawValue());
        Assert.IsTrue(new HomePlanTarget(HomePlanTargetKind.AddKwh, 5).IsUsable);
        Assert.IsFalse(new HomePlanTarget(HomePlanTargetKind.AddKwh, 0).IsUsable);
    }

    [TestMethod]
    public void PlanOwnershipHonoursTheGraceAndThePlanId()
    {
        var submitted = new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
        var record = new HomeChargingPlanRecord
        {
            PlanId = "plan-1",
            Vin = "YV1ABC",
            ChargerId = "charger-1",
            Deadline = submitted.AddHours(2),
            SubmittedAt = submitted
        };

        Assert.IsTrue(HomeChargingOwnership.IsHomeAssistantOwned("yv1abc", record, submitted.AddHours(1)));
        Assert.IsTrue(HomeChargingOwnership.IsHomeAssistantOwned(
            "YV1ABC", record, record.Deadline + TimeSpan.FromMinutes(30)));
        Assert.IsFalse(HomeChargingOwnership.IsHomeAssistantOwned(
            "YV1ABC", record, record.Deadline + HomeChargingOwnership.GraceAfterDeadline));
        Assert.IsFalse(HomeChargingOwnership.IsHomeAssistantOwned("OTHER", record, submitted));

        var terminal = new HomeChargingPlanStatus { PlanId = "plan-1", Phase = HomePlanPhase.Complete };
        var ended = HomeChargingOwnership.Updated(record, terminal, submitted.AddHours(1));
        Assert.IsNotNull(ended);
        Assert.AreEqual(submitted.AddHours(1), ended!.EndedAt);

        var otherPlan = new HomeChargingPlanStatus { PlanId = "plan-2", Phase = HomePlanPhase.Complete };
        Assert.IsNull(HomeChargingOwnership.Updated(record, otherPlan, submitted.AddHours(1))?.EndedAt,
            "A status for another plan never closes this one.");

        var undated = new HomeChargingPlanStatus { Phase = HomePlanPhase.Complete };
        Assert.IsNull(HomeChargingOwnership.Updated(record, undated, submitted.AddHours(1))?.EndedAt,
            "A status with no plan id and no timestamp is not trusted.");
    }
}
