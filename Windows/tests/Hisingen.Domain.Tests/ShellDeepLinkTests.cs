using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// SHELL-03: every macOS deep-link verb and query parses into a typed request, and an unknown or
/// malformed link is refused before the shell can select a car or reach the command authority.
/// </summary>
[TestClass]
public sealed class ShellDeepLinkTests
{
    private static ShellDeepLink Parse(string url)
    {
        Assert.IsTrue(Uri.TryCreate(url, UriKind.Absolute, out var uri), url);
        Assert.IsTrue(ShellDeepLinkParser.TryParse(uri, out var link), url);
        return link;
    }

    private static void Reject(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        Assert.IsFalse(ShellDeepLinkParser.TryParse(uri, out _), url);
    }

    [TestMethod]
    public void ParsesSelectionRefreshSettingsAndStatus()
    {
        var selected = Parse("hisingen://select-car?vin=YV1ABCDEF1234567");
        Assert.AreEqual(ShellDeepLinkAction.SelectCar, selected.Action);
        Assert.AreEqual("YV1ABCDEF1234567", selected.Vin);

        var indexed = Parse("hisingen://switch-car?index=2");
        Assert.AreEqual(ShellDeepLinkAction.SelectCar, indexed.Action);
        Assert.AreEqual(2, indexed.VehicleIndex);

        Assert.AreEqual(ShellDeepLinkAction.Refresh, Parse("hisingen://refresh").Action);
        Assert.AreEqual(ShellDeepLinkAction.Settings, Parse("hisingen://settings").Action);
        Assert.AreEqual(ShellDeepLinkAction.ToggleSettings, Parse("hisingen://toggle-settings").Action);
        Assert.AreEqual(ShellDeepLinkAction.Status, Parse("hisingen://status").Action);
        Assert.AreEqual(ShellDeepLinkAction.Status, Parse("hisingen://toggle").Action);
    }

    [TestMethod]
    public void ParsesClimateTemperatureAndPinsItToTheControlRange()
    {
        var start = Parse("hisingen://climate/start?temp=21.5");
        Assert.AreEqual(CommandDeepLinkCommand.StartClimate, start.Command);
        Assert.AreEqual(21.5, start.TemperatureCelsius);

        var alias = Parse("hisingen://climatization/start?temperature=30");
        Assert.AreEqual(30d, alias.TemperatureCelsius);

        Assert.AreEqual(30d, Parse("hisingen://climate/start?temp=99").TemperatureCelsius);
        Assert.AreEqual(16d, Parse("hisingen://climate/start?temp=5").TemperatureCelsius);
        Assert.IsNull(Parse("hisingen://climate/start").TemperatureCelsius);
        Assert.AreEqual(CommandDeepLinkCommand.StopClimate,
            Parse("hisingen://climatization/stop").Command);
    }

