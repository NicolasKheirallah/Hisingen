using System.Collections.ObjectModel;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;

namespace Hisingen.App.Platform;

/// <summary>
/// The app-side tray menu model. This is deliberately distinct from
/// <c>Hisingen.Domain.TrayMenuModel</c>: the domain record carries the legacy summary/status
/// rows and stays untouched, while this one carries the command breadth, the fleet tooltip and
/// the fleet data. <see cref="TrayIcon"/> keeps accepting both models.
/// A row here is only a request. Nothing in this file dispatches, reads telemetry or signs in.
/// </summary>

/// <summary>One command the tray may offer. Parameters are copied, never shared with the caller.</summary>
public sealed class TrayCommandRequest
{
    public TrayCommandRequest(
        CommandCase command,
        string vehicleId,
        string label,
        IReadOnlyDictionary<string, string>? parameters = null,
        string? disabledReason = null,
        string? keyHint = null,
        string? helpText = null,
        string? accessibilityName = null,
        Action? invoke = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Command = command;
        VehicleId = vehicleId ?? string.Empty;
        Label = label;
        Parameters = parameters is null
            ? new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal))
            : new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(parameters, StringComparer.Ordinal));
        DisabledReason = string.IsNullOrWhiteSpace(disabledReason) ? null : disabledReason.Trim();
        KeyHint = string.IsNullOrWhiteSpace(keyHint) ? null : keyHint.Trim();
        HelpText = string.IsNullOrWhiteSpace(helpText) ? null : helpText.Trim();
        AccessibilityName = accessibilityName;
        Invoke = invoke;
    }

    public CommandCase Command { get; }

    /// <summary>Opaque host id of the car this request targets; the host checks scope before sending.</summary>
    public string VehicleId { get; }

    public string Label { get; }

    public IReadOnlyDictionary<string, string> Parameters { get; }

    /// <summary>When set, the row stays visible but grayed and cannot raise a request.</summary>
    public string? DisabledReason { get; }

    /// <summary>Localized key-equivalent text, drawn after a tab in the menu item.</summary>
    public string? KeyHint { get; }

    public string? HelpText { get; }

    public string? AccessibilityName { get; }

    /// <summary>
    /// Set for a row that is a host action rather than a plain command, such as toggling a
    /// reported timer. The tray still only raises the request; the host runs the action and
    /// rechecks its own gate.
    /// </summary>
    public Action? Invoke { get; }

    public bool IsCustom => Invoke is not null;

    public bool IsEnabled => DisabledReason is null;

    /// <summary>The name a host should put on an accessibility element for this row.</summary>
    public string Name => string.IsNullOrWhiteSpace(AccessibilityName)
        ? Label
        : AccessibilityName!;

    /// <summary>Menu text: reason and shortcut are added without changing the command's name.</summary>
    public string MenuText
    {
        get
        {
            var text = Label;
            if (DisabledReason is { Length: > 0 } reason)
            {
                text += " — " + reason;
            }

            if (KeyHint is { Length: > 0 } hint)
            {
                text += "\t" + hint;
            }

            return text;
        }
    }
}

/// <summary>A submenu of related commands, in the order the host supplied.</summary>
public sealed record TrayCommandGroup(string Label, IReadOnlyList<TrayCommandRequest> Rows)
{
    public TrayCommandGroup(string label, params TrayCommandRequest[] rows)
        : this(label, (IReadOnlyList<TrayCommandRequest>)rows)
    {
    }
}

/// <summary>An item in the compact tray's Quick Controls menu. A null invocation makes it unavailable.</summary>
public sealed record TrayAccessibilityActionDescriptor(
    string Id,
    string Name,
    Action? Invoke,
    string? HelpText = null);

/// <summary>
/// Commands and fleet data the tray draws in addition to the legacy
/// summary/status menu. A source function is preferred so per-row reasons stay current.
/// </summary>
public sealed record TrayMenuModel(
    IReadOnlyList<TrayCommandGroup> CommandGroups,
    IReadOnlyList<TrayFleetEntry> Fleet,
    IReadOnlyList<TrayDormantBrand> DormantBrands,
    string? SignInHint = null,
    bool CompactPanelVisible = false,
    string? CompactPanelLabel = null)
{
    public static TrayMenuModel Empty { get; } =
        new([], [], []);

    /// <summary>
    /// The fixed compact-panel row is a toggle: it reads as an open while the panel is
    /// hidden and as a close while the panel is visible. The host rebuilds this model on
    /// every menu open, so the label follows the live visibility instead of the value the
    /// tray icon was constructed with.
    /// </summary>
    public static string CompactToggleLabel(bool compactVisible, string openLabel, string closeLabel) =>
        compactVisible ? closeLabel : openLabel;

    public IEnumerable<TrayCommandRequest> AllCommands => CommandGroups.SelectMany(group => group.Rows);
}

