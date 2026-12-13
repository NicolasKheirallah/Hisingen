using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ClimateCommandParametersTests
{
    [TestMethod]
    public void EverySupportedSeatAndWheelIsSentWithTheSavedTemperature()
    {
        var values = ClimateCommandParameters.Build(
            supportsTemperature: true,
            supportsFrontSeats: true,
            supportsRearSeats: true,
            supportsSteeringWheel: true,
            temperatureCelsius: 22.5,
            frontLeftSeat: 3,
            frontRightSeat: 1,
            rearLeftSeat: 2,
            rearRightSeat: 0,
            steeringWheel: 1);

        Assert.AreEqual("22.5", values[ClimateCommandParameters.Temperature]);
        Assert.AreEqual("3", values[ClimateCommandParameters.FrontLeftSeat]);
        Assert.AreEqual("1", values[ClimateCommandParameters.FrontRightSeat]);
        Assert.AreEqual("2", values[ClimateCommandParameters.RearLeftSeat]);
        Assert.AreEqual("0", values[ClimateCommandParameters.RearRightSeat]);
        Assert.AreEqual("1", values[ClimateCommandParameters.SteeringWheel]);
    }

    [TestMethod]
    public void FieldsTheProviderOrVehicleDidNotAdvertiseAreStripped()
    {
        var volvo = ClimateCommandParameters.Build(
            supportsTemperature: false,
            supportsFrontSeats: false,
            supportsRearSeats: false,
            supportsSteeringWheel: false,
            temperatureCelsius: 21,
            frontLeftSeat: 3,
            frontRightSeat: 3,
            rearLeftSeat: 3,
            rearRightSeat: 3,
            steeringWheel: 1);
        Assert.AreEqual(0, volvo.Count);

        var temperatureOnly = ClimateCommandParameters.Build(
            supportsTemperature: true,
            supportsFrontSeats: false,
            supportsRearSeats: false,
            supportsSteeringWheel: false,
            temperatureCelsius: 21,
            frontLeftSeat: 3,
            steeringWheel: 1);
        Assert.AreEqual(1, temperatureOnly.Count);
        Assert.AreEqual("21", temperatureOnly[ClimateCommandParameters.Temperature]);
    }

    [TestMethod]
    public void RearSeatsCanBeOmittedWhileTheFrontPairIsSent()
    {
        var values = ClimateCommandParameters.Build(
            supportsTemperature: true,
            supportsFrontSeats: true,
            supportsRearSeats: true,
            supportsSteeringWheel: true,
            temperatureCelsius: 21,
            frontLeftSeat: 1,
            frontRightSeat: 2);

        Assert.IsTrue(values.ContainsKey(ClimateCommandParameters.FrontLeftSeat));
        Assert.IsTrue(values.ContainsKey(ClimateCommandParameters.FrontRightSeat));
        Assert.IsFalse(values.ContainsKey(ClimateCommandParameters.RearLeftSeat));
        Assert.IsFalse(values.ContainsKey(ClimateCommandParameters.RearRightSeat));
        Assert.IsFalse(values.ContainsKey(ClimateCommandParameters.SteeringWheel));
    }

    [TestMethod]
    public void OutOfRangeSeatLevelsAreNotInventedAndTheTemperatureSnapsToAHalfDegree()
    {
        var values = ClimateCommandParameters.Build(
            supportsTemperature: true,
            supportsFrontSeats: true,
            supportsRearSeats: true,
            supportsSteeringWheel: true,
            temperatureCelsius: 21.25,
            frontLeftSeat: 4,
            frontRightSeat: -1,
            rearLeftSeat: 0,
            rearRightSeat: 3,
            steeringWheel: 2);

        Assert.AreEqual("21.5", values[ClimateCommandParameters.Temperature]);
        Assert.IsFalse(values.ContainsKey(ClimateCommandParameters.FrontLeftSeat));
        Assert.IsFalse(values.ContainsKey(ClimateCommandParameters.FrontRightSeat));
        Assert.AreEqual("0", values[ClimateCommandParameters.RearLeftSeat]);
        Assert.AreEqual("3", values[ClimateCommandParameters.RearRightSeat]);
        Assert.AreEqual("2", values[ClimateCommandParameters.SteeringWheel]);
    }

    [TestMethod]
    public void TheAuthorityAcceptsTheCompleteClimatePayload()
    {
        var values = ClimateCommandParameters.Build(
            supportsTemperature: true, supportsFrontSeats: true, supportsRearSeats: true,
            supportsSteeringWheel: true, temperatureCelsius: 22,
            frontLeftSeat: 1, frontRightSeat: 2, rearLeftSeat: 0, rearRightSeat: 3, steeringWheel: 1);

        Assert.IsTrue(CommandParameters.Validate(CommandCase.StartClimate, values, out var reason), reason);
    }
}
