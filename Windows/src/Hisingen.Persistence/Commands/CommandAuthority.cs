using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.Commands;

/// <summary>All 33 vehicle command cases from the source command catalog.</summary>
public enum CommandCase
{
    StartClimate, StopClimate, StartPreCleaning, StopPreCleaning,
    Lock, LockReducedGuard, Unlock, UnlockTrunk, OpenTailgate, CloseTailgate,
    OpenWindows, CloseWindows, FlashLights, HonkAndFlash, HonkHorn,
    SetChargeTarget, SetAmpLimit, StartChargingOverride, StopChargingOverride,
    SetGlobalChargeTimer, SetClimateTimer, DeleteClimateTimer,
    ScheduleOta, InstallOtaNow, CancelOta,
    CreateChargeLocationAtCar, UpdateChargeLocationAlias, UpdateChargeLocationAmpLimit,
    UpdateChargeLocationMinimumSoc, SetChargeLocationOptimisedCharging, DeleteChargeLocation,
    StartEngine, StopEngine
}

public enum CommandStatus
{
    DeniedOptIn, DeniedCapability, DeniedScope, DeniedParameters, DeniedCooldown,
    DeniedConfirmation, Cancelled, TimedOut, TransportFailed, Delivered, Observed,
    // Appended so existing numeric values keep their meaning. The transport was entered and its
    // wait ran out, so the vehicle may already have the command: never shown as not sent.
    UnknownOutcome,
    // Appended. An undo offered only inside the thirty-second window after delivery.
    UndoExpired
}

public readonly record struct CommandRequest(
    CommandCase Case,
    TripHistoryScope Scope,
    IReadOnlyDictionary<string, string> Parameters,
    string Feature,
    string Capability,
    bool RequiresConfirmation,
    int? PreviousChargeTarget = null);

public readonly record struct CommandResult(
    CommandStatus Status,
    string ReceiptId,
    DateTimeOffset At,
    TimeSpan? RetryAfter = null,
    ProviderCommandStage Stage = ProviderCommandStage.Delivered);

public interface IOwnerVerifier
{
    /// <summary>True when the owner asked to be verified for routine commands too.</summary>
    bool RequiredForEveryCommand => false;

    Task<bool> VerifyAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Verifies the owner for one concrete command. The default keeps existing verifiers working;
    /// scoped implementations can name the command and the masked vehicle in their prompt.
    /// </summary>
    Task<bool> VerifyAsync(CommandRequest request, CancellationToken cancellationToken) =>
        VerifyAsync(cancellationToken);
}

public interface ICommandTransport
{
    /// <summary>The last accepted send's stage. Transports that cannot tell keep the delivered
    /// default, so no surface invents a stronger claim than the provider made.</summary>
    ProviderCommandStage Stage => ProviderCommandStage.Delivered;

    Task<bool> SendAsync(CommandRequest request, string receiptId, CancellationToken cancellationToken);
}

/// <summary>
/// Headless CLI owner verifier used when no Windows Hello owner window exists. Fails closed for
/// every <see cref="CommandRiskLevel.SecuritySensitive"/> or <see cref="CommandRiskLevel.Destructive"/>
/// command and whenever <paramref name="requiredForEveryCommand"/> is enabled, matching macOS where
/// <c>--confirm</c> satisfies confirmation but never bypasses device-owner authentication.
/// </summary>
public sealed class CommandLineOwnerVerifier(bool requiredForEveryCommand) : IOwnerVerifier
{
    public bool RequiredForEveryCommand => requiredForEveryCommand;

