using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The direct-charger sink on the history store. An exact source key names the row a repeated
/// report already wrote; otherwise a report that covers most of a stored charge enriches it, and
/// a direct row and a vehicle row for one charge collapse into the vehicle row.
/// </summary>
[TestClass]
public sealed class HomeChargingSessionSinkTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-home-charging-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void ANewDirectSessionIsStoredWithMeasuredProvenance()
    {
        var store = new VehicleHistoryStore(filePath);

        Assert.IsTrue(store.ImportChargingSession(Vehicle, Session(Start, Start.AddHours(2), 12.5)));

        var record = store.Read(Vehicle, HistoryKind.ChargingSession).Single();
        using var document = JsonDocument.Parse(record.Payload);
        var root = document.RootElement;
        Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        Assert.AreEqual(12.5, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.AreEqual(12.5, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual("directCharger", root.GetProperty("source").GetString());
        Assert.AreEqual("completed", root.GetProperty("lifecycleState").GetString());
        Assert.AreEqual(Start, new DateTimeOffset(record.RecordedAt.UtcTicks, TimeSpan.Zero));
    }

    [TestMethod]
    public void AnOverlappingReportFromTheSameChargerIsNotStoredTwice()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.IsTrue(store.ImportChargingSession(Vehicle, Session(Start, Start.AddHours(2), 10)));
        var overlapping = Session(Start.AddMinutes(30), Start.AddHours(3), 14);

        Assert.IsFalse(store.ImportChargingSession(Vehicle, overlapping));
        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession));
        using (var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload))
        {
            var root = document.RootElement;
            Assert.AreEqual(14, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
            Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        }

        Assert.IsTrue(store.ImportChargingSession(Vehicle, Session(Start.AddHours(4), Start.AddHours(5), 4)));
        Assert.AreEqual(2, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void AVehicleRecordedSessionWithoutAChargerIdAbsorbsTheDirectReport()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, """
            {"id":"vehicle-session","startedAt":"2026-11-16T00:10:00+00:00",
             "endedAt":"2026-11-16T01:40:00+00:00","energyKwh":9.5,"energyKwhKnown":true}
            """);

        Assert.IsFalse(store.ImportChargingSession(Vehicle, Session(Start, Start.AddHours(2), 10)));
        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession));
        using var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(10, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        Assert.AreEqual(9.5, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.IsTrue(root.GetProperty("energyKwhKnown").GetBoolean());
    }

    [TestMethod]
    public void AnInvalidOrEmptySessionIsRefused()
    {
        var store = new VehicleHistoryStore(filePath);

        Assert.IsFalse(store.ImportChargingSession(Vehicle, Session(Start, Start, 0)));
        Assert.AreEqual(0, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void AnExactKeyRepeatedReportLeavesTheSameRowUntouched()
    {
        var store = new VehicleHistoryStore(filePath);
        var report = Session(Start, Start.AddHours(2), 12.5,
            key: "direct:EH123:42", cost: 31.25, currency: "SEK");

        Assert.IsTrue(store.ImportChargingSession(Vehicle, report));
        var before = store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload;

        Assert.IsFalse(store.ImportChargingSession(Vehicle, report));
        var after = store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload;
        Assert.AreEqual(before, after, "A repeated exact-key report must not rewrite the row.");
        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void AnExactKeyReportCollapsesACompetingVehicleRowIntoTheVehicleRow()
    {
        var store = new VehicleHistoryStore(filePath);
        var report = Session(Start, Start.AddHours(2), 10,
            key: "direct:EH123:42", cost: 25, currency: "SEK");
        Assert.IsTrue(store.ImportChargingSession(Vehicle, report));
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, """
            {"id":"vehicle-session","startedAt":"2026-11-16T00:00:00+00:00",
             "endedAt":"2026-11-16T02:00:00+00:00","energyKwh":9.0,"energyKwhKnown":true,
             "energySource":"observedPowerIntegration","source":"vehicleTelemetry"}
            """);
        Assert.AreEqual(2, store.Count(Vehicle, HistoryKind.ChargingSession));

        Assert.IsFalse(store.ImportChargingSession(Vehicle, report));

        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession),
            "The exact-key direct row and the vehicle row are one charge.");
        using var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual("vehicleTelemetry", root.GetProperty("source").GetString());
        Assert.AreEqual(9.0, root.GetProperty("energyKwh").GetDouble(), 0.001,
            "The vehicle row keeps its battery-side energy.");
        Assert.AreEqual(10.0, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual(25.0, root.GetProperty("wallboxCost").GetDouble(), 0.001);
        Assert.AreEqual("SEK", root.GetProperty("currencySymbol").GetString());
        Assert.AreEqual("EH123", root.GetProperty("wallboxChargerID").GetString());
        Assert.AreEqual(Start.AddHours(2), root.GetProperty("wallboxEndedAt").GetDateTimeOffset());
        Assert.IsTrue(root.GetProperty("hasWallbox").GetBoolean());
        Assert.AreEqual(report.Key, root.GetProperty("sessionKey").GetString());
    }

    [TestMethod]
    public void ADifferentChargerDoesNotMergeEvenWhenTheWindowsOverlap()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Session(Start, Start.AddHours(2), 10, key: "direct:EH123:1")));

        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Session(Start.AddMinutes(30), Start.AddHours(3), 12,
                key: "direct:OTHER:1", chargerId: "OTHER")));

        Assert.AreEqual(2, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void AVehicleRowWithoutEnergyTakesTheReportsEnergyAndWallboxFields()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, """
            {"id":"vehicle-session","startedAt":"2026-11-16T00:00:00+00:00",
             "endedAt":"2026-11-16T02:00:00+00:00"}
            """);
        var report = Session(Start, Start.AddHours(2), 11,
            key: "direct:EH123:42", energySource: "zaptec_session_api");

        Assert.IsFalse(store.ImportChargingSession(Vehicle, report));

        using var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(11.0, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.IsTrue(root.GetProperty("energyKwhKnown").GetBoolean());
        Assert.AreEqual("zaptec_session_api", root.GetProperty("energySource").GetString());
        Assert.AreEqual(11.0, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual("zaptec_session_api", root.GetProperty("wallboxEnergySource").GetString());
        Assert.AreEqual(Start.AddHours(2), root.GetProperty("wallboxEndedAt").GetDateTimeOffset());
        Assert.IsTrue(root.GetProperty("hasWallbox").GetBoolean());
    }

    [TestMethod]
    public void AFresherReportUpdatesTheEndTimeCostAndMeasuredAt()
    {
        var store = new VehicleHistoryStore(filePath);
        const string key = "direct:EH123:42";
        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Session(Start, Start.AddHours(2), 10,
                key: key, cost: 20, currency: "SEK", measuredAt: Start.AddHours(2))));

        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Session(Start, Start.AddHours(3), 15,
                key: key, cost: 30, currency: "SEK", measuredAt: Start.AddHours(3))));

        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession));
        using var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(Start.AddHours(3), root.GetProperty("endedAt").GetDateTimeOffset());
        Assert.AreEqual(Start.AddHours(3), root.GetProperty("wallboxEndedAt").GetDateTimeOffset());
        Assert.AreEqual(Start.AddHours(3), root.GetProperty("wallboxMeasuredAt").GetDateTimeOffset());
        Assert.AreEqual(15.0, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.AreEqual(15.0, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual(30.0, root.GetProperty("wallboxCost").GetDouble(), 0.001);
    }

    [TestMethod]
    public void AShortReportBelowHalfOfTheShorterWindowDoesNotMerge()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Session(Start, Start.AddHours(2), 10, key: "direct:EH123:long")));

        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Session(Start.AddHours(1).AddMinutes(55), Start.AddHours(2).AddMinutes(15), 2,
                key: "direct:EH123:tail")));

        Assert.AreEqual(2, store.Count(Vehicle, HistoryKind.ChargingSession),
            "Only five minutes of a twenty-minute report overlap the stored charge.");
    }

    [TestMethod]
    public void TheWallboxWindowCountsEvenWhenTheVehicleWindowEndedEarlier()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, """
            {"id":"vehicle-session","startedAt":"2026-11-16T00:00:00+00:00",
             "endedAt":"2026-11-16T02:00:00+00:00","energyKwh":9.0,"energyKwhKnown":true}
            """);
        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Session(Start, Start.AddHours(3), 12, key: "direct:EH123:first")));
        using (var first = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload))
        {
            Assert.AreEqual(Start.AddHours(2),
                first.RootElement.GetProperty("endedAt").GetDateTimeOffset(),
                "The vehicle window stays as the car reported it.");
            Assert.AreEqual(Start.AddHours(3),
                first.RootElement.GetProperty("wallboxEndedAt").GetDateTimeOffset());
        }

        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Session(Start.AddHours(2).AddMinutes(30), Start.AddHours(3), 3,
                key: "direct:EH123:tail")));

        Assert.AreEqual(1, store.Count(Vehicle, HistoryKind.ChargingSession),
            "The tail overlaps the charger's own window even though the car stopped earlier.");
    }

    [TestMethod]
    public void AReversedIntervalIsRefused()
    {
        var store = new VehicleHistoryStore(filePath);

        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Session(Start.AddHours(2), Start, 5)));
        Assert.AreEqual(0, store.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void AMalformedPayloadDoesNotAbortThePass()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, "[]");
        store.Append(Vehicle, HistoryKind.ChargingSession, Start, """
            {"id":"broken","startedAt":"2026-11-16T00:00:00+00:00",
             "endedAt":"2026-11-16T02:00:00+00:00","energyKwh":9,"source":42}
            """);

        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Session(Start, Start.AddHours(2), 10)));
        Assert.AreEqual(2, store.Count(Vehicle, HistoryKind.ChargingSession),
            "The array row is skipped and the object row is enriched, not duplicated.");
    }

    [TestMethod]
    public void NormalizingACandidateCarriesItsKeyMeasurementsCostAndProfile()
    {
        var measuredAt = Start.AddHours(2);
        var candidate = new HomeChargingSessionCandidate
        {
            Key = "direct:EH123:42",
            KeyKind = HomeChargingSessionKeyKind.VendorSessionId,
            ChargerId = "EH123",
            StartedAt = Start,
            EndedAt = measuredAt,
            EnergyKwh = 12.5,
            EnergySource = "easee_session_api",
            MeasuredAt = measuredAt,
            Intervals =
            [
                new HomeEnergyInterval(Start, Start.AddHours(1), 6),
                new HomeEnergyInterval(Start.AddHours(1), measuredAt, 6.5)
            ],
            Cost = 37.5,
            Currency = "SEK",
            Confidence = "high",
            SampleCoverage = 0.95
        };

        var session = HomeSessionReconstructor.Normalize(candidate, ChargerKind.Easee);

        Assert.IsNotNull(session);
        Assert.AreEqual("direct:EH123:42", session.Key);
        Assert.AreEqual("vendor_session_id", session.KeyKind);
        Assert.AreEqual("easee_session_api", session.EnergySource);
        Assert.AreEqual(measuredAt, session.MeasuredAt);
        Assert.AreEqual(37.5, session.Cost);
        Assert.AreEqual("SEK", session.Currency);
        Assert.AreEqual("high", session.Confidence);
        Assert.AreEqual(0.95, session.SampleCoverage);
        Assert.AreEqual(2, session.Intervals.Count);
        Assert.AreEqual(6.0, session.Intervals[0].Kwh, 1e-9);

        var store = new VehicleHistoryStore(filePath);
        Assert.IsTrue(store.ImportChargingSession(Vehicle, session));
        using var document = JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual("direct:EH123:42", root.GetProperty("sessionKey").GetString());
        Assert.AreEqual("vendor_session_id", root.GetProperty("sessionKeyKind").GetString());
        Assert.AreEqual("easee_session_api", root.GetProperty("energySource").GetString());
        Assert.AreEqual("easee_session_api", root.GetProperty("wallboxEnergySource").GetString());
        Assert.AreEqual(measuredAt, root.GetProperty("wallboxMeasuredAt").GetDateTimeOffset());
        Assert.AreEqual(37.5, root.GetProperty("wallboxCost").GetDouble(), 0.001);
        Assert.AreEqual("SEK", root.GetProperty("currencySymbol").GetString());
        Assert.AreEqual("SEK", root.GetProperty("currency").GetString());
        Assert.AreEqual("high", root.GetProperty("confidence").GetString());
        Assert.AreEqual(0.95, root.GetProperty("sampleCoverage").GetDouble(), 1e-9);
        Assert.AreEqual(2, root.GetProperty("wallboxIntervals").GetArrayLength());
    }

    private static NormalizedChargingSession Session(
        DateTimeOffset startedAt, DateTimeOffset endedAt, double energyKwh,
        string? key = null,
        string chargerId = "EH123",
        double? cost = null,
        string? currency = null,
        DateTimeOffset? measuredAt = null,
        IReadOnlyList<ChargingEnergyInterval>? intervals = null,
        string energySource = "easee_session_api") =>
        NormalizedChargingSession.Measured(
            ChargerKind.Easee, chargerId, startedAt, endedAt, energyKwh) with
        {
            Key = key ?? "direct:" + chargerId + ":" + startedAt.UtcTicks + ":" + endedAt.UtcTicks,
            KeyKind = "vendor_session_id",
            EnergySource = energySource,
            MeasuredAt = measuredAt ?? endedAt,
            Cost = cost,
            Currency = currency,
            Intervals = intervals ?? Array.Empty<ChargingEnergyInterval>()
        };
}
