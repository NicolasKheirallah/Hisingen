using System.Collections.ObjectModel;
using System.Globalization;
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
        string? accessibilityName = null)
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

/// <summary>
/// One car in the fleet tooltip. Every figure is an already-localized string from the host;
/// a null figure means "not reported" and is never shown as zero or filled in.
/// </summary>
public sealed record TrayFleetEntry(
    string Id,
    string Name,
    string VinSuffix,
    bool Selected,
    bool SignInRequired,
    string? BatteryText = null,
    string? FuelText = null,
    string? RangeText = null,
    string? LockText = null)
{
    /// <summary>Figures available for this car, in the source order: battery, fuel, range, lock.</summary>
    public IReadOnlyList<string> Figures
    {
        get
        {
            var figures = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(BatteryText))
            {
                figures.Add(BatteryText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(FuelText))
            {
                figures.Add(FuelText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(RangeText))
            {
                figures.Add(RangeText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(LockText))
            {
                figures.Add(LockText.Trim());
            }

            return figures;
        }
    }

    /// <summary>Compact Switch Vehicle label: name, VIN suffix and reported battery only.</summary>
    public string SwitchLabel
    {
        get
        {
            var parts = new List<string>(3) { string.IsNullOrWhiteSpace(Name) ? VinSuffix : Name.Trim() };
            if (!string.IsNullOrWhiteSpace(VinSuffix))
            {
                parts.Add("VIN " + VinSuffix.Trim());
            }

            if (!string.IsNullOrWhiteSpace(BatteryText))
            {
                parts.Add(BatteryText.Trim());
            }

            return string.Join(" · ", parts);
        }
    }
}

/// <summary>A brand with no signed-in car: it gets a Switch Vehicle row that asks for sign-in.</summary>
public sealed record TrayDormantBrand(string Id, string Name);

/// <summary>The fleet tooltip payload. The title is host-supplied and may already carry state text.</summary>
public sealed record TrayFleetTooltip(
    string Title,
    IReadOnlyList<TrayFleetEntry> Vehicles,
    IReadOnlyList<TrayDormantBrand> DormantBrands,
    string? SignInHint = null);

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
    string? SignInHint = null)
{
    public static TrayMenuModel Empty { get; } =
        new([], [], []);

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
        Def(SaveCurrentLocation, CommandCase.CreateChargeLocationAtCar, "alias")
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

/// <summary>
/// Pure tooltip composition. Sign-in-required cars come first, then the active car, then the
/// rest. Only strings the host supplied are printed; an absent figure is omitted. The result is
/// clipped to the Shell_NotifyIcon tip limit without splitting a surrogate pair.
/// </summary>
public static class TrayFleetTooltipComposer
{
    public const int TipLimit = 127;
    private const string Separator = " · ";
    private const string Ellipsis = "…";
    private const string ActiveMarker = "• ";

    public static IReadOnlyList<string> Lines(TrayFleetTooltip tooltip)
    {
        ArgumentNullException.ThrowIfNull(tooltip);
        var lines = new List<string> { tooltip.Title ?? string.Empty };
        foreach (var car in Order(tooltip.Vehicles))
        {
            var marker = car.Selected ? ActiveMarker : string.Empty;
            var figures = car.Figures;
            var line = figures.Count == 0
                ? marker + car.Name
                : marker + car.Name + Separator + string.Join(Separator, figures);
            lines.Add(line);
        }

        if (!string.IsNullOrWhiteSpace(tooltip.SignInHint))
        {
            lines.Add(tooltip.SignInHint.Trim());
        }

        return lines;
    }

    /// <summary>
    /// The inline title line carries the active car's lock and battery, followed by the fleet
    /// lines that fit. A long fleet is truncated with an explicit "+N more" line rather than
    /// silently dropped cars.
    /// </summary>
    public static string Compose(TrayFleetTooltip tooltip, int limit = TipLimit)
    {
        var lines = new List<string>(Lines(tooltip));
        var active = tooltip.Vehicles.FirstOrDefault(car => car.Selected && !car.SignInRequired);
        var headline = tooltip.Title ?? string.Empty;
        if (active is not null)
        {
            var inline = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(active.LockText))
            {
                inline.Add(active.LockText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(active.BatteryText))
            {
                inline.Add(active.BatteryText.Trim());
            }

            if (inline.Count > 0)
            {
                headline += Separator + string.Join(Separator, inline);
            }
        }

        lines[0] = headline;
        var joined = string.Join("\n", lines);
        if (joined.Length <= limit)
        {
            return joined;
        }

        var taken = new List<string> { lines[0] };
        var length = lines[0].Length;
        for (var index = 1; index < lines.Count; index++)
        {
            var cost = 1 + lines[index].Length;
            if (length + cost > limit)
            {
                break;
            }

            taken.Add(lines[index]);
            length += cost;
        }

        var hidden = lines.Count - taken.Count;
        if (hidden > 0)
        {
            var more = string.Format(CultureInfo.CurrentCulture, "+{0} more", hidden);
            var room = limit - length - 1 - more.Length;
            if (room >= 0)
            {
                taken.Add(more);
            }
            else if (length + 1 + 1 <= limit)
            {
                taken.Add(Ellipsis);
            }
        }

        var result = string.Join("\n", taken);
        return result.Length <= limit ? result : Clip(result, limit);
    }

    private static IEnumerable<TrayFleetEntry> Order(IReadOnlyList<TrayFleetEntry> vehicles) =>
        vehicles
            .OrderBy(car => car.SignInRequired ? 0 : 1)
            .ThenBy(car => car.Selected ? 0 : 1);

    private static string Clip(string value, int limit)
    {
        if (value.Length <= limit)
        {
            return value;
        }

        var end = char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit;
        return value[..end];
    }
}
