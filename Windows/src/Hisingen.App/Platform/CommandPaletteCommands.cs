using Hisingen.Domain;
using Hisingen.Persistence.Commands;

namespace Hisingen.App.Platform;

/// <summary>One remote command row in the palette, with the authority's answer and reason.</summary>
public sealed record CommandPaletteRemoteCommand(
    CommandCase Command,
    NowQuickControl Control,
    string TitleKey,
    string TitleFallback,
    IReadOnlyDictionary<string, string> Parameters,
    bool IsEnabled,
    string? DisabledReason);

/// <summary>
/// The seven remote commands the macOS palette offers. A row is disabled, never hidden, when the
/// host or the shared authority cannot admit it; the reason is the authority's own words.
/// </summary>
public static class CommandPaletteCommands
{
    private static readonly (CommandCase Command, NowQuickControl Control, string Key, string Fallback)[] Definitions =
    [
        (CommandCase.Lock, NowQuickControl.Locks, "RemoteCommand.Lock", "Lock"),
        (CommandCase.Unlock, NowQuickControl.Locks, "RemoteCommand.Unlock", "Unlock"),
        (CommandCase.StartClimate, NowQuickControl.Climate, "RemoteCommand.StartClimate", "Start climate"),
        (CommandCase.StopClimate, NowQuickControl.Climate, "RemoteCommand.StopClimate", "Stop climate"),
        (CommandCase.StartChargingOverride, NowQuickControl.Charging, "NowChargeNow", "Charge now"),
        (CommandCase.HonkAndFlash, NowQuickControl.Locate, "RemoteCommand.HonkAndFlash", "Honk and flash"),
        (CommandCase.StartPreCleaning, NowQuickControl.AirCleaning,
            "RemoteCommand.StartPreCleaning", "Start pre-cleaning")
    ];

    /// <summary>
    /// Builds the fixed seven rows. <paramref name="unavailableReason"/> disables every row when
    /// no command path is mounted; otherwise <paramref name="authorityReason"/> answers per case.
    /// </summary>
    public static IReadOnlyList<CommandPaletteRemoteCommand> Build(
        string? unavailableReason,
        Func<CommandCase, string?> authorityReason,
        IReadOnlyDictionary<string, string>? climateParameters = null)
    {
        ArgumentNullException.ThrowIfNull(authorityReason);
        var climate = climateParameters is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(climateParameters, StringComparer.Ordinal);
        var commands = new List<CommandPaletteRemoteCommand>(Definitions.Length);
        foreach (var definition in Definitions)
        {
            var reason = unavailableReason ?? authorityReason(definition.Command);
            var parameters = definition.Command == CommandCase.StartClimate
                ? new Dictionary<string, string>(climate, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            commands.Add(new CommandPaletteRemoteCommand(
                definition.Command, definition.Control, definition.Key, definition.Fallback,
                parameters, reason is null, reason));
        }

        return commands;
    }
}
