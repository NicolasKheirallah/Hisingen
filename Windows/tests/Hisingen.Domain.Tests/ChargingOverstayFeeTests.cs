using System;
using System.Collections.Generic;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class ChargingOverstayFeeTests
{
    private static readonly DateTimeOffset Finished = new(2026, 3, 1, 17, 0, 0, TimeSpan.Zero);

    private static ChargingOverstayRule ChargerRule(
        string charger = "charger-1", int grace = 15, double amount = 60) => new()
        {
            Id = "charger-rule",
            Scope = ChargingOverstayScope.Charger,
            Target = charger,
            GraceMinutes = grace,
            Amount = amount,
            Unit = ChargingOverstayUnit.PerHour,
            CurrencySymbol = "kr"
        };

    private static ChargingOverstayRule LocationRule(
        string location = "Home", int grace = 0, double amount = 2) => new()
        {
            Id = "location-rule",
            Scope = ChargingOverstayScope.Location,
            Target = location,
            GraceMinutes = grace,
            Amount = amount,
            Unit = ChargingOverstayUnit.PerMinute,
            CurrencySymbol = "kr"
        };

    private static HistoryChargingSession Session(
        TimeSpan overstay,
        string? chargerId = "charger-1",
        string? location = "Home",
        ChargingSessionLifecycleState lifecycle = ChargingSessionLifecycleState.Completed) =>
        new("session-1", Finished.AddHours(-1),
            LocationName: location,
            EndedAt: Finished,
            LifecycleState: lifecycle,
            ChargerId: chargerId,
            WallboxEndedAt: Finished + overstay);

    [TestMethod]
    public void ParsesTheSettingsJsonShape()
    {
        const string json = """
            [
              {"id":"a","scope":"charger","target":"charger-1","graceMinutes":15,
               "amount":60,"unit":"per_hour","currencySymbol":"kr"},
              {"id":"b","scope":"location","target":"Home","graceMinutes":0,
               "amount":2.5,"unit":"per_minute","currencySymbol":"kr"}
            ]
            """;

        var rules = ChargingOverstayRule.ParseMany(json);

        Assert.HasCount(2, rules);
        Assert.AreEqual(ChargingOverstayScope.Charger, rules[0].Scope);
        Assert.AreEqual(ChargingOverstayUnit.PerHour, rules[0].Unit);
        Assert.AreEqual(ChargingOverstayScope.Location, rules[1].Scope);
        Assert.AreEqual(ChargingOverstayUnit.PerMinute, rules[1].Unit);
        Assert.IsEmpty(ChargingOverstayRule.ParseMany("not json"));
        Assert.IsEmpty(ChargingOverstayRule.ParseMany(null));
    }

    [TestMethod]
    public void ChargerRuleBeatsALocationRuleAndBillsStartedMinutesAfterGrace()
    {
        var fee = ChargingOverstayFee.Resolve(
            Session(TimeSpan.FromMinutes(75)), [LocationRule(), ChargerRule(grace: 15, amount: 120)]);

        Assert.IsNotNull(fee);
        Assert.AreEqual("charger-rule", fee.Rule.Id);
        Assert.AreEqual(60, fee.BillableMinutes);
        Assert.AreEqual(120.0, fee.Amount, 1e-9);
        Assert.AreEqual(TimeSpan.FromMinutes(75), fee.Overstay);
    }

    [TestMethod]
    public void GraceIsFreeAndPartialMinutesRoundUp()
    {
        Assert.AreEqual(0, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromMinutes(14), 15));
        Assert.AreEqual(0, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromMinutes(15.1), 15));
        Assert.AreEqual(1, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromMinutes(15.5), 15));
        Assert.AreEqual(2, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromMinutes(16.1), 15));
        Assert.AreEqual(3, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromMinutes(18), 15));
        Assert.AreEqual(0, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromSeconds(29), 0));
        Assert.AreEqual(1, ChargingOverstayFee.BillableMinutesFor(TimeSpan.FromSeconds(30), 0));
    }

    [TestMethod]
    public void LocationMatchFoldsCaseAndDiacritics()
    {
        var fee = ChargingOverstayFee.Resolve(
            Session(TimeSpan.FromMinutes(10), chargerId: null, location: "  gÖteborg  "),
            [LocationRule("Goteborg", grace: 0, amount: 2)]);

        Assert.IsNotNull(fee);
        Assert.AreEqual(20.0, fee.Amount, 1e-9);
    }

    [TestMethod]
    public void NoFeeWithoutAProvenCableOutTimeOrAResolvableRule()
    {
        var noWallbox = new HistoryChargingSession(
            "session-1", Finished.AddHours(-1), LocationName: "Home", EndedAt: Finished,
            LifecycleState: ChargingSessionLifecycleState.Completed, ChargerId: "charger-1");

        Assert.IsNull(ChargingOverstayFee.Resolve(noWallbox, [ChargerRule()]));
        Assert.IsNull(ChargingOverstayFee.Resolve(
            Session(TimeSpan.FromMinutes(60), chargerId: null, location: "Work"), [LocationRule()]));
        Assert.IsNull(ChargingOverstayFee.Resolve(
            Session(TimeSpan.FromMinutes(60), lifecycle: ChargingSessionLifecycleState.Active),
            [ChargerRule()]));
        Assert.IsNull(ChargingOverstayFee.Resolve(
            Session(TimeSpan.Zero), [ChargerRule(grace: 0)]));
    }

    [TestMethod]
    public void AnInvalidRuleAmountNeverBecomesAFee()
    {
        Assert.IsNull(ChargingOverstayFee.Resolve(Session(TimeSpan.FromHours(1)), [ChargerRule(amount: 0)]));
        Assert.IsNull(ChargingOverstayFee.Resolve(Session(TimeSpan.FromHours(1)), [ChargerRule(amount: double.NaN)]));
        Assert.IsNull(ChargingOverstayFee.Resolve(Session(TimeSpan.FromHours(1)), Array.Empty<ChargingOverstayRule>()));
    }
}