    [TestMethod]
    [DataRow("hisingen://lock", CommandDeepLinkCommand.Lock)]
    [DataRow("hisingen://lock-reduced-guard", CommandDeepLinkCommand.LockReducedGuard)]
    [DataRow("hisingen://lock-reduced", CommandDeepLinkCommand.LockReducedGuard)]
    [DataRow("hisingen://unlock", CommandDeepLinkCommand.Unlock)]
    [DataRow("hisingen://flash", CommandDeepLinkCommand.FlashLights)]
    [DataRow("hisingen://flash-lights", CommandDeepLinkCommand.FlashLights)]
    [DataRow("hisingen://honk", CommandDeepLinkCommand.HonkAndFlash)]
    [DataRow("hisingen://honk-flash", CommandDeepLinkCommand.HonkAndFlash)]
    [DataRow("hisingen://horn", CommandDeepLinkCommand.HonkHorn)]
    [DataRow("hisingen://precleaning/start", CommandDeepLinkCommand.StartPreCleaning)]
    [DataRow("hisingen://precleaning/stop", CommandDeepLinkCommand.StopPreCleaning)]
    [DataRow("hisingen://windows/open", CommandDeepLinkCommand.OpenWindows)]
    [DataRow("hisingen://windows/close", CommandDeepLinkCommand.CloseWindows)]
    [DataRow("hisingen://tailgate/open", CommandDeepLinkCommand.OpenTailgate)]
    [DataRow("hisingen://tailgate/close", CommandDeepLinkCommand.CloseTailgate)]
    [DataRow("hisingen://trunk/unlock", CommandDeepLinkCommand.UnlockTrunk)]
    [DataRow("hisingen://charging/override-start", CommandDeepLinkCommand.StartCharging)]
    [DataRow("hisingen://charging/override-stop", CommandDeepLinkCommand.StopCharging)]
    [DataRow("hisingen://ota/install", CommandDeepLinkCommand.InstallOtaNow)]
    [DataRow("hisingen://ota/cancel", CommandDeepLinkCommand.CancelOta)]
    [DataRow("hisingen://engine/stop", CommandDeepLinkCommand.StopEngine)]
    [DataRow("hisingen://charge-limit?amps=16", CommandDeepLinkCommand.SetAmpLimit)]
    [DataRow("hisingen://charge-target?percent=80", CommandDeepLinkCommand.SetChargeTarget)]
    [DataRow("hisingen://ota/schedule?delay=120", CommandDeepLinkCommand.ScheduleOta)]
    [DataRow("hisingen://engine/start", CommandDeepLinkCommand.StartEngine)]
    [DataRow("hisingen://charge-timer/set?start=07:30&stop=17:00",
        CommandDeepLinkCommand.SetChargeTimer)]
    [DataRow("hisingen://climate-timer/set?start=07:30&stop=17:00",
        CommandDeepLinkCommand.SetClimateTimer)]
    [DataRow("hisingen://climate-timer/delete?id=1", CommandDeepLinkCommand.DeleteClimateTimer)]
    [DataRow("hisingen://charge-location/add?alias=Home",
        CommandDeepLinkCommand.CreateChargeLocation)]
    [DataRow("hisingen://charge-location/alias?id=1&alias=Home",
        CommandDeepLinkCommand.UpdateChargeLocationAlias)]
    [DataRow("hisingen://charge-location/amps?id=1&amps=16",
        CommandDeepLinkCommand.UpdateChargeLocationAmpLimit)]
    [DataRow("hisingen://charge-location/soc?id=1&soc=80",
        CommandDeepLinkCommand.UpdateChargeLocationMinimumSoc)]
    [DataRow("hisingen://charge-location/optimised?id=1",
        CommandDeepLinkCommand.SetChargeLocationOptimisedCharging)]
    [DataRow("hisingen://charge-location/delete?id=1",
        CommandDeepLinkCommand.DeleteChargeLocation)]
    public void ParsesEverySupportedRemoteVerb(string url, CommandDeepLinkCommand expected)
    {
        var link = Parse(url);
        Assert.AreEqual(ShellDeepLinkAction.Command, link.Action);
        Assert.AreEqual(expected, link.Command);
    }

    [TestMethod]
    public void CarriesATargetVinForACommandWithoutLeakingItIntoOtherFields()
    {
        var link = Parse("hisingen://lock?vin=YV1ABCDEF1234567");
        Assert.AreEqual(CommandDeepLinkCommand.Lock, link.Command);
        Assert.AreEqual("YV1ABCDEF1234567", link.Vin);

        var ota = Parse("hisingen://ota/install?vin=YV1ABCDEF1234567");
        Assert.AreEqual(CommandDeepLinkCommand.InstallOtaNow, ota.Command);
        Assert.AreEqual("YV1ABCDEF1234567", ota.Vin);
    }

    [TestMethod]
    public void ChargingValuesArePinnedAndDefaultsAreExplicit()
    {
        var amps = Parse("hisingen://charge-limit?amps=16");
        Assert.AreEqual(16, amps.Amperes);
        Assert.AreEqual(6, Parse("hisingen://charge-limit?amps=2").Amperes);
        Assert.AreEqual(32, Parse("hisingen://charge-limit?amps=64").Amperes);

        Assert.AreEqual(80, Parse("hisingen://charge-target").Percent);
        Assert.AreEqual(40, Parse("hisingen://charge-target?percent=10").Percent);
        Assert.AreEqual(100, Parse("hisingen://charge-target?target=110").Percent);

        Reject("hisingen://charge-limit");
        Reject("hisingen://charge-limit?amps=half");
        Reject("hisingen://charge-target?percent=80&target=70");
    }

    [TestMethod]
    public void OtaAndEngineValuesOnlyAcceptTheControlOptions()
    {
        Assert.AreEqual(480, Parse("hisingen://ota/schedule?delay=480").DelayMinutes);
        Assert.AreEqual(15, Parse("hisingen://engine/start").RuntimeMinutes);
        Assert.AreEqual(5, Parse("hisingen://engine/start?minutes=5").RuntimeMinutes);

        Reject("hisingen://ota/schedule");
        Reject("hisingen://ota/schedule?delay=60");
        Reject("hisingen://engine/start?minutes=20");
    }