/// <summary>
/// Stable row keys. A host builds rows from these so a row's case and parameters cannot drift
/// between the menu, an accessibility action and the CLI.
/// </summary>
public static class TrayCommandCatalog
{
    public const string Lock = "lock";
    public const string Unlock = "unlock";
    public const string StartClimate = "start-climate";
    public const string StopClimate = "stop-climate";
    public const string StartAirCleaning = nameof(CommandCase.StartPreCleaning);
    public const string StopAirCleaning = nameof(CommandCase.StopPreCleaning);
    public const string Flash = "flash-lights";
    public const string Honk = "honk-horn";
    public const string HonkFlash = "honk-flash";
    public const string UnlockTrunk = "unlock-trunk";
    public const string OpenTailgate = "open-tailgate";
    public const string CloseTailgate = "close-tailgate";
    public const string CloseWindows = "close-windows";
    public const string VentWindows = "open-windows";
    public const string ChargeNow = "start-charge-override";
    public const string StopCharging = "stop-charge-override";
    public const string ChargeTimer = "set-charge-timer";
    public const string ClimateTimer = "set-climate-timer";
    public const string DeleteClimateTimer = "delete-climate-timer";
    public const string ScheduleOtaTwoHours = "schedule-ota-2h";
    public const string ScheduleOtaEightHours = "schedule-ota-8h";
    public const string ScheduleOtaTwelveHours = "schedule-ota-12h";
    public const string InstallOta = "install-ota";
    public const string CancelOta = "cancel-ota";
    public const string SaveCurrentLocation = "save-current-location";
    public const string SetChargeLocationOptimisedCharging = "set-charge-location-optimised-charging";

    /// <summary>A row definition: case, default parameters and, where needed, the value the host must add.</summary>
    public sealed record Definition(
        string Key,
        CommandCase Command,
        IReadOnlyDictionary<string, string> Parameters,
        string? RequiredParameter = null);

    private static readonly IReadOnlyDictionary<string, string> None =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));

    private static Definition Def(string key, CommandCase command, string? required = null, params string[] pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index + 1 < pairs.Length; index += 2)
        {
            values[pairs[index]] = pairs[index + 1];
        }

        return new Definition(
            key, command,
            new ReadOnlyDictionary<string, string>(values), required);
    }

    public static IReadOnlyList<Definition> All { get; } = (Definition[])[
        Def(Lock, CommandCase.Lock),
        Def(Unlock, CommandCase.Unlock),
        Def(StartClimate, CommandCase.StartClimate),
        Def(StopClimate, CommandCase.StopClimate),
        Def(StartAirCleaning, CommandCase.StartPreCleaning),
        Def(StopAirCleaning, CommandCase.StopPreCleaning),
        Def(Flash, CommandCase.FlashLights),
        Def(Honk, CommandCase.HonkHorn),
        Def(HonkFlash, CommandCase.HonkAndFlash),
        Def(UnlockTrunk, CommandCase.UnlockTrunk),
        Def(OpenTailgate, CommandCase.OpenTailgate),
        Def(CloseTailgate, CommandCase.CloseTailgate),
        Def(CloseWindows, CommandCase.CloseWindows),
        Def(VentWindows, CommandCase.OpenWindows),
        Def(ChargeNow, CommandCase.StartChargingOverride),
        Def(StopCharging, CommandCase.StopChargingOverride),
        Def(ChargeTimer, CommandCase.SetGlobalChargeTimer, "hour"),
        Def(ClimateTimer, CommandCase.SetClimateTimer, "hour"),
        Def(DeleteClimateTimer, CommandCase.DeleteClimateTimer, "id"),
        Def(ScheduleOtaTwoHours, CommandCase.ScheduleOta, null, "minutes", "120"),
        Def(ScheduleOtaEightHours, CommandCase.ScheduleOta, null, "minutes", "480"),
        Def(ScheduleOtaTwelveHours, CommandCase.ScheduleOta, null, "minutes", "720"),
        Def(InstallOta, CommandCase.InstallOtaNow),
        Def(CancelOta, CommandCase.CancelOta),
        Def(SaveCurrentLocation, CommandCase.CreateChargeLocationAtCar, "alias"),
        Def(SetChargeLocationOptimisedCharging, CommandCase.SetChargeLocationOptimisedCharging, "id")
    ];

    /// <summary>The definition for a key, or null. Unknown keys never produce a request.</summary>
    public static Definition? Find(string key) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : All.FirstOrDefault(definition => string.Equals(definition.Key, key, StringComparison.Ordinal));

    /// <summary>
    /// Builds a row with the catalog's default parameters plus host-supplied overrides. A row whose
    /// required parameter is missing is returned disabled with <paramref name="missingReason"/>;
    /// it stays visible so the reader can see what the command needs.
    /// </summary>
    public static TrayCommandRequest Create(
        string key,
        string vehicleId,
        string label,
        string? missingReason = null,
        IReadOnlyDictionary<string, string>? overrides = null,
        string? keyHint = null,
        string? helpText = null,
        string? accessibilityName = null)
    {
        var definition = Find(key)
            ?? throw new ArgumentException("Unknown tray command key.", nameof(key));
        var parameters = new Dictionary<string, string>(definition.Parameters, StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var (name, value) in overrides)
            {
                parameters[name] = value;
            }
        }

        string? reason = null;
        if (definition.RequiredParameter is { Length: > 0 } required
            && (!parameters.TryGetValue(required, out var supplied) || string.IsNullOrWhiteSpace(supplied)))
        {
            reason = string.IsNullOrWhiteSpace(missingReason)
                ? "Needs a value in Plan"
                : missingReason;
        }

        return new TrayCommandRequest(
            definition.Command, vehicleId, label, parameters, reason,
            keyHint, helpText, accessibilityName);
    }
}
