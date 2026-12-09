using System.Collections.Generic;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class CarTelemetryTests
{
    [TestMethod]
    public void ParkingReadsTheSuppliedFields()
    {
        var readings = CarTelemetry.Parking(new Dictionary<string, double?>
        {
            [CarTelemetry.AltitudeKey] = 128,
            [CarTelemetry.SpeedKey] = 42,
            [CarTelemetry.HeadingKey] = 225,
            [CarTelemetry.AccuracyKey] = 4
        });

        Assert.AreEqual(128d, readings.AltitudeMeters);
        Assert.AreEqual(42d, readings.SpeedKmh);
        Assert.AreEqual(225d, readings.HeadingDegrees);
        Assert.AreEqual(4d, readings.AccuracyMeters);
        Assert.IsFalse(readings.IsEmpty);
    }

    [TestMethod]
    public void ParkingLeavesAbsentAndOutOfRangeValuesOut()
    {
        var readings = CarTelemetry.Parking(new Dictionary<string, double?>
        {
            [CarTelemetry.AltitudeKey] = 50_000,
            [CarTelemetry.SpeedKey] = -1,
            [CarTelemetry.HeadingKey] = 361,
            [CarTelemetry.AccuracyKey] = 0
        });

        Assert.IsTrue(readings.IsEmpty);
    }

    [TestMethod]
    public void ParkingWithoutValuesIsEmpty()
    {
        Assert.IsTrue(CarTelemetry.Parking(null).IsEmpty);
        Assert.IsTrue(CarTelemetry.Parking(new Dictionary<string, double?>()).IsEmpty);
    }

    [TestMethod]
    public void BrakePadReadsTheDecoderCodes()
    {
        Assert.AreEqual(CarBrakePadState.Normal, CarTelemetry.BrakePad(0));
        Assert.AreEqual(CarBrakePadState.Low, CarTelemetry.BrakePad(1));
        Assert.IsNull(CarTelemetry.BrakePad(null));
        Assert.IsNull(CarTelemetry.BrakePad(2));
    }

    [TestMethod]
    public void CardinalNormalizesEveryHeading()
    {
        Assert.AreEqual("N", CarTelemetry.Cardinal(0));
        Assert.AreEqual("NE", CarTelemetry.Cardinal(45));
        Assert.AreEqual("E", CarTelemetry.Cardinal(90));
        Assert.AreEqual("SW", CarTelemetry.Cardinal(225));
        Assert.AreEqual("N", CarTelemetry.Cardinal(360));
        Assert.AreEqual("NW", CarTelemetry.Cardinal(-45));
    }
}