    [TestMethod]
    public void TimersCarryStartStopWeekdaysAndTheActiveFlag()
    {
        var charge = Parse("hisingen://charge-timer/set?start=07:30&stop=17:00&weekdays=mon,wed&active=false");
        Assert.AreEqual(CommandDeepLinkCommand.SetChargeTimer, charge.Command);
        Assert.IsNotNull(charge.Timer);
        Assert.AreEqual(7, charge.Timer.StartHour);
        Assert.AreEqual(30, charge.Timer.StartMinute);
        Assert.AreEqual(17, charge.Timer.StopHour);
        Assert.AreEqual(0, charge.Timer.StopMinute);
        CollectionAssert.AreEqual(new[] { "mon", "wed" }, charge.Timer.Weekdays.ToArray());
        Assert.IsFalse(charge.Timer.Active);

        var climate = Parse("hisingen://climatization/timer-set?start=08:00&stop=09:00&id=42");
        Assert.AreEqual(CommandDeepLinkCommand.SetClimateTimer, climate.Command);
        Assert.AreEqual("42", climate.Id);
        Assert.AreEqual(0, climate.Timer!.Weekdays.Count);
        Assert.IsTrue(climate.Timer.Active);
    }

    [TestMethod]
    public void ChargeLocationsCarryTheirRequiredFieldsAndDefaults()
    {
        var added = Parse(
            "hisingen://charge-location/add?alias=Home&amps=16&soc=80&optimised=false");
        Assert.AreEqual(CommandDeepLinkCommand.CreateChargeLocation, added.Command);
        Assert.AreEqual("Home", added.Alias);
        Assert.AreEqual(16, added.Amperes);
        Assert.AreEqual(80, added.Percent);
        Assert.IsFalse(added.Enabled);

        var defaults = Parse("hisingen://charge-location/add?alias=Work");
        Assert.IsNull(defaults.Amperes);
        Assert.IsNull(defaults.Percent);
        Assert.IsTrue(defaults.Enabled);

        var renamed = Parse("hisingen://charge-location/rename?id=1&alias=Office");
        Assert.AreEqual(CommandDeepLinkCommand.UpdateChargeLocationAlias, renamed.Command);
        Assert.AreEqual("1", renamed.Id);
        Assert.AreEqual("Office", renamed.Alias);
        Assert.AreEqual(40, Parse("hisingen://charge-location/soc?id=1&soc=10").Percent);
        Assert.IsFalse(Parse("hisingen://charge-location/optimised?id=1&enabled=off").Enabled);
    }

    [TestMethod]
    public void RejectsUnknownAndMalformedLinks()
    {
        Reject("hisingen://self-destruct");
        Reject("https://example.test/lock");
        Reject("hisingen://command/lock");
        Reject("hisingen://lock?foo=1");
        Reject("hisingen://refresh?vin=YV1ABCDEF1234567");
        Reject("hisingen://select-car");
        Reject("hisingen://select-car?vin=a&vin=b");
        Reject("hisingen://select-car?vin=a&index=1");
        Reject("hisingen://select-car?index=-1");
        Reject("hisingen://climate/start?temp=nan");
        Reject("hisingen://climate/start?temp=21&temperature=22");
        Reject("hisingen://charge-timer/set?start=24:00&stop=17:00");
        Reject("hisingen://charge-timer/set?start=07:30&stop=17:00&weekdays=fun");
        Reject("hisingen://charge-timer/set?start=07:30&stop=17:00&active=maybe");
        Reject("hisingen://climate-timer/delete");
        Reject("hisingen://charge-location/add");
        Reject("hisingen://charge-location/amps?id=1");
        Reject("hisingen://charge-location/delete?id=");
        Reject("hisingen://lock#fragment");
        Reject("hisingen://owner@lock");
        Reject("hisingen://lock:80");
        Reject("hisingen://refresh?x=" + new string('a', ShellDeepLinkParser.MaximumUriLength));
    }

    [TestMethod]
    public void TheOriginalCommandShapeStillWorksWithoutQueries()
    {
        Assert.IsTrue(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/lock"), out var lockCommand));
        Assert.AreEqual(CommandDeepLinkCommand.Lock, lockCommand);

        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/lock?vin=YV1ABCDEF1234567"), out _));
    }
}
