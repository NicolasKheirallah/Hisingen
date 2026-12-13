using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Producer vectors for the Now tyres card: with the tyre feature on the producer always emits
/// the card (no tyre keys in the snapshot still yields the honest DataUnavailable detail with
/// all-null readings, never invented values), iTPMS-only warnings classify as warning-level,
/// per-wheel pressures classify as measured, and with the feature off no card is emitted.
/// </summary>
[TestClass]
public sealed class NowTyresProducerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static NowTyreReading Wheel(string key, double? pressure, NowTyreWarning? warning) =>
        new(key, key, pressure, null, warning, null);

    private static NowTyreReading[] Wheels(params NowTyreReading[] readings) => readings;

    private static ReadingSnapshot Reading(params (string Key, double Value)[] values) =>
        new(Now,
            values.ToDictionary(value => value.Key, value => (double?)value.Value, StringComparer.Ordinal),
            Array.Empty<string>());

    /// <summary>Reads the wheels exactly as the producer does, through the shared telemetry keys.</summary>
    private static NowTyreReading[] ProducerReadings(ReadingSnapshot reading) =>
        NowTelemetry.Wheels.Select(wheel =>
        {
            var warning = NowTelemetry.Number(reading, NowTelemetry.TyreWarning(wheel)) switch
            {
                (int)NowTyreWarning.None => NowTyreWarning.None,
                (int)NowTyreWarning.Low => NowTyreWarning.Low,
                (int)NowTyreWarning.VeryLow => NowTyreWarning.VeryLow,
                (int)NowTyreWarning.High => NowTyreWarning.High,
                (int)NowTyreWarning.SensorFault => NowTyreWarning.SensorFault,
                _ => (NowTyreWarning?)null
            };
            return Wheel(wheel,
                NowTelemetry.Number(reading, NowTelemetry.TyrePressure(wheel)), warning);
        }).ToArray();

    [TestMethod]
    public void NoTyreKeysStillEmitsCardWithDataUnavailableDetail()
    {
        var readings = ProducerReadings(Reading(("batteryChargeLevelPercent", 50d)));

        Assert.IsTrue(readings.All(reading => reading.PressureKpa is null && reading.Warning is null));
        var (kind, warningLevelOnly) = App.TyreSummaryOf(readings);
        Assert.AreEqual(TyreSummaryKind.DataUnavailable, kind);
        Assert.IsTrue(warningLevelOnly);
        Assert.IsTrue(App.TyresCardEmitted(new HashSet<NowFeatureFlag> { NowFeatureFlag.TyreAndWarnings }));
    }

    [TestMethod]
    public void ItpmsOnlyWarningsClassifyAsWarningLevel()
    {
        var readings = ProducerReadings(Reading(
            (NowTelemetry.TyreWarning("frontLeft"), (double)NowTyreWarning.Low),
            (NowTelemetry.TyreWarning("frontRight"), (double)NowTyreWarning.None),
            (NowTelemetry.TyreWarning("rearLeft"), (double)NowTyreWarning.None),
            (NowTelemetry.TyreWarning("rearRight"), (double)NowTyreWarning.None)));

        var (kind, warningLevelOnly) = App.TyreSummaryOf(readings);
        Assert.AreEqual(TyreSummaryKind.CheckPressure, kind);
        Assert.IsTrue(warningLevelOnly);

        var clear = App.TyreSummaryOf(Wheels(
            Wheel("frontLeft", null, NowTyreWarning.None),
            Wheel("frontRight", null, NowTyreWarning.None),
            Wheel("rearLeft", null, NowTyreWarning.None),
            Wheel("rearRight", null, NowTyreWarning.None)));
        Assert.AreEqual(TyreSummaryKind.NoWarningsReported, clear.Kind);
        Assert.IsTrue(clear.WarningLevelOnly);

        // An iTPMS car whose wheels all stayed silent has said nothing, not "no warnings".
        var silent = App.TyreSummaryOf(Wheels(
            Wheel("frontLeft", null, null),
            Wheel("frontRight", null, null),
            Wheel("rearLeft", null, null),
            Wheel("rearRight", null, null)));
        Assert.AreEqual(TyreSummaryKind.DataUnavailable, silent.Kind);
        Assert.IsTrue(silent.WarningLevelOnly);
    }

    [TestMethod]
    public void PerWheelPressuresClassifyAsMeasured()
    {
        var readings = ProducerReadings(Reading(
            (NowTelemetry.TyrePressure("frontLeft"), 210d),
            (NowTelemetry.TyrePressure("frontRight"), 215d),
            (NowTelemetry.TyrePressure("rearLeft"), 220d),
            (NowTelemetry.TyrePressure("rearRight"), 225d),
            (NowTelemetry.TyreWarning("frontLeft"), (double)NowTyreWarning.None)));

        var (kind, warningLevelOnly) = App.TyreSummaryOf(readings);
        Assert.AreEqual(TyreSummaryKind.EverythingGood, kind);
        Assert.IsFalse(warningLevelOnly);

        var partial = App.TyreSummaryOf(Wheels(
            Wheel("frontLeft", 210d, NowTyreWarning.None),
            Wheel("frontRight", 215d, null),
            Wheel("rearLeft", null, null),
            Wheel("rearRight", null, null)));
        Assert.AreEqual(TyreSummaryKind.NoWarningsReported, partial.Kind);
        Assert.IsFalse(partial.WarningLevelOnly);
    }

    [TestMethod]
    public void SensorFaultWinsOverEveryOtherVerdict()
    {
        var fault = App.TyreSummaryOf(Wheels(
            Wheel("frontLeft", 210d, NowTyreWarning.SensorFault),
            Wheel("frontRight", 215d, NowTyreWarning.Low),
            Wheel("rearLeft", 220d, NowTyreWarning.None),
            Wheel("rearRight", 225d, NowTyreWarning.None)));
        Assert.AreEqual(TyreSummaryKind.SensorFault, fault.Kind);
        Assert.IsFalse(fault.WarningLevelOnly);
    }

    [TestMethod]
    public void FeatureOffEmitsNoTyresCard()
    {
        Assert.IsFalse(App.TyresCardEmitted(new HashSet<NowFeatureFlag>()));
        Assert.IsFalse(App.TyresCardEmitted(new HashSet<NowFeatureFlag> { NowFeatureFlag.VehicleHealth }));
        Assert.IsTrue(App.TyresCardEmitted(new HashSet<NowFeatureFlag> { NowFeatureFlag.TyreAndWarnings }));
    }
}