    public Task<bool> VerifyAsync(CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<bool> VerifyAsync(CommandRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(
            !cancellationToken.IsCancellationRequested
            && !requiredForEveryCommand
            && CommandRisk.LevelFor(request.Case) == CommandRiskLevel.Routine);
}

/// <summary>The source risk tiers. Only the non-routine tiers prompt and offer an undo.</summary>
public enum CommandRiskLevel
{
    Routine,
    SecuritySensitive,
    Destructive
}

public enum CommandParameterKind
{
    Integer,
    Boolean,
    Text,
    TimeOfDay,
    Weekdays,
    ClimateTemperature
}

/// <summary>
/// One input a case accepts. The same specification drives the UI query and the pre-send
/// validation, so a control can never advertise a shape the authority would refuse.
/// </summary>
public sealed record CommandParameterSpec(
    string Name,
    CommandParameterKind Kind,
    bool Required,
    int? Minimum = null,
    int? Maximum = null,
    int? MaxLength = null,
    string? Example = null)
{
    public string Description => Kind switch
    {
        CommandParameterKind.Integer =>
            $"{Name} (whole number {Minimum}-{Maximum}{(Required ? ", required" : ", optional")})",
        CommandParameterKind.ClimateTemperature =>
            $"{Name} (16-30 in half-degree steps{(Required ? ", required" : ", optional")})",
        CommandParameterKind.Boolean =>
            $"{Name} (true or false{(Required ? ", required" : ", optional")})",
        CommandParameterKind.Text =>
            $"{Name} (text, at most {MaxLength} characters{(Required ? ", required" : ", optional")})",
        CommandParameterKind.TimeOfDay =>
            $"{Name} (HH:MM{(Required ? ", required" : ", optional")})",
        _ => $"{Name} (comma-separated weekdays{(Required ? ", required" : ", optional")})"
    };
}

/// <summary>
/// A read-only answer to "can this case run, and if not, why?". Identity is deliberately absent:
/// reasons never carry a VIN, account, token or credential value.
/// </summary>
public sealed record CommandCaseAvailability(
    CommandCase Case,
    string CommandName,
    string RequiredFeature,
    bool Enabled,
    bool CapabilityEnabled,
    bool GrantAvailable,
    CredentialGrant RequiredGrant,
    IReadOnlyList<CommandParameterSpec> Parameters,
    CommandRiskLevel Risk,
    bool RequiresConfirmation,
    string ConfirmationReason,
    TimeSpan Cooldown,
    TimeSpan CooldownRemaining,
    TimeSpan UndoRemaining,
    bool Blocked,
    CommandStatus? BlockingStatus,
    string Reason)
{
    public bool Available => !Blocked;
}

/// <summary>
/// What a shell needs to show a real consent dialog. The vehicle is identified by a masked
/// suffix only; the full VIN and the account never leave the authority.
/// </summary>
public sealed record CommandConfirmationRequest(
    CommandCase Case,
    string CommandName,
    string CliName,
    string VehicleDisplay,
    string VinSuffix,
    string RiskReason,
    bool RequiresOwner)
{
    // Shared wording for the shell dialog and the Windows Hello prompt. Localized templates are
    // passed in by the app; these defaults keep the composition testable without WinUI resources.
    public const string PromptTemplate = "Confirm {0} for {1}.";
    public const string VehicleSuffixTemplate = "vehicle ending in {0}";

    /// <summary>The named prompt for this command, with the VIN reduced to its suffix.</summary>
    public string PromptText => ComposePrompt(CommandName, DescribeVehicle(VinSuffix));

    public static string ComposePrompt(string action, string vehicle, string? template = null) =>
        string.Format(CultureInfo.CurrentUICulture, template ?? PromptTemplate, action, vehicle);

    public static string DescribeVehicle(string vin, string? template = null) =>
        string.Format(CultureInfo.CurrentUICulture, template ?? VehicleSuffixTemplate, SuffixOf(vin));

    public static string SuffixOf(string vin)
    {
        ArgumentNullException.ThrowIfNull(vin);
        var trimmed = vin.Trim().ToUpperInvariant();
        return trimmed.Length <= 4 ? trimmed : trimmed[^4..];
    }

    public static CommandConfirmationRequest Create(
        CommandRequest request, CommandRiskLevel risk, bool requiresOwner)
    {
        ArgumentNullException.ThrowIfNull(request.Scope);
        var suffix = SuffixOf(request.Scope.Vin);
        var riskReason = risk switch
        {
            CommandRiskLevel.SecuritySensitive =>
                "This unlocks, opens or sounds the car outside your view. Confirm before it is sent.",
            CommandRiskLevel.Destructive =>
                "This removes saved settings or starts a software install now and cannot be taken back. Confirm before it is sent.",
            _ => "This is a routine command. Confirm before the car receives it."
        };
        var cliName = CliCommandTable.Find(request.Case.ToString())?.Name
            ?? request.Case.ToString().ToLowerInvariant();
        return new CommandConfirmationRequest(
            request.Case, request.Case.ToString(), cliName,
            $"{request.Scope.Provider} vehicle ending {suffix}", suffix, riskReason, requiresOwner);
    }
}

/// <summary>Risk and timing policy derived from the command, never from the caller's flags.</summary>
public static class CommandRisk
{
    public static CommandRiskLevel LevelFor(CommandCase command) => command switch
    {
        CommandCase.Unlock or CommandCase.UnlockTrunk or CommandCase.OpenTailgate
            or CommandCase.OpenWindows or CommandCase.StartEngine
            or CommandCase.HonkHorn or CommandCase.HonkAndFlash => CommandRiskLevel.SecuritySensitive,
        CommandCase.InstallOtaNow or CommandCase.DeleteClimateTimer
            or CommandCase.DeleteChargeLocation => CommandRiskLevel.Destructive,
        _ => CommandRiskLevel.Routine
    };

    // Source RemoteCommand.risk: security-sensitive and destructive commands prompt; routine
    // commands do not. Honk and flash were deliberately promoted to security-sensitive.
    public static bool RequiresConfirmation(CommandCase command) =>
        LevelFor(command) != CommandRiskLevel.Routine;

    // Source CommandCooldown.interval: unlisted commands have no interval, never a refusal.
    public static TimeSpan CooldownFor(CommandCase command) => command switch
    {
        CommandCase.Lock or CommandCase.LockReducedGuard => TimeSpan.FromSeconds(30),
        CommandCase.OpenWindows or CommandCase.CloseWindows
            or CommandCase.StartEngine or CommandCase.StopEngine => TimeSpan.FromSeconds(60),
        CommandCase.StartClimate or CommandCase.StopClimate
            or CommandCase.StartPreCleaning or CommandCase.StopPreCleaning
            or CommandCase.StartChargingOverride or CommandCase.StopChargingOverride => TimeSpan.FromSeconds(120),
        _ => TimeSpan.Zero
    };
}

/// <summary>
/// The parameter table for all 33 cases. A case with no inputs has an explicit empty schema:
/// supplying an argument to it is a rejected, not silently ignored, request.
/// </summary>
public static class CommandParameters
{
    private static readonly IReadOnlyDictionary<string, string> Empty =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly HashSet<string> WeekdayNames =
        new(["mon", "tue", "wed", "thu", "fri", "sat", "sun"], StringComparer.Ordinal);

    private static readonly Dictionary<CommandCase, CommandParameterSpec[]> Schemas = BuildSchemas();

    static CommandParameters()
    {
        var missing = Enum.GetValues<CommandCase>()
            .Where(command => !Schemas.ContainsKey(command)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"Command parameter schemas are missing for: {string.Join(", ", missing)}.");
        }
    }

    public static int Count => Schemas.Count;

    public static IReadOnlyList<CommandParameterSpec> For(CommandCase command) =>
        Schemas.TryGetValue(command, out var specs) ? specs : Array.Empty<CommandParameterSpec>();

    /// <summary>Canonical values for the required inputs, used by previews and deterministic tests.</summary>
    public static IReadOnlyDictionary<string, string> DefaultsFor(CommandCase command)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var spec in For(command))
        {
            if (spec.Required && spec.Example is not null)
            {
                values[spec.Name] = spec.Example;
            }
        }

