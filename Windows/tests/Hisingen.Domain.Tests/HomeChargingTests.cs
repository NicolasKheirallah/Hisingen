using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HomeChargingTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 10, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddHours(2);

    private static NormalizedChargingSession Session(
        double energy = 12.3,
        EnergyProvenance provenance = EnergyProvenance.Measured,
        DateTimeOffset? start = null,
        DateTimeOffset? end = null,
        string chargerId = "charger-1") =>
        new(ChargerKind.NexBlue, chargerId, start ?? Start, end ?? End, energy, provenance);

    [TestMethod]
    [DataRow(ChargerKind.NexBlue, "NexBlue")]
    [DataRow(ChargerKind.Easee, "Easee")]
    [DataRow(ChargerKind.Zaptec, "Zaptec")]
    [DataRow(ChargerKind.HomeAssistant, "Home Assistant")]
    public void ProviderNameMatchesEachChargerKind(ChargerKind kind, string expected) =>
        Assert.AreEqual(expected, kind.ProviderName());

    [TestMethod]
    [DataRow(ChargerKind.NexBlue, true)]
    [DataRow(ChargerKind.Easee, true)]
    [DataRow(ChargerKind.Zaptec, true)]
    [DataRow(ChargerKind.HomeAssistant, false)]
    public void DirectKindsUseVendorAccountsAndHomeAssistantUsesToken(ChargerKind kind, bool expected)
    {
        Assert.AreEqual(expected, kind.IsDirect());
        Assert.AreEqual(!expected, kind == ChargerKind.HomeAssistant);
    }

    [TestMethod]
    [DataRow(ChargerKind.NexBlue, false)]
    [DataRow(ChargerKind.Easee, false)]
    [DataRow(ChargerKind.Zaptec, false)]
    [DataRow(ChargerKind.HomeAssistant, true)]
    public void OnlyHomeAssistantRunsPlans(ChargerKind kind, bool expected) =>
        Assert.AreEqual(expected, kind.SupportsPlans());

    [TestMethod]
    public void ChargerStateStaysDistinctFromVehicleState()
    {
        // The charger's own waiting and delayed states are not car battery states and must stay
        // separate cases rather than being folded into a shared vehicle state.
        Assert.AreEqual(ChargerState.WaitingForPower, ChargerStates.FromRaw("lb_waiting"));
        Assert.AreEqual(ChargerState.WaitingForVehicle, ChargerStates.FromRaw("ev_waiting"));
        Assert.AreEqual(ChargerState.DelayedStart, ChargerStates.FromRaw("delay_waiting"));
        Assert.AreEqual(ChargerState.Finished, ChargerStates.FromRaw("complete"));
        Assert.AreNotEqual(ChargerState.Charging, ChargerStates.FromRaw("lb_waiting"));
        Assert.AreNotEqual(ChargerState.Unplugged, ChargerStates.FromRaw("ev_waiting"));
        Assert.AreNotEqual(ChargerState.Finished, ChargerStates.FromRaw("delay_waiting"));
        Assert.IsTrue(ChargerStates.IsChargingEnabled(ChargerState.WaitingForPower));
        Assert.IsFalse(ChargerStates.IsChargingEnabled(ChargerState.DelayedStart));
        Assert.AreEqual<bool?>(true, ChargerStates.CableConnected(ChargerState.WaitingForVehicle));
        Assert.IsNull(ChargerStates.CableConnected(ChargerState.Unavailable));
    }

    [TestMethod]
    public void UnknownChargerTokenIsNotGuessedIntoAKnownState()
    {
        Assert.AreEqual(ChargerState.Unavailable, ChargerStates.FromRaw("unknown"));
        Assert.AreEqual(ChargerState.Unavailable, ChargerStates.FromRaw(string.Empty));
        Assert.AreEqual(ChargerState.Unrecognised, ChargerStates.FromRaw("some new vendor mode"));
        Assert.AreEqual(ChargerState.PluggedIn, ChargerStates.FromRaw("Plugged-In"));
    }

    [TestMethod]
    public void CurrentLimitRangeUsesHardwareBoundsWithoutDeviceReadings()
    {
        Assert.AreEqual(6, ChargerCurrentLimitRange.Hardware.Lower);
        Assert.AreEqual(32, ChargerCurrentLimitRange.Hardware.Upper);
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware, ChargerCurrentLimitRange.FromReported(null, null));
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware, ChargerCurrentLimitRange.FromReported(null, 32));
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware, ChargerCurrentLimitRange.FromReported(6, null));
    }

    [TestMethod]
    public void CurrentLimitRangeNarrowsDeviceBoundsByRoundingOutward()
    {
        var range = ChargerCurrentLimitRange.FromReported(7.2, 30.9);

        Assert.AreEqual(8, range.Lower);
        Assert.AreEqual(30, range.Upper);
    }

    [TestMethod]
    public void CurrentLimitRangeCannotWidenPastHardwareBounds()
    {
        var range = ChargerCurrentLimitRange.FromReported(4, 40);

        Assert.AreEqual(ChargerCurrentLimitRange.Hardware, range);
    }

    [TestMethod]
    public void CurrentLimitRangeFallsBackWhenDeviceBoundsContradict()
    {
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware, ChargerCurrentLimitRange.FromReported(20, 10));
    }

    [TestMethod]
    public void CurrentLimitRangeFallsBackForNonFiniteValues()
    {
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware,
            ChargerCurrentLimitRange.FromReported(double.NaN, 32));
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware,
            ChargerCurrentLimitRange.FromReported(6, double.PositiveInfinity));
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware,
            ChargerCurrentLimitRange.FromReported(double.NegativeInfinity, 32));
    }

    [TestMethod]
    public void CurrentLimitRangeFallsBackForAbsurdValues()
    {
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware,
            ChargerCurrentLimitRange.FromReported(1_000_000, 1_000_000));
        Assert.AreEqual(ChargerCurrentLimitRange.Hardware,
            ChargerCurrentLimitRange.FromReported(-1_000_000, -1_000_000));
        Assert.AreEqual(new ChargerCurrentLimitRange(7, 32),
            ChargerCurrentLimitRange.FromReported(6.2, 999_999));
    }

    [TestMethod]
    public void ClampStaysInsideHardwareAndRequestedBounds()
    {
        var hardware = ChargerCurrentLimitRange.Hardware;

        Assert.AreEqual(6, hardware.Clamp(-4));
        Assert.AreEqual(32, hardware.Clamp(40));
        Assert.AreEqual(16, hardware.Clamp(16));

        var device = new ChargerCurrentLimitRange(10, 20);
        Assert.AreEqual(10, device.Clamp(6));
        Assert.AreEqual(20, device.Clamp(32));
        Assert.AreEqual(15, device.Clamp(15));
    }

    [TestMethod]
    public void MeasuredSessionKeepsEnergyAndOnlyEnergisedPhases()
    {
        var session = NormalizedChargingSession.Measured(
            ChargerKind.Easee, "charger-1", Start, End, 18.4,
            [new PhaseReading(230, 12), new PhaseReading(2, 9)]);

        Assert.AreEqual(EnergyProvenance.Measured, session.Provenance);
        Assert.AreEqual(18.4, session.EnergyKwh, 1e-9);
        Assert.AreEqual(2, session.Phases.Count);
        Assert.AreEqual(1, session.EnergisedPhases.Count);
        Assert.AreEqual(12.0, session.EnergisedPhases[0].Amps);
        Assert.IsFalse(session.IsConfirmed);
    }

    [TestMethod]
    public void EstimatedSessionMarksItsProvenance()
    {
        var session = NormalizedChargingSession.Estimated(
            ChargerKind.Zaptec, "charger-2", Start, End, 11.0);

        Assert.AreEqual(EnergyProvenance.Estimated, session.Provenance);
        Assert.AreEqual(11.0, session.EnergyKwh, 1e-9);
        Assert.AreEqual(0, session.Phases.Count);
    }

    [TestMethod]
    public void NonFiniteEnergyAndPhasesAreNormalisedToZero()
    {
        var session = new NormalizedChargingSession(
            ChargerKind.HomeAssistant, "charger-3", Start, End, double.NaN,
            EnergyProvenance.Measured, [new PhaseReading(double.NaN, double.PositiveInfinity)]);

        Assert.AreEqual(0.0, session.EnergyKwh);
        Assert.AreEqual(0.0, session.Phases[0].Volts);
        Assert.AreEqual(0.0, session.Phases[0].Amps);
        Assert.IsFalse(session.Phases[0].IsEnergised);
    }

    [TestMethod]
    public void DuplicateImportsDoNotDoubleCountEnergy()
    {
        var imports = new ChargingSessionImportSet();
        var session = Session();

        Assert.IsTrue(imports.Import(session));
        Assert.IsFalse(imports.Import(session));
        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(12.3, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void OverlappingImportsWithTheSameIdentityDoNotDoubleCountEnergy()
    {
        var imports = new ChargingSessionImportSet();
        var first = NormalizedChargingSession.Measured(ChargerKind.NexBlue, "charger-1", Start, End, 10);
        var second = NormalizedChargingSession.Measured(ChargerKind.NexBlue, "charger-1", Start, End, 14);

        Assert.AreEqual(1, imports.ImportAll([first, second]));
        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(10, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void PartiallyOverlappingImportsFromOneChargerKeepTheMoreCompleteSession()
    {
        var imports = new ChargingSessionImportSet();
        var earlier = NormalizedChargingSession.Measured(
            ChargerKind.NexBlue, "charger-1", Start, Start.AddHours(1), 10);
        var later = NormalizedChargingSession.Measured(
            ChargerKind.NexBlue, "charger-1", Start.AddMinutes(30), Start.AddHours(2), 20);

        Assert.IsTrue(imports.Import(earlier));
        Assert.IsFalse(imports.Import(later));
        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(later.Key, imports.Sessions[0].Key);
        Assert.AreEqual(20, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void MeasuredOverlappingImportReplacesAnEstimate()
    {
        var imports = new ChargingSessionImportSet();
        imports.Import(NormalizedChargingSession.Estimated(
            ChargerKind.NexBlue, "charger-1", Start, Start.AddHours(2), 20));
        var measured = NormalizedChargingSession.Measured(
            ChargerKind.NexBlue, "charger-1", Start.AddMinutes(15), Start.AddHours(1), 8);

        Assert.IsFalse(imports.Import(measured));
        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(EnergyProvenance.Measured, imports.Sessions[0].Provenance);
        Assert.AreEqual(8, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void OverlappingSessionsFromDifferentChargersRemainIndependent()
    {
        var imports = new ChargingSessionImportSet();
        var first = Session(10, chargerId: "charger-1");
        var second = Session(5, chargerId: "charger-2");

        Assert.AreEqual(2, imports.ImportAll([first, second]));
        Assert.AreEqual(2, imports.Count);
        Assert.AreEqual(15, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void MeasuredImportReplacesAnEstimatedDuplicate()
    {
        var imports = new ChargingSessionImportSet();
        imports.Import(Session(10, EnergyProvenance.Estimated));

        Assert.IsFalse(imports.Import(Session(12, EnergyProvenance.Measured)));
        Assert.AreEqual(1, imports.Count);
        Assert.AreEqual(EnergyProvenance.Measured, imports.Sessions[0].Provenance);
        Assert.AreEqual(12, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void DistinctSessionsFromDifferentChargersSumEnergy()
    {
        var imports = new ChargingSessionImportSet();

        Assert.AreEqual(2, imports.ImportAll([
            Session(10, EnergyProvenance.Measured, chargerId: "charger-1"),
            Session(5, EnergyProvenance.Estimated, chargerId: "charger-2")
        ]));
        Assert.AreEqual(15, imports.TotalEnergyKwh, 1e-9);
    }

    [TestMethod]
    public void FreshReceiptConfirmsSessionAfterObservation()
    {
        var issuedAt = Start.AddMinutes(30);
        var receipt = new ActionReceipt("charger-1", ChargerAction.Start, issuedAt);

        var confirmed = Session().ConfirmedBy(receipt, issuedAt.AddSeconds(20), issuedAt.AddSeconds(60));

        Assert.AreEqual(SessionConfirmation.Confirmed, confirmed.Confirmation);
        Assert.IsTrue(confirmed.IsConfirmed);
    }

    [TestMethod]
    public void ReadingFromBeforeTheReceiptDoesNotConfirm()
    {
        var issuedAt = Start.AddMinutes(30);
        var receipt = new ActionReceipt("charger-1", ChargerAction.Pause, issuedAt);

        var session = Session().ConfirmedBy(receipt, issuedAt.AddSeconds(-1), issuedAt.AddSeconds(10));

        Assert.AreEqual(SessionConfirmation.Unconfirmed, session.Confirmation);
        Assert.IsFalse(session.IsConfirmed);
    }

    [TestMethod]
    public void StaleReceiptDoesNotConfirm()
    {
        var issuedAt = Start.AddMinutes(30);
        var receipt = new ActionReceipt("charger-1", ChargerAction.Start, issuedAt);

        var session = Session().ConfirmedBy(
            receipt, issuedAt.AddSeconds(5), issuedAt + HomeChargingConfirmation.Window + TimeSpan.FromSeconds(1));

        Assert.AreEqual(SessionConfirmation.Stale, session.Confirmation);
        Assert.IsFalse(session.IsConfirmed);
    }

    [TestMethod]
    public void MissingReceiptDoesNotConfirm()
    {
        Assert.AreEqual(SessionConfirmation.Unconfirmed,
            HomeChargingConfirmation.Evaluate(null, Start, Start.AddSeconds(30)));
        Assert.IsFalse(Session().IsConfirmed);
    }

    [TestMethod]
    public void ReceiptForAnotherChargerDoesNotConfirm()
    {
        var issuedAt = Start.AddMinutes(30);
        var receipt = new ActionReceipt("other-charger", ChargerAction.Start, issuedAt);

        var session = Session().ConfirmedBy(receipt, issuedAt.AddSeconds(5), issuedAt.AddSeconds(30));

        Assert.AreEqual(SessionConfirmation.Unconfirmed, session.Confirmation);
    }
}
