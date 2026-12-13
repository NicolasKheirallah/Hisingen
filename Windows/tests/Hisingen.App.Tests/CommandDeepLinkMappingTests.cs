using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The parser's typed request becomes a command case and the authority's parameter names. This is
/// translation only; the authority still performs every consent, capability and grant check.
/// </summary>
[TestClass]
public sealed class CommandDeepLinkMappingTests
{
    private static RemoteCommandLink Map(ShellDeepLink link, double defaultTemperature = 21)
    {
        Assert.IsTrue(CommandDeepLinkMapping.TryMap(link, defaultTemperature, out var mapped));
        return mapped;
    }

    [TestMethod]
    public void MapsTheSevenSimpleCommandsToTheirNowControls()
    {
        Assert.AreEqual(CommandCase.Lock,
            Map(new ShellDeepLink(ShellDeepLinkAction.Command, CommandDeepLinkCommand.Lock)).Command);
        Assert.AreEqual(CommandCase.Unlock,
            Map(new ShellDeepLink(ShellDeepLinkAction.Command, CommandDeepLinkCommand.Unlock)).Command);
        Assert.AreEqual(CommandCase.StartPreCleaning,
            Map(new ShellDeepLink(
                ShellDeepLinkAction.Command, CommandDeepLinkCommand.StartPreCleaning)).Command);
        Assert.AreEqual(CommandCase.HonkAndFlash,
            Map(new ShellDeepLink(
                ShellDeepLinkAction.Command, CommandDeepLinkCommand.HonkAndFlash)).Command);
    }

    [TestMethod]
    public void ClimateUsesTheLinkTemperatureOrTheSavedDefault()
    {
        var requested = Map(new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.StartClimate,
            TemperatureCelsius: 22.5), defaultTemperature: 19);
        Assert.AreEqual(CommandCase.StartClimate, requested.Command);
        Assert.AreEqual("22.5", requested.Parameters["temperature"]);

        var fallback = Map(new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.StartClimate), defaultTemperature: 19);
        Assert.AreEqual("19", fallback.Parameters["temperature"]);
    }

    [TestMethod]
    public void TimersBecomeTheAuthorityParameterShape()
    {
        var timer = new ShellTimer(7, 30, 17, 0, new[] { "mon", "wed" }, false);
        var mapped = Map(new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetClimateTimer,
            Timer: timer, Id: "42"));

        Assert.AreEqual(CommandCase.SetClimateTimer, mapped.Command);
        Assert.AreEqual("7", mapped.Parameters["hour"]);
        Assert.AreEqual("30", mapped.Parameters["minute"]);
        Assert.AreEqual("07:30", mapped.Parameters["start"]);
        Assert.AreEqual("17:00", mapped.Parameters["stop"]);
        Assert.AreEqual("mon,wed", mapped.Parameters["weekdays"]);
        Assert.AreEqual("false", mapped.Parameters["active"]);
        Assert.AreEqual("42", mapped.Parameters["id"]);
    }

    [TestMethod]
    public void ChargeLocationsFillTheSourceDefaults()
    {
        var mapped = Map(new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.CreateChargeLocation,
            Alias: "Home"));

        Assert.AreEqual(CommandCase.CreateChargeLocationAtCar, mapped.Command);
        Assert.AreEqual("Home", mapped.Parameters["alias"]);
        Assert.AreEqual("6", mapped.Parameters["amps"]);
        Assert.AreEqual("40", mapped.Parameters["soc"]);
        Assert.AreEqual("true", mapped.Parameters["optimisedCharging"]);
    }

    [TestMethod]
    public void EveryParsedCommandMapsToACase()
    {
        var timer = new ShellTimer(7, 30, 17, 0, Array.Empty<string>(), true);
        foreach (var command in Enum.GetValues<CommandDeepLinkCommand>())
        {
            var link = new ShellDeepLink(
                ShellDeepLinkAction.Command,
                command,
                TemperatureCelsius: 21,
                Amperes: 16,
                Percent: 80,
                DelayMinutes: 120,
                RuntimeMinutes: 10,
                Timer: timer,
                Id: "1",
                Alias: "Home",
                Enabled: true);
            Assert.IsTrue(
                CommandDeepLinkMapping.TryMap(link, 21, out var mapped), command.ToString());
            Assert.IsFalse(string.IsNullOrWhiteSpace(mapped.Command.ToString()));
        }
    }

    [TestMethod]
    public void ANonCommandLinkDoesNotBecomeACommand()
    {
        Assert.IsFalse(CommandDeepLinkMapping.TryMap(
            new ShellDeepLink(ShellDeepLinkAction.Refresh), 21, out _));
        Assert.IsFalse(CommandDeepLinkMapping.TryMap(
            new ShellDeepLink(ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetAmpLimit),
            21, out _));
    }
}