        return values;
    }

    /// <summary>
    /// Validates against the case's schema. The reason contains only parameter and command names,
    /// never a supplied value, so it is safe to render in a disabled control or a banner.
    /// </summary>
    public static bool Validate(CommandRequest request, out string reason) =>
        Validate(request.Case, request.Parameters, out reason);

    public static bool Validate(
        CommandCase command,
        IReadOnlyDictionary<string, string>? parameters,
        out string reason) =>
        Validate(For(command), command, parameters, out reason);

    /// <summary>
    /// The same schema with the vehicle's advertised charge ranges applied. A caller that knows
    /// the profile must use this overload so a lower target minimum or a current limit above 32 A
    /// is not refused by a range the car did not set.
    /// </summary>
    public static bool Validate(
        CommandRequest request, out string reason, VehicleChargeBounds bounds) =>
        Validate(request.Case, request.Parameters, out reason, bounds);

    public static bool Validate(
        CommandCase command,
        IReadOnlyDictionary<string, string>? parameters,
        out string reason,
        VehicleChargeBounds bounds) =>
        Validate(For(command, bounds), command, parameters, out reason);

    private static bool Validate(
        IReadOnlyList<CommandParameterSpec> specs,
        CommandCase command,
        IReadOnlyDictionary<string, string>? parameters,
        out string reason)
    {
        parameters ??= Empty;
        var known = new HashSet<string>(specs.Select(spec => spec.Name), StringComparer.Ordinal);
        foreach (var key in parameters.Keys)
        {
            if (!known.Contains(key))
            {
                reason = $"Unexpected parameter for {command}.";
                return false;
            }
        }

        foreach (var spec in specs)
        {
            if (!parameters.TryGetValue(spec.Name, out var raw))
            {
                if (spec.Required)
                {
                    reason = $"Missing required parameter: {spec.Description}.";
                    return false;
                }

                continue;
            }

            if (!Valid(spec, raw))
            {
                reason = $"Invalid value for {spec.Description}.";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>The schema with charging ranges resolved from the selected vehicle.</summary>
    public static IReadOnlyList<CommandParameterSpec> For(CommandCase command, VehicleChargeBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var specs = For(command);
        return command switch
        {
            CommandCase.SetChargeTarget => ReplaceRange(
                specs, "percent", bounds.TargetRange.Lower, bounds.TargetRange.Upper),
            CommandCase.SetAmpLimit => ReplaceRange(
                specs, "amps", bounds.AmperageRange.Lower, bounds.AmperageRange.Upper),
            // Saved places keep the provider's fixed 0–64 domain: 0 means "no limit here", and a
            // place may be edited while the car's own charging bound is narrower.
            _ => specs
        };
    }

    private static IReadOnlyList<CommandParameterSpec> ReplaceRange(
        IReadOnlyList<CommandParameterSpec> specs, string name, int minimum, int maximum) =>
        specs.Select(spec => string.Equals(spec.Name, name, StringComparison.Ordinal)
            ? spec with { Minimum = minimum, Maximum = maximum }
            : spec).ToArray();

    private static bool Valid(CommandParameterSpec spec, string raw) => spec.Kind switch
    {
        CommandParameterKind.Integer =>
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            && spec.Minimum is int minimum && value >= minimum
            && spec.Maximum is int maximum && value <= maximum,
        CommandParameterKind.ClimateTemperature => IsClimateTemperature(raw),
        CommandParameterKind.Boolean => raw is "true" or "false",
        CommandParameterKind.Text => !string.IsNullOrWhiteSpace(raw) && raw.Length <= spec.MaxLength,
        CommandParameterKind.TimeOfDay => IsTimeOfDay(raw),
        CommandParameterKind.Weekdays => IsWeekdays(raw, spec.MaxLength ?? 64),
        _ => false
    };

    public static bool IsClimateTemperature(string raw) =>
        decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
        && value is >= 16 and <= 30 && value * 2 == decimal.Truncate(value * 2);

    private static bool IsTimeOfDay(string raw)
    {
        var parts = raw.Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
            && hour is >= 0 and <= 23 && minute is >= 0 and <= 59;
    }

    private static bool IsWeekdays(string raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > maxLength)
        {
            return false;
        }

        var days = raw.Split(',');
        return days.Length > 0 && days.All(day => WeekdayNames.Contains(day.Trim().ToLowerInvariant()));
    }

    private static Dictionary<CommandCase, CommandParameterSpec[]> BuildSchemas()
    {
        CommandParameterSpec Text(string name, bool required = true) =>
            new(name, CommandParameterKind.Text, required, MaxLength: 64, Example: "loc-1");
        CommandParameterSpec Integer(string name, int min, int max, string example, bool required = true) =>
            new(name, CommandParameterKind.Integer, required, min, max, Example: example);
        CommandParameterSpec Switch(string name, bool required = true) =>
            new(name, CommandParameterKind.Boolean, required, Example: "true");

        // The providers agree on these shapes: a global charging timer is daily start/stop with
        // no weekday mask, while a climate timer is a ready time plus an optional weekday mask and
        // has no stop time. Advertising a field the sender refuses is a schema bug, not a hint.
        CommandParameterSpec[] DailyTimer() =>
        [
            Integer("hour", 0, 23, "7"),
            Integer("minute", 0, 59, "30"),
            Switch("active", required: false),
            new("start", CommandParameterKind.TimeOfDay, false, Example: "07:30"),
            new("stop", CommandParameterKind.TimeOfDay, false, Example: "17:00")
        ];
        CommandParameterSpec[] ClimateTimer() =>
        [
            Integer("hour", 0, 23, "7"),
            Integer("minute", 0, 59, "30"),
            Switch("active", required: false),
            new("start", CommandParameterKind.TimeOfDay, false, Example: "07:30"),
            new("weekdays", CommandParameterKind.Weekdays, false, MaxLength: 64, Example: "mon,tue")
        ];

        return new Dictionary<CommandCase, CommandParameterSpec[]>
        {
            [CommandCase.StartClimate] = [
                new("temperature", CommandParameterKind.ClimateTemperature, false, Example: "22"),
                Integer("frontLeftSeat", 0, 3, "0", required: false),
                Integer("frontRightSeat", 0, 3, "0", required: false),
                Integer("rearLeftSeat", 0, 3, "0", required: false),
                Integer("rearRightSeat", 0, 3, "0", required: false),
                Integer("steeringWheel", 0, 3, "0", required: false)],
            [CommandCase.StopClimate] = [],
            [CommandCase.StartPreCleaning] = [],
            [CommandCase.StopPreCleaning] = [],
            [CommandCase.Lock] = [],
            [CommandCase.LockReducedGuard] = [],
            [CommandCase.Unlock] = [],
            [CommandCase.UnlockTrunk] = [],
            [CommandCase.OpenTailgate] = [],
            [CommandCase.CloseTailgate] = [],
            [CommandCase.OpenWindows] = [],
            [CommandCase.CloseWindows] = [],
            [CommandCase.FlashLights] = [],
            [CommandCase.HonkAndFlash] = [],
            [CommandCase.HonkHorn] = [],
            [CommandCase.SetChargeTarget] = [Integer("percent", 0, 100, "50")],
            [CommandCase.SetAmpLimit] = [Integer("amps", 6, 64, "16")],
            [CommandCase.StartChargingOverride] = [],
            [CommandCase.StopChargingOverride] = [],
            [CommandCase.SetGlobalChargeTimer] = DailyTimer(),
            [CommandCase.SetClimateTimer] =
                [.. ClimateTimer(), Text("id", required: false), Integer("index", 0, 31, "0", required: false)],
            [CommandCase.DeleteClimateTimer] = [Text("id")],
            [CommandCase.ScheduleOta] = [Integer("minutes", 2, 10_080, "120")],
            [CommandCase.InstallOtaNow] = [],
            [CommandCase.CancelOta] = [],
            [CommandCase.CreateChargeLocationAtCar] =
            [
                new("alias", CommandParameterKind.Text, true, MaxLength: 64, Example: "Home"),
                // 0 is a real value for a saved place: it means the location has no current
                // limit of its own. The provider omits the field rather than clamping it to 6.
                Integer("amps", 0, 64, "16", required: false),
                Integer("soc", 0, 100, "40", required: false),
                Switch("optimisedCharging", required: false)
            ],
            [CommandCase.UpdateChargeLocationAlias] = [Text("id"), new("alias", CommandParameterKind.Text, true, MaxLength: 64, Example: "Work")],
            [CommandCase.UpdateChargeLocationAmpLimit] = [Text("id"), Integer("amps", 0, 64, "16")],
            [CommandCase.UpdateChargeLocationMinimumSoc] = [Text("id"), Integer("percent", 0, 100, "40")],
            [CommandCase.SetChargeLocationOptimisedCharging] = [Text("id"), Switch("enabled")],
            [CommandCase.DeleteChargeLocation] = [Text("id")],
            [CommandCase.StartEngine] = [Integer("minutes", 1, 15, "15")],
            [CommandCase.StopEngine] = []
        };
    }
}

/// <summary>
/// Charging limits resolved from the vehicle's command profile. The source app treats an
/// advertised zero as unknown and falls back independently for each side; otherwise the car's
/// own range is used, including a target minimum below 40 and a current limit above 32 A.
/// </summary>
public sealed record VehicleChargeBounds(
    IntegerRange TargetRange,
    IntegerRange AmperageRange,
    int? DailyTarget = null)
{
    public const int FallbackTargetMinimum = 40;
    public const int FallbackAmperageMinimum = 6;
    public const int FallbackAmperageMaximum = 32;
    public const int MaximumAmperage = 64;

    /// <summary>
    /// The conservative range used only when no advertised bounds source exists for the car.
    /// Basis: the source app's <c>VehicleChargeBounds</c> encodes the same fallback ranges
    /// (target 40…100, amperage 6…32) for a car whose profile advertises nothing. In this
    /// codebase Polestar is the only provider with an advertised source — its command profile
    /// (<c>TargetMinimum</c>/<c>CurrentMinimum</c>/<c>CurrentMaximum</c>/<c>DailyTarget</c>,
    /// read by <c>PolestarCommandClient</c>); Volvo discovery advertises command names only
    /// and carries no charge-range fields, so a Volvo car with no stored bounds genuinely
    /// resolves here. The hard ceiling stays <see cref="MaximumAmperage"/> either way.
    /// </summary>
    public static VehicleChargeBounds Fallback { get; } = new(
        new IntegerRange(FallbackTargetMinimum, 100),
        new IntegerRange(FallbackAmperageMinimum, FallbackAmperageMaximum));

    /// <summary>
    /// True when these bounds carry no advertised information at all — exactly the fallback.
    /// A profile that genuinely advertises 40 % / 6–32 A with no daily target is
    /// indistinguishable from this; treating it as "no information" only means an earlier
    /// advertised entry is kept, and the provider still refuses anything the car rejects.
    /// </summary>
    public bool IsFallback => this == Fallback;

    public static VehicleChargeBounds From(
        int? targetMinimum, int? currentMinimum, int? currentMaximum, int? dailyTarget = null)
    {
        var targetLow = targetMinimum is > 0
            ? Math.Clamp(targetMinimum.Value, 1, 100)
            : FallbackTargetMinimum;
        var targetRange = new IntegerRange(targetLow, 100);

        var ampLow = currentMinimum is > 0
            ? Math.Clamp(currentMinimum.Value, 1, MaximumAmperage)
            : FallbackAmperageMinimum;
        var ampHigh = currentMaximum is > 0
            ? Math.Clamp(currentMaximum.Value, 1, MaximumAmperage)
            : FallbackAmperageMaximum;
        if (ampHigh < ampLow)
        {
            ampHigh = ampLow;
        }

        var daily = dailyTarget is { } value
            && value >= targetRange.Lower && value <= targetRange.Upper
                ? value
                : (int?)null;
        return new VehicleChargeBounds(targetRange, new IntegerRange(ampLow, ampHigh), daily);
    }

    public bool AllowsTarget(int percent) =>
        percent >= TargetRange.Lower && percent <= TargetRange.Upper;

    public bool AllowsAmperage(int amps) =>
        amps >= AmperageRange.Lower && amps <= AmperageRange.Upper;

    /// <summary>Round target presets plus the car's daily target, matching the source card.</summary>
    public IReadOnlyList<int> TargetPresets(int step = 10)
    {
        if (step <= 0)
        {
            return [TargetRange.Lower, TargetRange.Upper];
        }

        var values = new List<int> { TargetRange.Lower };
        var value = ((TargetRange.Lower + step - 1) / step) * step;
        while (value < TargetRange.Upper)
        {
            if (value > TargetRange.Lower)
            {
                values.Add(value);
            }

            value += step;
        }

        if (values[^1] != TargetRange.Upper)
        {
            values.Add(TargetRange.Upper);
        }

        if (DailyTarget is { } daily && !values.Contains(daily))
        {
            values.Add(daily);
        }

        return values.Order().ToArray();
    }

    /// <summary>The source card's whole-amp presets, kept only where this vehicle admits them.</summary>
    public IReadOnlyList<int> AmperagePresets(IReadOnlyList<int>? candidates = null)
    {
        var wanted = candidates ?? [6, 8, 10, 13, 16, 20, 24, 32];
        return wanted.Where(AllowsAmperage).Distinct().Order().ToArray();
    }
}

/// <summary>
/// The plain command each quick control offers, including when the car has not reported its
/// state. Destructive or ambiguous directions stay explicit: only a command the car advertises
/// is offered, and the authority, opt-in, grant and confirmation gates still decide delivery.
/// </summary>
public static class QuickCommandPolicy
{
    /// <summary>An unknown lock state offers Lock, the non-destructive state command.</summary>
    public static CommandCase Locks(bool? locked) =>
        locked == true ? CommandCase.Unlock : CommandCase.Lock;

    public static CommandCase Climate(bool? active) =>
        active == true ? CommandCase.StopClimate : CommandCase.StartClimate;

    public static CommandCase AirCleaning(bool? active) =>
        active == true ? CommandCase.StopPreCleaning : CommandCase.StartPreCleaning;

    /// <summary>An unreadable lid offers the normal open command, not an invented state.</summary>
    public static CommandCase Tailgate(DomainOpeningState state, bool supportsOpenTailgate) =>
        state is DomainOpeningState.Open or DomainOpeningState.Ajar
            ? CommandCase.CloseTailgate
            : supportsOpenTailgate ? CommandCase.OpenTailgate : CommandCase.UnlockTrunk;

    /// <summary>Close is the safe default when no window has reported closed.</summary>
    public static CommandCase Windows(IReadOnlyCollection<DomainOpeningState> states) =>
        states.Count > 0 && states.All(state => state == DomainOpeningState.Closed)
            ? CommandCase.OpenWindows
            : CommandCase.CloseWindows;

    public static CommandCase? ChargingOverride(
        bool overrideActive, DomainChargerConnection connection, DomainChargingState charging)
    {
        if (overrideActive)
        {
            return CommandCase.StopChargingOverride;
        }

        if (connection is DomainChargerConnection.Disconnected or DomainChargerConnection.Fault)
        {
            return null;
        }

        return charging is DomainChargingState.Charging or DomainChargingState.SmartCharging
            or DomainChargingState.Discharging or DomainChargingState.Complete or DomainChargingState.Fault
                ? null
                : CommandCase.StartChargingOverride;
    }
}

/// <summary>
/// Builds StartClimate parameters from the saved preferences. A provider that does not accept a
/// field gets no field at all: Volvo's public climate command has no arguments, and a Polestar
/// profile that reported no temperature, front-seat, rear-seat or wheel support omits that key.
/// </summary>
public static class ClimateCommandParameters
{
    public const string Temperature = "temperature";
    public const string FrontLeftSeat = "frontLeftSeat";
    public const string FrontRightSeat = "frontRightSeat";
    public const string RearLeftSeat = "rearLeftSeat";
    public const string RearRightSeat = "rearRightSeat";
    public const string SteeringWheel = "steeringWheel";

    public static IReadOnlyDictionary<string, string> Build(
        bool supportsTemperature,
        bool supportsFrontSeats,
        bool supportsRearSeats,
        bool supportsSteeringWheel,
        double temperatureCelsius,
        int? frontLeftSeat = null,
        int? frontRightSeat = null,
        int? rearLeftSeat = null,
        int? rearRightSeat = null,
        int? steeringWheel = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (supportsTemperature && double.IsFinite(temperatureCelsius) && temperatureCelsius > 0)
        {
            var normalized = Math.Round(
                Math.Clamp(temperatureCelsius, 16d, 30d) * 2, MidpointRounding.AwayFromZero) / 2;
            var text = normalized.ToString("0.#", CultureInfo.InvariantCulture);
            if (CommandParameters.IsClimateTemperature(text))
            {
                values[Temperature] = text;
            }
        }

        void Seat(string name, int? level, bool supported)
        {
            if (supported && level is >= 0 and <= 3)
            {
                values[name] = level.Value.ToString(CultureInfo.InvariantCulture);
            }
        }

        Seat(FrontLeftSeat, frontLeftSeat, supportsFrontSeats);
        Seat(FrontRightSeat, frontRightSeat, supportsFrontSeats);
        Seat(RearLeftSeat, rearLeftSeat, supportsRearSeats);
        Seat(RearRightSeat, rearRightSeat, supportsRearSeats);
        Seat(SteeringWheel, steeringWheel, supportsSteeringWheel);
        return values;
    }
}

/// <summary>
/// The single command authority shared by UI, automation and CLI entry points. Every write is
/// denied by default. A per-vehicle/per-command-family slot is claimed atomically and held across
/// confirmation and transport, so two entry points cannot dispatch the same command twice.
/// </summary>
public sealed class CommandAuthority
{
    /// <summary>The opt-in key used by the shell, CLI, automation and this authority's undo path.</summary>
    public const string RemoteCommandsFeature = "remoteCommands";

    /// <summary>The owner has two minutes to answer a confirmation before the command is refused.</summary>
    public static readonly TimeSpan DefaultConfirmationTimeout = TimeSpan.FromSeconds(120);

    private readonly object gate = new();
    private readonly Dictionary<string, bool> optIns = new(StringComparer.Ordinal);
    private readonly HashSet<(string Provider, string Account, string Vin, string Capability)> capabilities = [];
    private readonly Dictionary<(string Provider, string Account, string Vin, CommandCase Family), DateTimeOffset> cooldowns = [];
    private readonly HashSet<(string Provider, string Account, string Vin, CommandCase Family)> activeFamilies = [];
    private readonly Dictionary<(string Provider, string Account, string Vin), VehicleChargeBounds> chargeBounds = [];
    private readonly Dictionary<(string Provider, string Account, string Vin), long> chargeBoundsSequences = [];
    private long chargeBoundsSequence;
    private readonly HashSet<string> delivered = new(StringComparer.Ordinal);
    private readonly HashSet<string> observed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> deliveredAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CommandRequest> undoTargets = new();
    private readonly Dictionary<(string Provider, string Account, string Vin, CommandCase Family), DateTimeOffset> unknownHolds = [];
    private readonly Func<DateTimeOffset> now;
    private readonly TimeSpan timeout;
    private readonly TimeSpan confirmationTimeout;
    private readonly CommandReceiptStore? receiptStore;
    private readonly Action<Exception>? report;
    private string provider = string.Empty;
    private string account = string.Empty;
    private string vin = string.Empty;

    public CommandAuthority(
        Func<DateTimeOffset>? now = null, TimeSpan? timeout = null, TimeSpan? confirmationTimeout = null,
        CommandReceiptStore? receiptStore = null, Action<Exception>? report = null)
    {
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.timeout = timeout ?? TimeSpan.FromSeconds(30);
        this.confirmationTimeout = confirmationTimeout ?? DefaultConfirmationTimeout;
        this.receiptStore = receiptStore;
        this.report = report;
    }

    /// <summary>The selected vehicle, without exposing any credential. Null before selection.</summary>
    public TripHistoryScope? SelectedScope
    {
        get
        {
            lock (gate)
            {
                return provider.Length == 0 ? null : new TripHistoryScope(provider, account, vin);
            }
        }
    }

    public void Select(string provider, string account, string vin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        lock (gate)
        {
            var normalizedVin = vin.Trim().ToUpperInvariant();
            if (receiptStore is not null
                && (this.provider != provider || this.account != account || this.vin != normalizedVin))
            {
                var scope = new TripHistoryScope(provider, account, normalizedVin);
                foreach (var receipt in receiptStore.ReadPending(scope).Where(record => record.OutcomeUncertain))
                {
                    var key = (scope.Provider, scope.AccountId, scope.Vin, receipt.Command);
                    if (receipt.ConfirmationDeadline > unknownHolds.GetValueOrDefault(key))
                    {
                        unknownHolds[key] = receipt.ConfirmationDeadline;
                    }
                }
            }

            this.provider = provider;
            this.account = account;
            this.vin = normalizedVin;
        }
    }

    public void ClearSelection()
    {
        lock (gate) provider = account = vin = string.Empty;
    }

    public void SetOptIn(string feature, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        lock (gate)
        {
            optIns[feature] = enabled;
        }
    }

    public void SetCapability(TripHistoryScope scope, string capability, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        var key = (scope.Provider, scope.AccountId, scope.Vin, capability);
        lock (gate)
        {
            if (enabled)
            {
                capabilities.Add(key);
            }
            else
            {
                capabilities.Remove(key);
            }
        }
    }

    // ---------------------------------------------------------------- activation
    // These are the shell-facing entry points for preference and capability changes. They are
    // additive: SetOptIn/SetCapability keep their existing meaning and validation.

    /// <summary>True when the named opt-in is on. Defaults to the shell's remote-controls key.</summary>
    public bool IsOptedIn(string feature = RemoteCommandsFeature)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        lock (gate)
        {
            return optIns.GetValueOrDefault(feature);
        }
    }

    /// <summary>Applies several preference switches at once, or changes nothing if any key is invalid.</summary>
    public void ApplyOptIns(IReadOnlyDictionary<string, bool> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Any(item => string.IsNullOrWhiteSpace(item.Key)))
        {
            throw new ArgumentException("An opt-in key is blank.", nameof(values));
        }

        lock (gate)
        {
            foreach (var (feature, enabled) in values)
            {
                optIns[feature] = enabled;
            }
        }
    }

    /// <summary>
    /// Replaces (or augments) the capability set reported for one vehicle. Capability keys are
    /// command case names, the same keys the automation context and the CLI already use.
    /// </summary>
    public void SetCapabilities(TripHistoryScope scope, IEnumerable<string> capabilityNames, bool replace = true)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(capabilityNames);
        var names = capabilityNames.Select(name =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(capabilityNames));
            return name;
        }).ToArray();

        lock (gate)
        {
            if (replace)
            {
                capabilities.RemoveWhere(item => item.Provider == scope.Provider
                    && item.Account == scope.AccountId && item.Vin == scope.Vin);
            }

            foreach (var name in names)
            {
                capabilities.Add((scope.Provider, scope.AccountId, scope.Vin, name));
            }
        }
    }

    /// <summary>
    /// One call for a shell that just learned both the remote-control consent and the vehicle's
    /// capabilities. Both changes are applied under one lock, so a UI refresh never observes a
    /// half-updated authority.
    /// </summary>
    public void ApplyActivation(
        TripHistoryScope scope, bool optedIn, IEnumerable<string> capabilityNames, bool replaceCapabilities = true)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(capabilityNames);
        var names = capabilityNames.Select(name =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(capabilityNames));
            return name;
        }).ToArray();
        lock (gate)
        {
            optIns[RemoteCommandsFeature] = optedIn;
            if (replaceCapabilities)
            {
                capabilities.RemoveWhere(item => item.Provider == scope.Provider
                    && item.Account == scope.AccountId && item.Vin == scope.Vin);
            }

            foreach (var name in names)
            {
                capabilities.Add((scope.Provider, scope.AccountId, scope.Vin, name));
            }
        }
    }

    /// <summary>
    /// Records the charging range the selected vehicle advertised. The caller that owns command
    /// discovery supplies it, so a target minimum below 40 and a current limit above 32 A pass
    /// validation exactly where the Now and Plan controls offer them.
    /// </summary>
    public void SetChargeBounds(TripHistoryScope scope, VehicleChargeBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(bounds);
        lock (gate)
        {
            var key = (scope.Provider, scope.AccountId, scope.Vin);
            // A no-information write (the pure fallback, supplied whenever the current
            // projection has no profile) must not erase bounds a profile already advertised
            // for this car. Advertised bounds always replace; the fallback only ever fills
            // a vehicle that has none.
            if (bounds.IsFallback
                && chargeBounds.TryGetValue(key, out var existing) && !existing.IsFallback)
            {
                return;
            }

            chargeBounds[key] = bounds;
            chargeBoundsSequences[key] = ++chargeBoundsSequence;
        }
    }

    /// <summary>
    /// The range in force for one vehicle. Advertised bounds win over the fallback wherever
    /// they were recorded for the same car; the conservative fallback applies only when no
    /// bounds source has ever advertised a range for it.
    /// </summary>
    public VehicleChargeBounds ChargeBoundsFor(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            return ResolveChargeBoundsLocked(scope.Provider, scope.AccountId, scope.Vin);
        }
    }

    private VehicleChargeBounds ChargeBoundsLocked(string provider, string account, string vin) =>
        ResolveChargeBoundsLocked(provider, account, vin);

    // Exact scope first. Bounds are a property of the car, not of the sign-in account that
    // happened to fetch them, so an exact miss falls back to any entry recorded for the same
    // VIN — preferring the same provider, and the most recently stored entry among matches.
    // "Most recently stored" is the gate-incremented sequence stamped in SetChargeBounds:
    // Dictionary enumeration order does not move an entry when it is updated in place, so
    // enumeration order alone would resurrect the older entry. Only a VIN no bounds source
    // has ever advertised for resolves to the conservative fallback.
    private VehicleChargeBounds ResolveChargeBoundsLocked(string provider, string account, string vin)
    {
        chargeBounds.TryGetValue((provider, account, vin), out var exact);
        if (exact is { IsFallback: false })
        {
            return exact;
        }

        VehicleChargeBounds? sameProvider = null;
        var sameProviderSequence = long.MinValue;
        VehicleChargeBounds? mostRecent = null;
        var mostRecentSequence = long.MinValue;
        foreach (var (key, bounds) in chargeBounds)
        {
            if (!string.Equals(key.Vin, vin, StringComparison.OrdinalIgnoreCase) || bounds.IsFallback)
            {
                continue;
            }

            var sequence = chargeBoundsSequences.GetValueOrDefault(key);
            if (sequence > mostRecentSequence)
            {
                mostRecent = bounds;
                mostRecentSequence = sequence;
            }

            if (string.Equals(key.Provider, provider, StringComparison.OrdinalIgnoreCase)
                && sequence > sameProviderSequence)
            {
                sameProvider = bounds;
                sameProviderSequence = sequence;
            }
        }

        // An exact fallback entry never shadows advertised bounds recorded for the same car
        // under another account; it stands only when nothing advertised exists.
        return sameProvider ?? mostRecent ?? exact ?? VehicleChargeBounds.Fallback;
    }

    /// <summary>The selected vehicle's range; the fallback when no car is selected.</summary>
    private VehicleChargeBounds ChargeBoundsLocked() =>
        provider.Length == 0 ? VehicleChargeBounds.Fallback : ChargeBoundsLocked(provider, account, vin);

    // ---------------------------------------------------------------- queries
    // Read-only. Nothing here claims a family slot, starts a timer or performs owner verification.

    public CommandCaseAvailability Describe(CommandCase command)
    {
        lock (gate)
        {
            return DescribeLocked(command);
        }
    }

    /// <summary>One availability record for every case, in catalog order.</summary>
    public IReadOnlyList<CommandCaseAvailability> DescribeAll()
    {
        lock (gate)
        {
            return Enum.GetValues<CommandCase>().Select(DescribeLocked).ToArray();
        }
    }

    /// <summary>
    /// The same query for a concrete request, including its parameters and scope. Used by a
    /// control that is about to build a request and wants the exact reason it would be refused.
    /// </summary>
    public CommandCaseAvailability Describe(CommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Scope);
        var stamp = now();
        lock (gate)
        {
            var availability = DescribeLocked(request.Case);
            var reason = BlockReason(request, stamp, checkParameters: true, out var status, out var retryAfter);
            return availability with
            {
                Enabled = optIns.GetValueOrDefault(request.Feature),
                CapabilityEnabled = capabilities.Contains((request.Scope.Provider, request.Scope.AccountId,
                    request.Scope.Vin, request.Capability)),
                RequiredFeature = request.Feature,
                Parameters = CommandParameters.For(request.Case, ChargeBoundsFor(request.Scope)),
                CooldownRemaining = retryAfter ?? availability.CooldownRemaining,
                Blocked = reason is not null,
                BlockingStatus = reason is null ? null : status,
                Reason = reason ?? string.Empty
            };
        }
    }

    /// <summary>
    /// Pure confirmation prompt for a case, available before dispatch so a shell can show the
    /// dialog text in its own flow. It never asks the owner and never sends anything.
    /// </summary>
    public CommandConfirmationRequest ConfirmationFor(CommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Scope);
        var risk = CommandRisk.LevelFor(request.Case);
        var needsOwner = CommandRisk.RequiresConfirmation(request.Case) || request.RequiresConfirmation;
        return CommandConfirmationRequest.Create(request, risk, needsOwner);
    }

    /// <summary>Whether an undo is still offered for a delivered receipt at the current time.</summary>
    public bool CanUndo(string receiptId) => UndoRemaining(receiptId) > TimeSpan.Zero;

    /// <summary>Time left in the half-open undo window; zero when there is no such offer.</summary>
    public TimeSpan UndoRemaining(string receiptId)
    {
        ArgumentNullException.ThrowIfNull(receiptId);
        lock (gate)
        {
            if (!undoTargets.ContainsKey(receiptId)
                || !deliveredAt.TryGetValue(receiptId, out var sentAt))
            {
                return TimeSpan.Zero;
            }

            var left = CommandReceiptStore.UndoWindow - (now() - sentAt);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>Time left in the five-minute observation window; zero for unknown receipts.</summary>
    public TimeSpan ReceiptRemaining(string receiptId)
    {
        ArgumentNullException.ThrowIfNull(receiptId);
        lock (gate)
        {
            if (!deliveredAt.TryGetValue(receiptId, out var sentAt))
            {
                return TimeSpan.Zero;
            }

            var left = CommandReceiptStore.ReceiptWindow - (now() - sentAt);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    private CommandCaseAvailability DescribeLocked(CommandCase command)
    {
        var capability = ProviderCommandCatalog.Binding(command)?.Capability ?? command.ToString();
        var risk = CommandRisk.LevelFor(command);
        var cooldown = CommandRisk.CooldownFor(command);
        var enabled = optIns.GetValueOrDefault(RemoteCommandsFeature);
        var selected = provider.Length != 0;
        var capabilityEnabled = selected && capabilities.Contains((provider, account, vin, capability));
        var stamp = now();
        var key = selected ? (provider, account, vin, command) : (string.Empty, string.Empty, string.Empty, command);
        var remaining = RemainingCooldown(key, cooldown, stamp);
        var undo = TimeSpan.Zero;
        var blocked = false;
        CommandStatus? status = null;
        var reason = string.Empty;

        if (!enabled)
        {
            blocked = true;
            status = CommandStatus.DeniedOptIn;
            reason = "Remote controls are switched off. Turn them on in Settings.";
        }
        else if (!selected)
        {
            blocked = true;
            status = CommandStatus.DeniedScope;
            reason = "No car is selected for remote commands.";
        }
        else if (!capabilityEnabled)
        {
            blocked = true;
            status = CommandStatus.DeniedCapability;
            reason = $"This car does not support {command}.";
        }
        else if (cooldown > TimeSpan.Zero && remaining > TimeSpan.Zero)
        {
            blocked = true;
            status = CommandStatus.DeniedCooldown;
            reason = $"Wait {remaining.TotalSeconds:0} seconds before sending {command} again.";
        }
        else
        {
            var hold = HoldRemaining(key, stamp);
            if (hold > TimeSpan.Zero)
            {
                blocked = true;
                status = CommandStatus.DeniedCooldown;
                reason = $"The last {command} has an unconfirmed outcome. Wait {hold.TotalSeconds:0} seconds before trying again.";
                remaining = hold;
            }
            else if (activeFamilies.Contains(key))
            {
                blocked = true;
                status = CommandStatus.DeniedCooldown;
                reason = $"{command} is already in progress.";
            }
        }

        foreach (var receipt in undoTargets.Keys)
        {
            if (undoTargets[receipt].Case == command)
            {
                undo = UndoRemaining(receipt);
                break;
            }
        }

        return new CommandCaseAvailability(
            command, command.ToString(), RemoteCommandsFeature, enabled, capabilityEnabled,
            GrantAvailable: true, CredentialGrant.Write, CommandParameters.For(command, ChargeBoundsLocked()), risk,
            CommandRisk.RequiresConfirmation(command), ConfirmationReasonFor(risk),
            cooldown, remaining, undo, blocked, status, reason);
    }

    private static string ConfirmationReasonFor(CommandRiskLevel risk) => risk switch
    {
        CommandRiskLevel.SecuritySensitive => "Unlocks, opens or sounds the car outside your view.",
        CommandRiskLevel.Destructive => "Removes saved settings or installs software now.",
        _ => "Routine command; no owner prompt is required by its risk."
    };

    private TimeSpan RemainingCooldown(
        (string Provider, string Account, string Vin, CommandCase Family) key,
        TimeSpan cooldown, DateTimeOffset stamp) =>
        cooldown > TimeSpan.Zero && cooldowns.TryGetValue(key, out var last)
            ? cooldown - (stamp - last)
            : TimeSpan.Zero;

    private TimeSpan HoldRemaining(
        (string Provider, string Account, string Vin, CommandCase Family) key, DateTimeOffset stamp) =>
        unknownHolds.TryGetValue(key, out var holdUntil) && stamp < holdUntil
            ? holdUntil - stamp
            : TimeSpan.Zero;

    /// <summary>
    /// The gates in dispatch order. The query reuses this method, so a reason can never disagree
    /// with the status an execution would return.
    /// </summary>
    private string? BlockReason(
        CommandRequest request, DateTimeOffset stamp, bool checkParameters,
        out CommandStatus status, out TimeSpan? retryAfter, bool ownsFamily = false)
    {
        status = default;
        retryAfter = null;

        if (!optIns.GetValueOrDefault(request.Feature))
        {
            status = CommandStatus.DeniedOptIn;
            return "Remote controls are switched off. Turn them on in Settings.";
        }

        if (!capabilities.Contains((request.Scope.Provider, request.Scope.AccountId,
                request.Scope.Vin, request.Capability)))
        {
            status = CommandStatus.DeniedCapability;
            return $"This car does not support {request.Case}.";
        }

        if (request.Scope.Provider != provider || request.Scope.AccountId != account
            || request.Scope.Vin != vin)
        {
            status = CommandStatus.DeniedScope;
            return "The command targets a different car than the one selected.";
        }

        if (checkParameters && !CommandParameters.Validate(
                request.Case, request.Parameters, out var parameterReason, ChargeBoundsFor(request.Scope)))
        {
            status = CommandStatus.DeniedParameters;
            return parameterReason;
        }

        var key = FamilyKey(request);
        var cooldown = CommandRisk.CooldownFor(request.Case);
        var remaining = RemainingCooldown(key, cooldown, stamp);
        if (remaining > TimeSpan.Zero)
        {
            status = CommandStatus.DeniedCooldown;
            retryAfter = remaining;
            return $"Wait {remaining.TotalSeconds:0} seconds before sending {request.Case} again.";
        }

        var hold = HoldRemaining(key, stamp);
        if (hold > TimeSpan.Zero)
        {
            status = CommandStatus.DeniedCooldown;
            retryAfter = hold;
            return $"The last {request.Case} has an unconfirmed outcome. Wait {hold.TotalSeconds:0} seconds before trying again.";
        }

        if (!ownsFamily && activeFamilies.Contains(key))
        {
            status = CommandStatus.DeniedCooldown;
            return $"{request.Case} is already in progress.";
        }

        return null;
    }

    // ---------------------------------------------------------------- execution

    /// <summary>
    /// Compatibility entry point for callers that already own an <see cref="IOwnerVerifier"/>.
    /// The authority never prompts itself: it asks the supplied callback, which is the shell's
    /// owner challenge. New callers should use the confirmation-callback overload below.
    /// </summary>
    public async Task<CommandResult> ExecuteAsync(
        CommandRequest request, IOwnerVerifier verifier, ICommandTransport transport,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(transport);
        // Read before a family slot is claimed, so a throwing preference read leaves none held.
        var needsOwner = CommandRisk.RequiresConfirmation(request.Case) || request.RequiresConfirmation
            || verifier.RequiredForEveryCommand;
        return await ExecuteCoreAsync(request, (_, token) => verifier.VerifyAsync(request, token), transport,
            needsOwner, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes a command after asking <paramref name="confirmation"/> to show the real consent
    /// dialog. The authority supplies the case, masked vehicle identity and risk reason; it does
    /// not perform owner verification, hold a window or know any credential value.
    /// </summary>
    public async Task<CommandResult> ExecuteAsync(
        CommandRequest request,
        Func<CommandConfirmationRequest, CancellationToken, Task<bool>> confirmation,
        ICommandTransport transport,
        Func<bool>? requireConfirmationForEveryCommand = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        var needsOwner = CommandRisk.RequiresConfirmation(request.Case) || request.RequiresConfirmation
            || (requireConfirmationForEveryCommand?.Invoke() ?? false);
        return await ExecuteCoreAsync(request, confirmation, transport, needsOwner,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<CommandResult> ExecuteCoreAsync(
        CommandRequest request,
        Func<CommandConfirmationRequest, CancellationToken, Task<bool>> confirmationCallback,
        ICommandTransport transport,
        bool needsOwner,
        CancellationToken cancellationToken)
    {
        var stamp = now();
        string receipt;
        var familyKey = FamilyKey(request);
        lock (gate)
        {
            var reason = BlockReason(request, stamp, checkParameters: true, out var status, out var retryAfter);
            if (reason is not null)
            {
                return new CommandResult(status, string.Empty, stamp, retryAfter);
            }

            // Claim the slot atomically: a second entry point cannot pass this gate while the
            // first is waiting for owner confirmation or transport.
            if (!activeFamilies.Add(familyKey))
            {
                return new CommandResult(CommandStatus.DeniedCooldown, string.Empty, stamp);
            }

            receipt = Guid.NewGuid().ToString("N");
        }

        if (needsOwner)
        {
            bool confirmed;
            using var confirmation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            confirmation.CancelAfter(confirmationTimeout);
            try
            {
                confirmed = await confirmationCallback(ConfirmationFor(request), confirmation.Token)
                    .WaitAsync(confirmation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Finish(familyKey, CommandStatus.Cancelled, stamp);
            }
            catch (OperationCanceledException)
            {
                return Finish(familyKey, CommandStatus.TimedOut, stamp);
            }
            catch
            {
                return Finish(familyKey, CommandStatus.DeniedConfirmation, stamp);
            }

            // Re-check the account, VIN and deadline after any consent wait. A late yes cannot
            // become delivery once the confirmation window has closed.
            lock (gate)
            {
                if (confirmation.IsCancellationRequested)
                {
                    return Finish(familyKey, cancellationToken.IsCancellationRequested
                        ? CommandStatus.Cancelled : CommandStatus.TimedOut, stamp);
                }

                if (!confirmed || request.Scope.Provider != provider || request.Scope.AccountId != account
                    || request.Scope.Vin != vin)
                {
                    return Finish(familyKey, CommandStatus.DeniedConfirmation, stamp);
                }
            }
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        DateTimeOffset dispatchedAt;
        lock (gate)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Finish(familyKey, CommandStatus.Cancelled, stamp);
            }

            dispatchedAt = now();
            if (BlockReason(request, dispatchedAt, checkParameters: true, out var status,
                    out var retryAfter, ownsFamily: true) is not null)
            {
                activeFamilies.Remove(familyKey);
                return new CommandResult(status, string.Empty, dispatchedAt, retryAfter);
            }
        }

        cancellation.CancelAfter(timeout);
        try
        {
            var deliveredNow = await transport.SendAsync(request, receipt, cancellation.Token).ConfigureAwait(false);
            if (!deliveredNow)
            {
                return Finish(familyKey, CommandStatus.TransportFailed, dispatchedAt);
            }

            lock (gate)
            {
                activeFamilies.Remove(familyKey);
                delivered.Add(receipt);
                deliveredAt[receipt] = dispatchedAt;
                var cooldown = CommandRisk.CooldownFor(request.Case);
                if (cooldown > TimeSpan.Zero)
                {
                    cooldowns[familyKey] = dispatchedAt;
                }

                if (Reversal(request, out var inverse))
                {
                    undoTargets[receipt] = inverse;
                }
            }

            return new CommandResult(CommandStatus.Delivered, receipt, dispatchedAt,
                Stage: transport.Stage);
        }
        catch (OperationCanceledException)
        {
            return Unknown(request, familyKey, receipt, dispatchedAt);
        }
        catch
        {
            return Finish(familyKey, CommandStatus.TransportFailed, dispatchedAt);
        }
    }

    /// <summary>
    /// A fresh, post-dispatch observation may move a delivered receipt to Observed exactly once.
    /// An in-flight or failed command can never be observed.
    /// </summary>
    public CommandStatus ConfirmObserved(
        string receiptId, DateTimeOffset? observedAt = null, bool fresh = true)
    {
        ArgumentNullException.ThrowIfNull(receiptId);
        lock (gate)
        {
            if (observed.Contains(receiptId))
            {
                return CommandStatus.Observed;
            }

            if (!fresh || !delivered.Contains(receiptId)
                || (observedAt.HasValue && deliveredAt.TryGetValue(receiptId, out var sent)
                    && observedAt.Value < sent))
            {
                return CommandStatus.TransportFailed;
            }

            delivered.Remove(receiptId);
            observed.Add(receiptId);
            return CommandStatus.Observed;
        }
    }

    /// <summary>A reversal is a new, independently authorized command pinned to the original vehicle.</summary>
    public async Task<CommandResult> UndoAsync(
        string receiptId, IOwnerVerifier verifier, ICommandTransport transport,
        CancellationToken cancellationToken = default)
    {
        CommandRequest target;
        lock (gate)
        {
            if (!undoTargets.TryGetValue(receiptId, out target))
            {
                return new CommandResult(CommandStatus.DeniedParameters, string.Empty, now());
            }

            // Half-open window: undo is offered at delivery and closed at exactly thirty seconds.
            var at = now();
            if (!deliveredAt.TryGetValue(receiptId, out var sentAt) || at - sentAt >= CommandReceiptStore.UndoWindow)
            {
                undoTargets.Remove(receiptId);
                return new CommandResult(CommandStatus.UndoExpired, string.Empty, at);
            }
        }

        var result = await ExecuteAsync(target, verifier, transport, cancellationToken).ConfigureAwait(false);
        if (result.Status == CommandStatus.Delivered)
        {
            lock (gate)
            {
                // The reversal consumes the original receipt: no undo-of-undo replay.
                undoTargets.Remove(receiptId);
            }
        }

        return result;
    }

    private static (string Provider, string Account, string Vin, CommandCase Family) FamilyKey(
        CommandRequest request) =>
        (request.Scope.Provider, request.Scope.AccountId, request.Scope.Vin, request.Case);

    private CommandResult Finish(
        (string Provider, string Account, string Vin, CommandCase Family) familyKey,
        CommandStatus status, DateTimeOffset stamp)
    {
        lock (gate)
        {
            activeFamilies.Remove(familyKey);
        }

        return new CommandResult(status, string.Empty, stamp);
    }

    /// <summary>
    /// Ends a send whose outcome is unknown. The receipt stays in the delivered ledger so a fresh
    /// observation can still confirm it, but it is never offered as an undo target and the family
    /// stays held for the receipt window.
    /// </summary>
    private CommandResult Unknown(
        CommandRequest request,
        (string Provider, string Account, string Vin, CommandCase Family) familyKey,
        string receipt, DateTimeOffset stamp)
    {
        lock (gate)
        {
            activeFamilies.Remove(familyKey);
            delivered.Add(receipt);
            deliveredAt[receipt] = stamp;
            unknownHolds[familyKey] = stamp + CommandReceiptStore.ReceiptWindow;
        }

        var result = new CommandResult(CommandStatus.UnknownOutcome, receipt, stamp);
        if (receiptStore is not null)
        {
            try
            {
                new CommandReceiptLifecycle(receiptStore, now).File(request.Scope, result, request.Case,
                    CommandObservation.RequestedValue(request.Case, request.Parameters));
            }
            catch (Exception error) when (error is SqliteException or IOException)
            {
                // The in-memory hold and uncertainty still apply if local storage is unavailable.
                try
                {
                    report?.Invoke(error);
                }
                catch (Exception)
                {
                }
            }
        }

        return result;
    }

    private static bool Reversal(CommandRequest request, out CommandRequest inverse)
    {
        CommandCase? reverse = request.Case switch
        {
            CommandCase.Lock => CommandCase.Unlock,
            CommandCase.Unlock => CommandCase.Lock,
            CommandCase.OpenWindows => CommandCase.CloseWindows,
            CommandCase.CloseWindows => CommandCase.OpenWindows,
            CommandCase.OpenTailgate => CommandCase.CloseTailgate,
            CommandCase.CloseTailgate => CommandCase.OpenTailgate,
            CommandCase.StartPreCleaning => CommandCase.StopPreCleaning,
            CommandCase.StopPreCleaning => CommandCase.StartPreCleaning,
            CommandCase.StartClimate => CommandCase.StopClimate,
            CommandCase.StopClimate => CommandCase.StartClimate,
            _ => null
        };

        // A charge-target change is reversible only when the caller captured the target the car
        // held before dispatch. Without it the previous state is unknown, so no undo is offered.
        if (request.Case == CommandCase.SetChargeTarget)
        {
            if (request.PreviousChargeTarget is not { } previous
                || !request.Parameters.TryGetValue("percent", out var raw)
                || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var next)
                || previous == next)
            {
                inverse = default;
                return false;
            }

            inverse = request with
            {
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["percent"] = previous.ToString(CultureInfo.InvariantCulture)
                },
                PreviousChargeTarget = null
            };
            return true;
        }

        if (reverse is not { } command)
        {
            inverse = default;
            return false;
        }

        inverse = request with
        {
            Case = command,
            Parameters = CommandParameters.DefaultsFor(command),
            PreviousChargeTarget = null
        };
        return true;
    }
}
