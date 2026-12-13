using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// SHELL-02: the palette lists the seven macOS remote commands and every row follows the shared
/// authority's answer, with the refusal reason kept visible.
/// </summary>
[TestClass]
public sealed class CommandPaletteCommandsTests
{
    private static readonly CommandCase[] MacCommands =
    [
        CommandCase.Lock,
        CommandCase.Unlock,
        CommandCase.StartClimate,
        CommandCase.StopClimate,
        CommandCase.StartChargingOverride,
        CommandCase.HonkAndFlash,
        CommandCase.StartPreCleaning
    ];

    [TestMethod]
    public void ListsTheSevenMacRemoteCommands()
    {
        var commands = CommandPaletteCommands.Build(null, _ => null);

        Assert.AreEqual(7, commands.Count);
        CollectionAssert.AreEquivalent(
            MacCommands, commands.Select(command => command.Command).ToArray());
        Assert.IsTrue(commands.All(command => command.IsEnabled));
        Assert.IsTrue(commands.All(command => command.DisabledReason is null));
    }

    [TestMethod]
    public void NoHostDisablesEveryRowWithAReason()
    {
        var commands = CommandPaletteCommands.Build(
            "Remote commands aren't connected in this session.", _ => null);

        Assert.AreEqual(7, commands.Count);
        Assert.IsTrue(commands.All(command => !command.IsEnabled));
        Assert.IsTrue(commands.All(command =>
            command.DisabledReason == "Remote commands aren't connected in this session."));
    }

    [TestMethod]
    public void AnAuthorityRefusalDisablesOnlyThatCommand()
    {
        var commands = CommandPaletteCommands.Build(
            null,
            command => command == CommandCase.Unlock
                ? "Remote controls are switched off. Turn them on in Settings."
                : null);

        var unlock = commands.Single(command => command.Command == CommandCase.Unlock);
        Assert.IsFalse(unlock.IsEnabled);
        StringAssert.Contains(unlock.DisabledReason!, "Remote controls");

        foreach (var command in commands.Where(command => command.Command != CommandCase.Unlock))
        {
            Assert.IsTrue(command.IsEnabled, command.Command.ToString());
            Assert.IsNull(command.DisabledReason);
        }
    }

    [TestMethod]
    public void StartClimateCarriesTheConfiguredTemperatureAndOtherRowsStayEmpty()
    {
        var climate = new Dictionary<string, string> { ["temperature"] = "22.5" };
        var commands = CommandPaletteCommands.Build(null, _ => null, climate);

        var start = commands.Single(command => command.Command == CommandCase.StartClimate);
        Assert.AreEqual("22.5", start.Parameters["temperature"]);
        Assert.AreEqual(NowQuickControl.Climate, start.Control);

        var lockCommand = commands.Single(command => command.Command == CommandCase.Lock);
        Assert.AreEqual(0, lockCommand.Parameters.Count);
        Assert.AreEqual(NowQuickControl.Locks, lockCommand.Control);
    }
}
