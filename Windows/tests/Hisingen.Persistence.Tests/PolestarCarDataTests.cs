using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PolestarCarDataTests
{
    private const string Vin = "YSMTEST0000000000";

    private static ProtoMessage Parse(ProtoWriter writer) => ProtoMessage.TryParse(writer.ToArray())!;

    [TestMethod]
    public void EquipmentIsReadOnlyForTheRequestedCar()
    {
        var car = new ProtoWriter().String(1, Vin).String(9, "P03.01").String(10, "SE")
            .Int(43, 5).Float(44, 2600).Int(50, 1)
            .Message(35, new ProtoWriter().Int(2, 2).Int(29, 1))
            .Message(40, new ProtoWriter().Int(1, 1).Float(5, 78).Int(6, 1))
            .Int(73, 1).Int(73, 18);
        var other = new ProtoWriter().String(1, "YSMTEST0000000001").String(10, "NO");
        var reply = Parse(new ProtoWriter()
            .Message(1, new ProtoWriter().Message(1, other))
            .Message(1, new ProtoWriter().Message(1, car)));

        var equipment = PolestarCarDataClient.Equipment(reply, Vin)!;

        Assert.AreEqual("SE", equipment.Market);
        Assert.AreEqual("P03.01", equipment.InstalledSoftwareVersion);
        Assert.AreEqual("AWD", equipment.Drivetrain);
        Assert.AreEqual("Electric", equipment.Motor);
        Assert.AreEqual(78d, equipment.BatteryCapacityKwh);
        Assert.AreEqual(2600d, equipment.GrossWeightKg);
        Assert.AreEqual(5, equipment.Doors);
        Assert.AreEqual("Left", equipment.ChargePort);
        Assert.IsTrue(equipment.PlugAndCharge);
        Assert.IsTrue(equipment.AdvertisedCapabilities![VehicleCapability.TyrePressureValues]);
        CollectionAssert.AreEqual(new[] { "Brake light left", "Registration plate" },
            equipment.MonitoredLights!.ToArray());
        Assert.IsNull(equipment.Infotainment);
        Assert.IsNull(PolestarCarDataClient.Equipment(reply, "YSMTEST0000000002"));
    }

    [TestMethod]
    public void TripsSoftwareAndHealthKeepAbsentFieldsUnreported()
    {
        var trips = PolestarCarDataClient.Trips(Parse(new ProtoWriter()
            .Message(1, new ProtoWriter().Int(1, 1_790_000_000)).Int(2, 128_796_896).Float(4, 12.5f).Int(6, 38)))!;
        Assert.AreEqual(128_796.896, trips.OdometerKm);
        Assert.AreEqual(12.5, trips.AutomaticKm);
        Assert.AreEqual(38, trips.AutomaticSpeedKmH);
        Assert.IsNull(trips.ManualKm);
        Assert.IsNull(PolestarCarDataClient.Trips(Parse(new ProtoWriter())));

        var software = PolestarCarDataClient.Software(Parse(new ProtoWriter().Int(4, 9).String(6, "P03.02")
            .Message(2, new ProtoWriter().String(1, "Update").String(2, "Short summary")
                .String(3, "Long release notes"))))!;
        Assert.AreEqual("Up to date", software.State);
        Assert.AreEqual("P03.02", software.Version);
        Assert.AreEqual("Update", software.Title);
        Assert.AreEqual("Long release notes", software.ReleaseNotes);
        Assert.IsNull(PolestarCarDataClient.Software(Parse(new ProtoWriter())));

        var shortOnly = PolestarCarDataClient.Software(Parse(new ProtoWriter()
            .Message(2, new ProtoWriter().String(1, "Update").String(2, "Short summary"))))!;
        Assert.AreEqual("Short summary", shortOnly.ReleaseNotes);

        var health = PolestarCarDataClient.Health(Parse(new ProtoWriter().Int(14, 1).Int(23, 2).Int(38, 1)))!;
        CollectionAssert.AreEqual(new[] { "Left high beam" }, health.FailedLights!.ToArray());
        Assert.IsFalse(health.LowVoltageWarning);
        Assert.IsNull(health.EngineHoursToService);
        Assert.IsNull(PolestarCarDataClient.Health(Parse(new ProtoWriter().Int(3, 100))));
    }

    [TestMethod]
    public void ConnectivityKeepsWakeReasonWhenModemAndSignalAreMissing()
    {
        var connectivity = PolestarCarDataClient.Connectivity(Parse(new ProtoWriter().Int(6, 2)));

        Assert.IsNotNull(connectivity);
        Assert.AreEqual("Charging active", connectivity.WakeReason);
        Assert.IsNull(PolestarCarDataClient.Connectivity(Parse(new ProtoWriter())));
    }

    [TestMethod]
    public void CarTimersBecomePlanSchedules()
    {
        ProtoWriter Time(int hour, int minute) => new ProtoWriter().Int(1, hour).Int(2, minute);
        var reply = Parse(new ProtoWriter().Message(3, new ProtoWriter().String(2, "place-1").String(3, "Home")
            .Message(10, new ProtoWriter().Int(2, 1).Message(3, Time(22, 0)).Message(4, Time(6, 30))
                .Bytes(5, [1, 5]))
            .Message(11, new ProtoWriter().Int(2, 1).Message(3, Time(7, 15)))));

        var schedules = PolestarCarDataClient.LocationSchedules(reply);
        var place = PolestarCarDataClient.Locations(reply).Single();

        Assert.AreEqual("Home", place.Name);
        Assert.AreEqual(ScheduleKind.LocationCharging, schedules[0].Kind);
        Assert.AreEqual(22, schedules[0].StartHour);
        Assert.AreEqual(30, schedules[0].EndMinute);
        CollectionAssert.AreEqual(new[] { PlanWeekday.Monday, PlanWeekday.Friday },
            schedules[0].Weekdays!.ToArray());
        Assert.AreEqual(ScheduleKind.Departure, schedules[1].Kind);
        Assert.AreEqual("Home", schedules[1].LocationName);

        var climate = PolestarCarDataClient.ClimateTimers(Parse(new ProtoWriter()
            .Message(3, new ProtoWriter().String(1, "a").Int(2, 1).Message(3, Time(6, 45)).Int(4, 1))
            .Message(3, new ProtoWriter().String(1, "gone").Message(3, Time(8, 0)))
            .Message(5, new ProtoWriter().String(1, "gone"))));
        Assert.AreEqual("a", climate.Single().BackendId);
    }

    [TestMethod]
    public void ALaterPartialReadKeepsWhatAnEarlierOneAnswered()
    {
        var first = new PolestarCarData(Equipment: new CarEquipment(Market: "SE"));
        var second = new PolestarCarData(Connectivity: new CarConnectivity("Connected", null, null, null, null));

        var merged = second.Over(first);

        Assert.AreEqual("SE", merged.Equipment!.Market);
        Assert.AreEqual("Connected", merged.Connectivity!.State);
        Assert.IsNull(merged.Schedules);
    }

    [TestMethod]
    public void PartialScheduleRefreshPreservesOnlyTheUnansweredService()
    {
        var global = new PlanSchedule(ScheduleKind.GlobalCharging, BackendId: "global");
        var location = new PlanSchedule(ScheduleKind.LocationCharging, BackendId: "home");
        var initial = new PolestarCarData(GlobalChargingSchedules: [global], LocationSchedules: [location]);

        var clearedGlobal = new PolestarCarData(GlobalChargingSchedules: []).Over(initial);
        var clearedLocation = new PolestarCarData(LocationSchedules: []).Over(initial);

        CollectionAssert.AreEqual(new[] { location }, clearedGlobal.Schedules!.ToArray());
        CollectionAssert.AreEqual(new[] { global }, clearedLocation.Schedules!.ToArray());
    }

    [TestMethod]
    public void ClimateTimerObservationIsCompleteOnlyForSettledAndDecodableLists()
    {
        var time = new ProtoWriter().Int(1, 7).Int(2, 30);
        ProtoWriter Timer(string id) => new ProtoWriter().String(1, id).Int(2, 0).Message(3, time);

        Assert.IsTrue(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter())).Complete);
        Assert.IsTrue(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(3, Timer("a")))).Complete);
        Assert.IsFalse(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(3, Timer(" ")))).Complete);
        Assert.IsFalse(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(3, new ProtoWriter().String(1, "a")))).Complete);
        Assert.IsFalse(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(3, new ProtoWriter().String(1, "a").Message(3, time)))).Complete);
        Assert.IsFalse(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(3, Timer("a")).Message(3, Timer("a")))).Complete);
        Assert.IsFalse(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(4, Timer("pending")))).Complete);
        Assert.IsFalse(PolestarCarDataClient.ClimateTimerState(Parse(new ProtoWriter().Message(5, Timer("deleted")))).Complete);
    }

    [TestMethod]
    public void PartialReadsKeepTheOldObservationInsteadOfMakingItFresh()
    {
        var observed = new ClimateScheduleObservation(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero), true);
        var first = new PolestarCarData(ClimateSchedules: [], ClimateObservation: observed);

        Assert.AreEqual(observed, new PolestarCarData().Over(first).ClimateObservation);
        Assert.IsNull(new PolestarCarData(ClimateSchedules: []).Over(first).ClimateObservation);
    }
}
