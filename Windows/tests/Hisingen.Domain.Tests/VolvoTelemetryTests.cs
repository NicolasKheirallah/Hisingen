using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class VolvoTelemetryTests
{
    [TestMethod]
    [DataRow("CHARGING", VolvoChargingStateKind.Charging)]
    [DataRow("CHARGING_TOWARDS_MIN_SOC", VolvoChargingStateKind.Charging)]
    [DataRow("CHARGING_IS_EN_ROUTE", VolvoChargingStateKind.Charging)]
    [DataRow("FAST_CHARGING", VolvoChargingStateKind.Charging)]
    [DataRow("SMART_CHARGING", VolvoChargingStateKind.SmartCharging)]
    [DataRow("SMART_CHARGING_WILL_NOT_FINISH", VolvoChargingStateKind.SmartCharging)]
    [DataRow("SMART_CHARGING_PAUSED", VolvoChargingStateKind.Paused)]
    [DataRow("SCHEDULED", VolvoChargingStateKind.Scheduled)]
    [DataRow("SCHEDULED_WILL_COMPLETE", VolvoChargingStateKind.Scheduled)]
    [DataRow("SCHEDULED_CANNOT_COMPLETE", VolvoChargingStateKind.Scheduled)]
    [DataRow("IDLE", VolvoChargingStateKind.Idle)]
    [DataRow("DONE", VolvoChargingStateKind.Complete)]
    [DataRow("CHARGE_LEVEL_IS_GOOD_TO_GO", VolvoChargingStateKind.Complete)]
    [DataRow("DISCHARGING", VolvoChargingStateKind.Discharging)]
    [DataRow("V2H", VolvoChargingStateKind.Discharging)]
    [DataRow("V2L", VolvoChargingStateKind.Discharging)]
    [DataRow("ERROR", VolvoChargingStateKind.Fault)]
    [DataRow("FAULT", VolvoChargingStateKind.Fault)]
    [DataRow("CHARGING_PAUSED", VolvoChargingStateKind.Paused)]
    [DataRow("NOT_CHARGING", VolvoChargingStateKind.Idle)]
    [DataRow("CHARGING_COMPLETE", VolvoChargingStateKind.Complete)]
    [DataRow("FULLY_CHARGED", VolvoChargingStateKind.Complete)]
    [DataRow("CHARGING_ERROR", VolvoChargingStateKind.Fault)]
    [DataRow("SCHEDULED_CHARGING_WILL_COMPLETE", VolvoChargingStateKind.Scheduled)]
    [DataRow("SCHEDULED_CHARGING_CANNOT_COMPLETE", VolvoChargingStateKind.Scheduled)]
    [DataRow("DISCHARGING_V2H", VolvoChargingStateKind.Discharging)]
    [DataRow("DISCHARGING_V2L", VolvoChargingStateKind.Discharging)]
    public void ChargingStateMapsDocumentedTokens(string raw, VolvoChargingStateKind expected)
    {
        var state = VolvoChargingState.FromRaw(raw);

        Assert.AreEqual(expected, state.Kind);
        Assert.IsTrue(state.IsRecognized);
    }

    [TestMethod]
    [DataRow("charging_status_v2_CHARGING", VolvoChargingStateKind.Charging)]
    [DataRow("CHARGING_STATUS_SMART_CHARGING_PAUSED", VolvoChargingStateKind.Paused)]
    [DataRow("charging_status_DONE", VolvoChargingStateKind.Complete)]
    [DataRow("  charging  ", VolvoChargingStateKind.Charging)]
    public void ChargingStateStripsStatusPrefixesAndIgnoresCase(string raw, VolvoChargingStateKind expected)
    {
        Assert.AreEqual(expected, VolvoChargingState.FromRaw(raw).Kind);
    }

    [TestMethod]
    public void ChargingStateKeepsUnrecognisedTokenForDisplay()
    {
        var state = VolvoChargingState.FromRaw("Cable Connected Ac");

        Assert.AreEqual(VolvoChargingStateKind.Unknown, state.Kind);
        Assert.IsFalse(state.IsRecognized);
        Assert.AreEqual("Cable Connected Ac", state.RawValue);
        Assert.AreEqual("CABLE CONNECTED AC", state.NormalizedKey);
    }

    [TestMethod]
    public void ChargingStateKeepsEmptyTokenAsUnknown()
    {
        var empty = VolvoChargingState.FromRaw("");
        Assert.AreEqual(VolvoChargingStateKind.Unknown, empty.Kind);
        Assert.AreEqual(string.Empty, empty.RawValue);
        Assert.AreEqual(string.Empty, empty.NormalizedKey);

        var missing = VolvoChargingState.FromRaw(null);
        Assert.AreEqual(VolvoChargingStateKind.Unknown, missing.Kind);
        Assert.AreEqual(string.Empty, missing.RawValue);

        Assert.IsTrue(VolvoChargingState.FromRaw("CHARGING").IsActivelyCharging);
        Assert.IsTrue(VolvoChargingState.FromRaw("SMART_CHARGING").IsActivelyCharging);
    }

    [TestMethod]
    [DataRow("ELECTRIC", VolvoDrivetrainKind.Bev)]
    [DataRow("BEV", VolvoDrivetrainKind.Bev)]
    [DataRow("NONE", VolvoDrivetrainKind.Bev)]
    [DataRow("PETROL", VolvoDrivetrainKind.Ice)]
    [DataRow("DIESEL", VolvoDrivetrainKind.Ice)]
    [DataRow("PETROL/ELECTRIC", VolvoDrivetrainKind.Phev)]
    [DataRow("PETROL_PLUG_IN_HYBRID", VolvoDrivetrainKind.Phev)]
    [DataRow("RECHARGE_PLUG_IN", VolvoDrivetrainKind.Phev)]
    [DataRow("PETROL_MHEV", VolvoDrivetrainKind.MildHybrid)]
    [DataRow("PETROL_HYBRID", VolvoDrivetrainKind.MildHybrid)]
    [DataRow("AWD", VolvoDrivetrainKind.Unknown)]
    public void DrivetrainClassifiesSanitisedFuelType(string fuelType, VolvoDrivetrainKind expected)
    {
        var car = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor(fuelType, null, null, null, null));

        Assert.AreEqual(expected, car.Kind);
    }

    [TestMethod]
    public void DrivetrainDiscoversBevFromElectricFuelType()
    {
        var car = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor("ELECTRIC", null, "EX30", 2025, 64.0));

        Assert.AreEqual(VolvoDrivetrainKind.Bev, car.Kind);
        Assert.IsTrue(car.IsKnown);
        Assert.IsTrue(car.HasElectricRange);
        Assert.IsFalse(car.HasFuelRange);
        Assert.IsFalse(car.PhevBattery.HasValue);
    }

    [TestMethod]
    public void DrivetrainDiscoversPhevFromPlugInFuelType()
    {
        var car = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor("PETROL_PLUG_IN_HYBRID", null, "XC60", 2023, null));

        Assert.AreEqual(VolvoDrivetrainKind.Phev, car.Kind);
        Assert.IsTrue(car.HasElectricRange);
        Assert.IsTrue(car.HasFuelRange);
        Assert.IsTrue(car.PhevBattery.HasValue);
    }

    [TestMethod]
    public void DrivetrainDiscoversIceFromCombustionFuelType()
    {
        var car = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor("DIESEL", null, "XC90", 2019, null));

        Assert.AreEqual(VolvoDrivetrainKind.Ice, car.Kind);
        Assert.IsFalse(car.HasElectricRange);
        Assert.IsTrue(car.HasFuelRange);
        Assert.IsFalse(car.PhevBattery.HasValue);
    }

    [TestMethod]
    public void DrivetrainUsesDriveTypeWhenFuelTypeIsMissing()
    {
        var car = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor(null, "ELECTRIC_AWD", null, null, null));

        Assert.AreEqual(VolvoDrivetrainKind.Bev, car.Kind);
    }

    [TestMethod]
    public void DrivetrainStaysUnknownWhenFieldsAreMissing()
    {
        var absent = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor(null, null, null, null, null));
        Assert.AreEqual(VolvoDrivetrainKind.Unknown, absent.Kind);
        Assert.IsFalse(absent.IsKnown);
        Assert.IsFalse(absent.HasElectricRange);
        Assert.IsFalse(absent.HasFuelRange);

        // A pack size alone cannot distinguish a PHEV from a BEV, so it never selects a kind.
        var capacityOnly = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor(null, null, null, null, 64.0));
        Assert.AreEqual(VolvoDrivetrainKind.Unknown, capacityOnly.Kind);
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("undefined")]
    [DataRow("   ")]
    [DataRow("")]
    public void DrivetrainIgnoresPlaceholderFields(string placeholder)
    {
        var car = VolvoDrivetrain.Discover(new VolvoVehicleDescriptor(placeholder, placeholder, null, null, null));

        Assert.AreEqual(VolvoDrivetrainKind.Unknown, car.Kind);
        Assert.IsNull(VolvoTelemetry.Meaningful(placeholder));
    }

    [TestMethod]
    public void Xc40TwinEngineUsesCmaBatteryReference()
    {
        var car = VolvoDrivetrain.Discover(
            new VolvoVehicleDescriptor("PETROL_PLUG_IN_HYBRID", null, "XC40", 2021, null));

        Assert.AreEqual(VolvoDrivetrainKind.Phev, car.Kind);
        Assert.IsTrue(car.PhevBattery.HasValue);
        Assert.AreEqual(10.7, car.PhevBattery.Value.NominalKwh, 1e-9);
        Assert.AreEqual(8.5, car.PhevBattery.Value.UsableKwh, 1e-9);
        Assert.IsTrue(car.PhevBattery.Value.ElectricWltpKm.HasValue);
        Assert.AreEqual(45.0, car.PhevBattery.Value.ElectricWltpKm.GetValueOrDefault(), 1e-9);
    }

    [TestMethod]
    [DataRow(2021, 11.6, 9.1)]
    [DataRow(2022, 18.8, 14.9)]
    [DataRow(2025, 18.8, 14.9)]
    public void SpaPhevUsesYearSpecificBatteryReference(int year, double nominal, double usable)
    {
        var car = VolvoDrivetrain.Discover(
            new VolvoVehicleDescriptor("PETROL_PLUG_IN_HYBRID", null, "XC60", year, null));

        Assert.IsTrue(car.PhevBattery.HasValue);
        Assert.AreEqual(nominal, car.PhevBattery.Value.NominalKwh, 1e-9);
        Assert.AreEqual(usable, car.PhevBattery.Value.UsableKwh, 1e-9);
        Assert.IsFalse(car.PhevBattery.Value.ElectricWltpKm.HasValue);
    }

    [TestMethod]
    public void PhevBatteryReferenceIsUnknownWhenYearIsMissing()
    {
        var car = VolvoDrivetrain.Discover(
            new VolvoVehicleDescriptor("PETROL_PLUG_IN_HYBRID", null, "XC60", null, null));

        Assert.AreEqual(VolvoDrivetrainKind.Phev, car.Kind);
        Assert.IsFalse(car.PhevBattery.HasValue);
    }

    [TestMethod]
    public void PhevBatteryReferenceIsUnknownForUnknownModel()
    {
        var car = VolvoDrivetrain.Discover(
            new VolvoVehicleDescriptor("PETROL_PLUG_IN_HYBRID", null, "Concept Recharge X", 2024, null));

        Assert.AreEqual(VolvoDrivetrainKind.Phev, car.Kind);
        Assert.IsFalse(car.PhevBattery.HasValue);
    }

    [TestMethod]
    public void ReadNumberReturnsNullForMissingOrErroredFields()
    {
        Assert.IsNull(VolvoTelemetry.ReadNumber(null, "OK"));
        Assert.IsNull(VolvoTelemetry.ReadNumber(42.0, "ERROR"));
        Assert.IsNull(VolvoTelemetry.ReadNumber(42.0, "unavailable"));
        Assert.IsNull(VolvoTelemetry.ReadNumber(double.NaN, "OK"));
        Assert.IsNull(VolvoTelemetry.ReadNumber(double.PositiveInfinity, "OK"));

        Assert.AreEqual(68.0, VolvoTelemetry.ReadNumber(68.0, "OK").GetValueOrDefault(), 1e-9);
        Assert.AreEqual(68.0, VolvoTelemetry.ReadNumber(68.0, null).GetValueOrDefault(), 1e-9);
    }

    [TestMethod]
    [DataRow(130.0, "mi")]
    [DataRow(130.0, "miles")]
    public void MilesConvertToKilometres(double value, string unit)
    {
        var km = VolvoTelemetry.ReadNumber(value, "OK", unit, VolvoTelemetry.ReadingUnitKind.Length);

        Assert.AreEqual(209.21472, km.GetValueOrDefault(), 1e-6);
        Assert.AreEqual(130.0, VolvoTelemetry.ReadNumber(value, "OK", "km",
            VolvoTelemetry.ReadingUnitKind.Length).GetValueOrDefault(), 1e-9);
    }

    [TestMethod]
    [DataRow(10.0, "mph")]
    [DataRow(10.0, "MILES/HOUR")]
    public void MilesPerHourConvertsToKilometresPerHour(double value, string unit)
    {
        var kmh = VolvoTelemetry.ReadNumber(value, "OK", unit, VolvoTelemetry.ReadingUnitKind.Speed);

        Assert.AreEqual(16.09344, kmh.GetValueOrDefault(), 1e-6);
        Assert.AreEqual(42.0, VolvoTelemetry.ReadNumber(42.0, "OK", "kilometers/hour",
            VolvoTelemetry.ReadingUnitKind.Speed).GetValueOrDefault(), 1e-9);
    }

    [TestMethod]
    [DataRow(7.4, "kW")]
    [DataRow(7.4, "kilowatts")]
    public void KilowattsConvertToWatts(double value, string unit)
    {
        var watts = VolvoTelemetry.ReadNumber(value, "OK", unit, VolvoTelemetry.ReadingUnitKind.Power);

        Assert.AreEqual(7400.0, watts.GetValueOrDefault(), 1e-6);
        Assert.AreEqual(7400.0, VolvoTelemetry.ReadNumber(7400.0, "OK", "watts",
            VolvoTelemetry.ReadingUnitKind.Power).GetValueOrDefault(), 1e-9);
    }

    [TestMethod]
    public void EnergyConsumptionNormalisesToKilowattHoursPerHundredKilometres()
    {
        Assert.AreEqual(18.5, VolvoTelemetry.ConsumptionKwhPer100Km(185.0, "Wh/km").GetValueOrDefault(), 1e-9);
        Assert.AreEqual(18.5, VolvoTelemetry.ConsumptionKwhPer100Km(0.185, "kWh/km").GetValueOrDefault(), 1e-9);
        Assert.AreEqual(18.5, VolvoTelemetry.ConsumptionKwhPer100Km(29.772864, "kWh/100mi").GetValueOrDefault(), 1e-6);
        Assert.AreEqual(18.5, VolvoTelemetry.ConsumptionKwhPer100Km(18.5, "kWh/100 km").GetValueOrDefault(), 1e-9);
        Assert.IsNull(VolvoTelemetry.ConsumptionKwhPer100Km(null, "kWh/100km"));
        Assert.IsNull(VolvoTelemetry.ConsumptionKwhPer100Km(double.NaN, "kWh/100km"));
    }

    [TestMethod]
    public void AnErroredReadingStaysUnavailableRegardlessOfUnit()
    {
        Assert.IsNull(VolvoTelemetry.ReadNumber(130.0, "ERROR", "mi", VolvoTelemetry.ReadingUnitKind.Length));
        Assert.IsNull(VolvoTelemetry.ReadNumber(null, "OK", "kW", VolvoTelemetry.ReadingUnitKind.Power));
        Assert.IsNull(VolvoTelemetry.ReadNumber(double.NaN, "OK", "mph", VolvoTelemetry.ReadingUnitKind.Speed));
    }

    [TestMethod]
    public void CompleteResponseRequiresEveryFieldToAnswer()
    {
        Assert.AreEqual(
            VolvoTelemetryCompleteness.Complete,
            VolvoTelemetry.AssessCompleteness(false, false, true, true));
    }

    [TestMethod]
    public void PartialResponseIsNotComplete()
    {
        Assert.AreEqual(
            VolvoTelemetryCompleteness.Partial,
            VolvoTelemetry.AssessCompleteness(false, false, true, false));
    }

    [TestMethod]
    public void ResponseWithoutAnswersIsNotComplete()
    {
        Assert.AreEqual(
            VolvoTelemetryCompleteness.Partial,
            VolvoTelemetry.AssessCompleteness(false, false));
    }

    [TestMethod]
    public void RateLimitedResponseIsNeverComplete()
    {
        Assert.AreEqual(
            VolvoTelemetryCompleteness.Unavailable,
            VolvoTelemetry.AssessCompleteness(true, false, true, true));
        Assert.AreEqual(
            VolvoTelemetryCompleteness.Unavailable,
            VolvoTelemetry.AssessCompleteness(true, false, true, false));
    }

    [TestMethod]
    public void FailedRequestIsNeverComplete()
    {
        Assert.AreEqual(
            VolvoTelemetryCompleteness.Unavailable,
            VolvoTelemetry.AssessCompleteness(false, true, true, true));
    }

    [TestMethod]
    public void CapabilityFlagWithoutAnswerIsUnknown()
    {
        Assert.AreEqual(VolvoCapabilityStatus.Unknown, new VolvoCapabilityFlag(null).Status);
        Assert.AreEqual(VolvoCapabilityStatus.Supported, new VolvoCapabilityFlag(true).Status);
        Assert.AreEqual(VolvoCapabilityStatus.Unavailable, new VolvoCapabilityFlag(false).Status);
    }
}
