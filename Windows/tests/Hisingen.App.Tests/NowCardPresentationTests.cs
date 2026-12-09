using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Pure presentation vectors for the rebuilt Now cards. The UI mounts these strings and rows;
/// keeping the decisions here lets the warning matrix and charging vocabulary stay testable.
/// </summary>
[TestClass]
public sealed class NowCardPresentationTests
{
    [TestMethod]
    public void ExceptionRowsCoverEveryReportedCategoryAndRouteToItsAnchor()
    {
        var rows = NowExceptionPresentation.Rows(new NowExceptionInputs(
            AlarmTriggered: true,
            VehicleAvailable: false,
            ConnectivityReason: "Asleep",
            ServiceWarning: true,
            FluidWarnings: new[] { "Brake fluid warning" },
            Openings: new[]
            {
                new NowOpeningAttention("Front left door", true),
                new NowOpeningAttention("Hood", false)
            },
            TyresNeedingAttention: 2,
            HealthWarnings: new[]
            {
                new NowHealthWarning("Low-voltage battery warning", "battery-health")
            },
            ClimateError: "Reported by the car",
            ClimateWarning: "Reported by the car",
            TimerSync: "Climate timer change not confirmed",
            SoftwareFailed: true));

        CollectionAssert.AreEqual(
            new[]
            {
                "openings", "connectivity", "service", "fluids", "openings", "tyres",
                "battery-health", "climate", "climate", "controls-ota", "ota"
            },
            rows.Select(row => row.AnchorId!).ToArray());
        Assert.HasCount(11, rows);
        StringAssert.Contains(rows[4].Text, "Front left door");
        Assert.IsFalse(rows.Any(row => row.Text.Contains("Hood", StringComparison.Ordinal)));
        Assert.AreEqual(ViewSurface.Plan, rows[9].Destination);
    }

    [TestMethod]
    public void NoReportedExceptionLeavesTheCardEmpty()
    {
        Assert.AreEqual(0, NowExceptionPresentation.Rows(new NowExceptionInputs()).Count);
    }

    [TestMethod]
    public void TyreTemperatureNoteOnlySpeaksBeyondTenDegreesFromReference()
    {
        Assert.IsNull(NowTyreTemperature.Note(new[] { 240d, 242d }, 20));
        Assert.IsNull(NowTyreTemperature.Note(new[] { 240d }, 12));
        Assert.IsNull(NowTyreTemperature.Note(Array.Empty<double>(), 5));

        var cold = NowTyreTemperature.Note(new[] { 240d, 240d }, 5);
        Assert.IsNotNull(cold);
        Assert.IsTrue(cold < 0);
        var hot = NowTyreTemperature.Note(new[] { 240d }, 35);
        Assert.IsNotNull(hot);
        Assert.IsTrue(hot > 0);
    }

    [TestMethod]
    public void ChargingVocabularyCoversEveryWireCodeItCanRender()
    {
        Assert.AreEqual("AC", NowChargingText.Type(2));
        Assert.AreEqual("DC", NowChargingText.Type(3));
        Assert.AreEqual("Providing power", NowChargingText.PowerState(4));
        Assert.AreEqual("Fault", NowChargingText.PowerState(5));
        Assert.AreEqual("Daily", NowChargingText.TargetMode(1));
        Assert.AreEqual("Long trip", NowChargingText.TargetMode(2));
        Assert.AreEqual("Custom", NowChargingText.TargetMode(3));
        Assert.AreEqual("42 min", NowChargingText.Duration(41.2));
        Assert.AreEqual("1 h 15 min", NowChargingText.Duration(75));
        Assert.AreEqual($"{12.3:0.#} kWh", NowChargingText.Energy(12_300));
    }

    [TestMethod]
    public void BottleneckNamesOnlyAProvedCause()
    {
        Assert.AreEqual("Charging is paused.",
            NowChargingText.Bottleneck(0, 16, 16, 4, charging: false, paused: true));
        Assert.AreEqual("The charging power module reported a fault.",
            NowChargingText.Bottleneck(0, 16, 16, 5, charging: true, paused: false));
        Assert.AreEqual("Charging is at the car's current limit.",
            NowChargingText.Bottleneck(11_000, 16, 16, 4, charging: true, paused: false));
        Assert.IsNull(NowChargingText.Bottleneck(11_000, 8, 16, 4, charging: true, paused: false));
    }

    [TestMethod]
    public void TyreReadingsDistinguishMeasuredPressureFromAnItpmsWarning()
    {
        var measured = new NowTyreReading("frontLeft", "Front left", 240, 250,
            NowTyreWarning.None, "No pressure warning")
        {
            PressureText = "240 kPa",
            ReferenceText = "250 kPa"
        };
        var itpms = new NowTyreReading("frontRight", "Front right", null, null,
            NowTyreWarning.Low, "Low pressure");
        var fault = new NowTyreReading("rearLeft", "Rear left", null, null,
            NowTyreWarning.SensorFault, "Sensor fault");

        Assert.IsFalse(measured.NeedsAttention);
        Assert.AreEqual("240 kPa", measured.PressureText);
        Assert.AreEqual("250 kPa", measured.ReferenceText);
        Assert.IsTrue(itpms.NeedsAttention);
        Assert.IsTrue(fault.NeedsAttention);
    }
}
