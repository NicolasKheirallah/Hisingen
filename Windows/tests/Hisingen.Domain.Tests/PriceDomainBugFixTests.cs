using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Regression tests for overlapping charging-session imports (BUG-23).</summary>
[TestClass]
public sealed class PriceDomainBugFixTests
{
    private static readonly DateTimeOffset Evening = new(2026, 3, 10, 18, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void PartiallyOverlappingMeasuredSessionIsNotCountedTwice()
    {
        var imports = new ChargingSessionImportSet();

        Assert.IsTrue(imports.Import(Measured(18, 20, 10)));
        Assert.IsFalse(imports.Import(Measured(19, 21, 4)));

        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(10, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void OverlapOfAnEstimateWithAMeasuredSessionKeepsTheMeasuredRecord()
    {
        var imports = new ChargingSessionImportSet();

        Assert.IsTrue(imports.Import(Estimated(18, 20, 9)));
        Assert.IsFalse(imports.Import(Measured(19, 21, 11)));

        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(EnergyProvenance.Measured, imports.Sessions[0].Provenance);
        Assert.AreEqual(11, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void EstimateOverlappingAMeasuredSessionDoesNotReplaceIt()
    {
        var imports = new ChargingSessionImportSet();

        Assert.IsTrue(imports.Import(Measured(18, 20, 10)));
        Assert.IsFalse(imports.Import(Estimated(19, 21, 8)));

        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(EnergyProvenance.Measured, imports.Sessions[0].Provenance);
        Assert.AreEqual(10, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void MeasuredSessionReplacesEveryEstimateItOverlaps()
    {
        var imports = new ChargingSessionImportSet();

        Assert.IsTrue(imports.Import(Estimated(18, 19, 3)));
        Assert.IsTrue(imports.Import(Estimated(19, 20, 4)));
        Assert.IsFalse(imports.Import(Measured(18.5, 19.5, 6)));

        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(EnergyProvenance.Measured, imports.Sessions[0].Provenance);
        Assert.AreEqual(6, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void BackToBackSessionsThatOnlyTouchAreBothKept()
    {
        var imports = new ChargingSessionImportSet();

        Assert.AreEqual(2, imports.ImportAll([Measured(18, 20, 10), Measured(20, 22, 5)]));

        Assert.AreEqual(2, imports.Count);
        Assert.AreEqual(15, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void OverlapOnADifferentChargerIsNotADuplicate()
    {
        var imports = new ChargingSessionImportSet();

        Assert.AreEqual(2, imports.ImportAll([
            Measured(18, 20, 10, "charger-1"),
            Measured(19, 21, 5, "charger-2")
        ]));

        Assert.AreEqual(15, imports.TotalEnergyKwh, 1e-9);
    }

    private static NormalizedChargingSession Measured(
        double startHour, double endHour, double energy, string chargerId = "charger-1") =>
        NormalizedChargingSession.Measured(
            ChargerKind.NexBlue, chargerId, At(startHour), At(endHour), energy);

    private static NormalizedChargingSession Estimated(
        double startHour, double endHour, double energy, string chargerId = "charger-1") =>
        NormalizedChargingSession.Estimated(
            ChargerKind.NexBlue, chargerId, At(startHour), At(endHour), energy);

    private static DateTimeOffset At(double hour) => Evening.AddMinutes((hour - 18) * 60);
}
