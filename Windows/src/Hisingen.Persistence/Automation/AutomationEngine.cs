using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Preferences;

namespace Hisingen.Persistence.Automation;

/// <summary>What makes an automation rule due. Pure data; nothing here reaches the network.</summary>
public abstract record AutomationTrigger;

/// <summary>A wall-clock time on chosen weekdays. An empty weekday set means every day.</summary>
public sealed record ScheduleTrigger(int Hour, int Minute, IReadOnlySet<DayOfWeek> Weekdays) : AutomationTrigger
{
    public static ScheduleTrigger Create(int hour, int minute, IEnumerable<DayOfWeek>? weekdays = null)
    {
        var days = weekdays is null
            ? new HashSet<DayOfWeek>()
            : new HashSet<DayOfWeek>(weekdays.Where(day => day is >= DayOfWeek.Sunday and <= DayOfWeek.Saturday));
        return new ScheduleTrigger(Math.Clamp(hour, 0, 23), Math.Clamp(minute, 0, 59), days);
    }

    public bool FiresEveryDay => Weekdays.Count == 0;
}

public enum GeofenceEvent
{
    Entry,
    Exit
}

/// <summary>A radius around a saved point, reacting to a crossing rather than to presence.</summary>
public sealed record GeofenceTrigger(
    double Latitude, double Longitude, double RadiusMeters, GeofenceEvent Event) : AutomationTrigger
{
    public static GeofenceTrigger Create(double latitude, double longitude, double radiusMeters, GeofenceEvent geofenceEvent) =>
        new(latitude, longitude, Math.Max(0, radiusMeters), geofenceEvent);

    public bool Contains(VehiclePosition position) =>
        Geo.DistanceMeters(Latitude, Longitude, position.Latitude, position.Longitude) <= RadiusMeters;
}

/// <summary>A calendar event whose lead time has passed while the event is still in the future.</summary>
public sealed record CalendarEventTrigger(int LeadMinutes) : AutomationTrigger
{
    public static CalendarEventTrigger Create(int leadMinutes) => new(Math.Max(1, leadMinutes));
}

/// <summary>Which price the level is compared against: the billed retail figure or the provider's all-in one.</summary>
public enum PriceBasis
{
    Retail,
    AllIn
}

public sealed record PriceThresholdTrigger(double ThresholdSekPerKwh, PriceBasis Basis) : AutomationTrigger;

/// <summary>
/// What a saved rule actually does. The four trigger shapes stay ordinary triggers; calendar
/// preconditioning, planner auto-start, broadcast and recurring reports are first-class kinds so
/// the authoring UI can persist their own lead time, confirmation and opt-in fields.
/// </summary>
public enum AutomationRuleKind
{
    Trigger,
    CalendarPreconditioning,
    PlannerAutoStart,
    Broadcast,
    RecurringReport
}

/// <summary>The reporting period a recurring report banner covers.</summary>
public enum ReportCadence
{
    Weekly,
    Monthly
}

/// <summary>
/// Provider, account and VIN a rule or dispatch is bound to. An empty target means "the vehicle
/// that is active when it fires", which is how schedules and calendar rules follow the garage.
/// </summary>
public readonly record struct AutomationTarget(string Provider, string AccountId, string Vin)
{
    public static AutomationTarget Empty => new(string.Empty, string.Empty, string.Empty);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Provider)
        && string.IsNullOrWhiteSpace(AccountId) && string.IsNullOrWhiteSpace(Vin);

    public bool IsValid => IsEmpty || (!string.IsNullOrWhiteSpace(Provider)
        && !string.IsNullOrWhiteSpace(AccountId) && !string.IsNullOrWhiteSpace(Vin));

    public static AutomationTarget Create(string? provider, string? accountId, string? vin) =>
        new(provider?.Trim() ?? string.Empty, accountId?.Trim() ?? string.Empty,
            vin?.Trim().ToUpperInvariant() ?? string.Empty);
}

/// <summary>A reported vehicle position, carrying the time it was observed for stale rejection.</summary>
public readonly record struct VehiclePosition(double Latitude, double Longitude, DateTimeOffset ObservedAt);

/// <summary>A candidate calendar occurrence. All-day and already started events are never due.</summary>
public readonly record struct CalendarEvent(
    string Id, DateTimeOffset Start, bool IsAllDay, DateTimeOffset? ObservedAt = null,
    string CalendarId = "");

/// <summary>One settled market slot. The series is already resolved to the contract's resolution.</summary>
public readonly record struct PriceSlot(DateTimeOffset Start, DateTimeOffset End, double SekPerKwh);

public enum PriceAlertWindow
{
    Current,
    NextHour
}

public readonly record struct PriceCrossing(
    PriceAlertWindow Window, DateTimeOffset SlotStart, DateTimeOffset SlotEnd, double Price);

public enum PriceAlertDecisionKind
{
    Alert,
    ThresholdNotSet,
    NoSeries,
    BelowThreshold,
    AlreadyAnnounced,
    QuietPeriod
}

public readonly record struct PriceAlertDecision(
    PriceAlertDecisionKind Kind,
    PriceCrossing? Crossing = null,
    DateTimeOffset? Since = null,
    DateTimeOffset? Until = null);

/// <summary>
/// Port of <c>PriceThresholdAlert</c>. A crossing is read from the series itself, so a relaunch
/// inside an expensive hour does not announce it again. A window that is not fully covered by
/// slots yields no threshold comparison rather than guessing a missing price.
/// </summary>
public static class PriceAlertPolicy
{
    public static readonly TimeSpan DefaultQuietPeriod = TimeSpan.FromHours(1);

    // The source tolerates a second of rounding when checking full coverage and slot identity.
    private const double ToleranceSeconds = 1;

    public static PriceAlertDecision Evaluate(
        IReadOnlyList<PriceSlot> slots,
        ElectricityRatePolicy policy,
        PriceBasis basis,
        DateTimeOffset now,
        double threshold,
        TimeSpan? quietPeriod = null,
        DateTimeOffset? lastAlertAt = null,
        DateTimeOffset? lastAlertedSlotStart = null)
    {
        if (!double.IsFinite(threshold) || threshold <= 0)
        {
            return new PriceAlertDecision(PriceAlertDecisionKind.ThresholdNotSet);
        }

        var quiet = quietPeriod ?? DefaultQuietPeriod;
        var settled = new List<PriceSlot>(slots.Count);
        foreach (var slot in slots)
        {
            if (!double.IsFinite(slot.SekPerKwh) || slot.End <= slot.Start)
            {
                continue;
            }

            var price = basis == PriceBasis.AllIn ? slot.SekPerKwh : policy.RetailPrice(slot.SekPerKwh);
            if (double.IsFinite(price))
            {
                settled.Add(new PriceSlot(slot.Start, slot.End, price));
            }
        }

        settled.Sort((left, right) =>
            left.Start != right.Start ? left.Start.CompareTo(right.Start) : left.End.CompareTo(right.End));

        PriceSlot? current = null;
        foreach (var slot in settled)
        {
            if (slot.Start <= now && slot.End > now && (current is null || slot.Start > current.Value.Start))
            {
                current = slot;
            }
        }

        if (current is null)
        {
            return new PriceAlertDecision(PriceAlertDecisionKind.NoSeries);
        }

        var hourStart = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerHour, now.Offset);
        var hourEnd = hourStart.AddHours(1);
        var previousHour = new Interval(hourStart.AddHours(-1), hourStart);
        var currentHour = new Interval(hourStart, now < hourEnd ? now : hourEnd);
        var nextHour = new Interval(hourEnd, hourEnd.AddHours(1));

        if (current.Value.SekPerKwh >= threshold
            && Average(settled, previousHour) is { } previousAverage && previousAverage < threshold)
        {
            return Decide(
                new PriceCrossing(PriceAlertWindow.Current, hourStart, hourEnd, current.Value.SekPerKwh),
                now, quiet, lastAlertAt, lastAlertedSlotStart);
        }

        if (Average(settled, nextHour) is { } nextAverage && nextAverage >= threshold
            && Average(settled, currentHour) is { } currentAverage && currentAverage < threshold)
        {
            return Decide(
                new PriceCrossing(PriceAlertWindow.NextHour, hourEnd, hourEnd.AddHours(1), nextAverage),
                now, quiet, lastAlertAt, lastAlertedSlotStart);
        }

        return new PriceAlertDecision(PriceAlertDecisionKind.BelowThreshold);
    }

    private static PriceAlertDecision Decide(
        PriceCrossing crossing, DateTimeOffset now, TimeSpan quiet,
        DateTimeOffset? lastAlertAt, DateTimeOffset? lastAlertedSlotStart)
    {
        if (lastAlertedSlotStart is { } slot
            && Math.Abs((slot - crossing.SlotStart).TotalSeconds) < ToleranceSeconds)
        {
            return new PriceAlertDecision(PriceAlertDecisionKind.AlreadyAnnounced, crossing);
        }

        if (lastAlertAt is { } last && quiet > TimeSpan.Zero && now >= last && now - last < quiet)
        {
            return new PriceAlertDecision(PriceAlertDecisionKind.QuietPeriod, crossing, last, last + quiet);
        }

        return new PriceAlertDecision(PriceAlertDecisionKind.Alert, crossing);
    }

    /// <summary>Time-weighted price over a whole window, or null when any part is uncovered.</summary>
    private static double? Average(IReadOnlyList<PriceSlot> slots, Interval window)
    {
        var duration = (window.End - window.Start).TotalSeconds;
        if (duration <= 0)
        {
            return null;
        }

        var covered = 0.0;
        var cost = 0.0;
        foreach (var slot in slots)
        {
            var overlap = (Min(window.End, slot.End) - Max(window.Start, slot.Start)).TotalSeconds;
            if (overlap <= 0)
            {
                continue;
            }

            covered += overlap;
            cost += overlap * slot.SekPerKwh;
        }

        return Math.Abs(covered - duration) <= ToleranceSeconds ? cost / covered : null;
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;

    private readonly record struct Interval(DateTimeOffset Start, DateTimeOffset End);
}

/// <summary>
/// Resolution of author-supplied command payloads against the authority's public schema. The
/// schema is the single source of allowed keys, ranges and required inputs; canonical defaults
/// fill safe required inputs, while identifiers the reader must choose are never invented.
/// </summary>
public readonly record struct AutomationParameterResolution(
    IReadOnlyDictionary<string, string> Values,
    string Reason)
{
    public bool IsValid => Reason.Length == 0;
}

public static class AutomationParameters
{
    public static IReadOnlyDictionary<string, string> Empty { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static bool IsAllowedKey(CommandCase command, string key) =>
        CommandParameters.For(command).Any(spec => string.Equals(spec.Name, key, StringComparison.Ordinal));

    /// <summary>True when the payload can be sent: known keys, valid values and all inputs present.</summary>
    public static bool IsValid(CommandCase command, IReadOnlyDictionary<string, string>? parameters) =>
        Resolve(command, parameters).IsValid;

    /// <summary>
    /// Merges canonical defaults with the authored payload. A required text input (a saved location
    /// id or alias) is reader-supplied: no default is fabricated for it, so a rule missing one is
    /// refused with the authority's own "Missing required parameter" reason instead of being sent
    /// to the wrong target.
    /// </summary>
    public static AutomationParameterResolution Resolve(
        CommandCase command, IReadOnlyDictionary<string, string>? authored)
    {
        var specs = CommandParameters.For(command);
        var byName = specs.ToDictionary(spec => spec.Name, StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in CommandParameters.DefaultsFor(command))
        {
            // Text inputs identify something in the reader's garage and a timer's hour/minute is
            // the moment the reader chose: an example is not a safe substitute for either. Other
            // numeric and switch examples are canonical presets (charge target, amps, runtime).
            if (byName.TryGetValue(name, out var spec) && spec.Required
                && spec.Kind != CommandParameterKind.Text && name is not ("hour" or "minute"))
            {
                values[name] = value;
            }
        }

        if (authored is not null)
        {
            foreach (var (key, value) in authored)
            {
                if (!byName.TryGetValue(key, out var spec))
                {
                    return new AutomationParameterResolution(values, $"Unexpected parameter for {command}.");
                }

                if (value is null || !IsValueValid(spec, value))
                {
                    return new AutomationParameterResolution(values, $"Invalid value for {spec.Description}.");
                }

                values[key] = value;
            }
        }

        foreach (var spec in specs)
        {
            if (spec.Required && !values.ContainsKey(spec.Name))
            {
                return new AutomationParameterResolution(values, $"Missing required parameter: {spec.Description}.");
            }
        }

        return new AutomationParameterResolution(values, string.Empty);
    }

    private static bool IsValueValid(CommandParameterSpec spec, string raw) => spec.Kind switch
    {
        CommandParameterKind.Integer =>
            int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var number)
            && spec.Minimum is int minimum && spec.Maximum is int maximum
            && number >= minimum && number <= maximum,
        CommandParameterKind.ClimateTemperature => CommandParameters.IsClimateTemperature(raw),
        CommandParameterKind.Boolean => raw is "true" or "false",
        CommandParameterKind.Text => !string.IsNullOrWhiteSpace(raw)
            && spec.MaxLength is int maximum && raw.Length <= maximum,
        CommandParameterKind.TimeOfDay => IsTimeOfDay(raw),
        CommandParameterKind.Weekdays => IsWeekdays(raw, spec.MaxLength ?? 64),
        _ => false
    };

    private static bool IsTimeOfDay(string raw)
    {
        var parts = raw.Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], out var hour) && int.TryParse(parts[1], out var minute)
            && hour is >= 0 and <= 23 && minute is >= 0 and <= 59;
    }

    private static bool IsWeekdays(string raw, int maxLength) =>
        !string.IsNullOrWhiteSpace(raw) && raw.Length <= maxLength
        && raw.Split(',').All(day => day.Trim().ToLowerInvariant() is "mon" or "tue" or "wed" or "thu"
            or "fri" or "sat" or "sun");
}

/// <summary>Validation shared by the authoring API and the strict store reader.</summary>
public static class AutomationRuleValidator
{
    public static bool IsValid(AutomationRule rule) => TryValidate(rule, out _);

    public static bool TryValidate(AutomationRule rule, out string reason)
    {
        ArgumentNullException.ThrowIfNull(rule);

        string localReason = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(rule.Id) || rule.Id.Length > 128)
            {
                return Fail("id");
            }

            if (!Enum.IsDefined(rule.Kind) || !Enum.IsDefined(rule.Command) || !Enum.IsDefined(rule.ReportCadence))
            {
                return Fail("kind or command");
            }

            if (!rule.Target.IsValid)
            {
                return Fail("target");
            }

            if (!AutomationParameters.IsValid(rule.Command, rule.Parameters))
            {
                return Fail("command payload");
            }

            // No unattended path can answer an owner-verification sheet, so a rule that demands one
            // can never be authored. Routines ask for confirmation through the UI instead.
            if (rule.RequiresConfirmation || CommandRisk.RequiresConfirmation(rule.Command))
            {
                return Fail("interactive confirmation required");
            }

            if (rule.Kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport)
            {
                if (!rule.FleetOptIn || !HasVehicleOptIn(rule))
                {
                    return Fail("fleet opt-in");
                }
            }
            else if (!TriggerIsValid(rule.Trigger))
            {
                return Fail("trigger");
            }

            switch (rule.Kind)
            {
                case AutomationRuleKind.CalendarPreconditioning:
                    if (rule.Trigger is not CalendarEventTrigger || rule.LeadMinutes is < 1 or > 1440)
                    {
                        return Fail("calendar preconditioning lead time");
                    }

                    break;
                case AutomationRuleKind.PlannerAutoStart:
                    if (rule.Trigger is not (ScheduleTrigger or PriceThresholdTrigger) || !rule.ConfirmedByOwner)
                    {
                        return Fail("planner auto-start confirmation");
                    }

                    break;
                case AutomationRuleKind.Broadcast:
                    if (!rule.ConfirmedByOwner)
                    {
                        return Fail("broadcast confirmation");
                    }

                    break;
                case AutomationRuleKind.RecurringReport:
                    if (!rule.ConfirmedByOwner)
                    {
                        return Fail("report confirmation");
                    }

                    break;
            }

            return true;

            bool Fail(string message)
            {
                localReason = message;
                return false;
            }
        }
        finally
        {
            reason = localReason;
        }
    }

    /// <summary>Every fleet rule names at least one vehicle that explicitly opted in.</summary>
    public static bool HasVehicleOptIn(AutomationRule rule)
    {
        foreach (var (_, allowed) in rule.VehicleOptIns)
        {
            if (allowed)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TriggerIsValid(AutomationTrigger trigger) => trigger switch
    {
        ScheduleTrigger schedule => schedule.Hour is >= 0 and <= 23 && schedule.Minute is >= 0 and <= 59
            && schedule.Weekdays.All(day => Enum.IsDefined(day)),
        GeofenceTrigger geofence => double.IsFinite(geofence.Latitude) && geofence.Latitude is >= -90 and <= 90
            && double.IsFinite(geofence.Longitude) && geofence.Longitude is >= -180 and <= 180
            && double.IsFinite(geofence.RadiusMeters) && geofence.RadiusMeters >= 0
            && Enum.IsDefined(geofence.Event),
        CalendarEventTrigger calendar => calendar.LeadMinutes >= 1,
        PriceThresholdTrigger price => double.IsFinite(price.ThresholdSekPerKwh)
            && price.ThresholdSekPerKwh > 0 && Enum.IsDefined(price.Basis),
        _ => false
    };
}

/// <summary>One saved unattended action and the day it last went out.</summary>
public sealed record AutomationRule
{
    private static readonly IReadOnlyDictionary<string, bool> NoVehicleOptIns =
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    public string Id { get; init; } = string.Empty;
    public AutomationRuleKind Kind { get; init; } = AutomationRuleKind.Trigger;
    public AutomationTarget Target { get; init; } = AutomationTarget.Empty;
    public AutomationTrigger Trigger { get; init; } = new ScheduleTrigger(0, 0, new HashSet<DayOfWeek>());
    public CommandCase Command { get; init; }
    public IReadOnlyDictionary<string, string> Parameters { get; init; } = AutomationParameters.Empty;

    /// <summary>Minutes before the target moment. Used by calendar preconditioning and the planner.</summary>
    public int LeadMinutes { get; init; }

    /// <summary>True when firing would need an interactive prompt; unattended rules refuse these.</summary>
    public bool RequiresConfirmation { get; init; }

    /// <summary>The one-time consent recorded when the rule was authored.</summary>
    public bool ConfirmedByOwner { get; init; }

    /// <summary>Calendar identifiers a preconditioning rule watches; empty means all selected ones.</summary>
    public IReadOnlyList<string> CalendarIds { get; init; } = [];

    public ReportCadence ReportCadence { get; init; } = ReportCadence.Weekly;

    /// <summary>Explicit "send to every vehicle" / "post a recurring report" opt-in.</summary>
    public bool FleetOptIn { get; init; }

    /// <summary>Per-VIN gate; a vehicle with no true entry is never contacted.</summary>
    public IReadOnlyDictionary<string, bool> VehicleOptIns { get; init; } = NoVehicleOptIns;

    public bool Enabled { get; set; } = true;
    public DateOnly? LastFiredDay { get; set; }

    /// <summary>Whether a named vehicle has an explicit true opt-in for a fleet rule.</summary>
    public bool AllowsVehicle(string vin)
    {
        if (Kind is not (AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport) || !FleetOptIn)
        {
            return false;
        }

        foreach (var (key, allowed) in VehicleOptIns)
        {
            if (string.Equals(key, vin, StringComparison.OrdinalIgnoreCase))
            {
                return allowed;
            }
        }

        return false;
    }
}

/// <summary>
/// A command handed to the sink, the only side effect of evaluation. <c>OccurrenceKey</c>
/// identifies the occurrence independently of the evaluation instant, so a relaunch that
/// re-evaluates the same occurrence claims the same key. Empty means the caller did not supply one
/// and the host derives it from the dispatch. Target and Parameters are appended so existing
/// positional callers keep compiling; a dispatch without a target uses the host's selected vehicle.
/// </summary>
public readonly record struct AutomationDispatch(
    string RuleId,
    CommandCase Command,
    DateTimeOffset At,
    string Reason,
    string OccurrenceKey = "",
    AutomationTarget Target = default,
    IReadOnlyDictionary<string, string>? Parameters = null,
    DateOnly? OccurrenceDay = null);

/// <summary>Receives dispatches. Production supplies a coordinator; tests supply a recorder.</summary>
public interface IAutomationSink
{
    void Dispatch(AutomationDispatch dispatch);
}

/// <summary>A dispatch sink that discards everything, for callers that only read the result.</summary>
public sealed class NoOpSink : IAutomationSink
{
    public void Dispatch(AutomationDispatch dispatch)
    {
    }
}

/// <summary>
/// The shell-supplied session snapshot. Production must build this from the selected vehicle's
/// live capabilities and the credential grants the command authority already holds. Both a
/// capability and a write grant are required per vehicle; either one missing denies the command.
/// </summary>
public sealed record AutomationCapabilitySnapshot
{
    /// <summary>The master unattended-automation opt-in.</summary>
    public bool Authorized { get; init; }

    public bool OwnerVerificationRequiredForEveryCommand { get; init; }

    public AutomationTarget ActiveTarget { get; init; } = AutomationTarget.Empty;

    /// <summary>Command-name capability keys, as used by <see cref="CommandAuthority.SetCapability"/>.</summary>
    public IReadOnlySet<string> Capabilities { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Commands for which a write grant is present.</summary>
    public IReadOnlySet<CommandCase> GrantedCommands { get; init; } = new HashSet<CommandCase>();

    /// <summary>Per-VIN overrides, keyed by VIN (case-insensitive lookup).</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> PerVehicleCapabilities { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, IReadOnlySet<CommandCase>> PerVehicleGrants { get; init; } =
        new Dictionary<string, IReadOnlySet<CommandCase>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the shell last observed these capabilities; default means no snapshot at all.</summary>
    public DateTimeOffset ObservedAt { get; init; }

    /// <summary>The resolved reader clock used to evaluate schedule and report occurrences.</summary>
    public ResolvedHomeTimeZone? HomeTimeZone { get; init; }

    public bool IsPresent => ObservedAt != default;

    /// <summary>True only with a live snapshot, the opt-in, a capability and a write grant.</summary>
    public bool Allows(AutomationTarget target, CommandCase command) =>
        DenialFor(target, command) == AutomationAccessDenial.None;

    /// <summary>
    /// Why a target cannot receive a command. The active car may use the snapshot-wide sets; any
    /// other car must have its own proven capability and grant entries, so a fleet broadcast can
    /// never borrow the selected car's capability for a different VIN.
    /// </summary>
    public AutomationAccessDenial DenialFor(AutomationTarget target, CommandCase command)
    {
        if (!IsPresent)
        {
            return AutomationAccessDenial.NoSnapshot;
        }

        if (!Authorized)
        {
            return AutomationAccessDenial.NotAuthorized;
        }

        var selected = target.IsEmpty ? ActiveTarget : target;
        if (!selected.IsValid || selected.IsEmpty)
        {
            return AutomationAccessDenial.InvalidTarget;
        }

        var vin = selected.Vin.ToUpperInvariant();
        var isActive = selected.Equals(ActiveTarget);
        var hasOwnCapabilities = PerVehicleCapabilities.TryGetValue(vin, out var ownCapabilities);
        var hasOwnGrants = PerVehicleGrants.TryGetValue(vin, out var ownGrants);
        if (!isActive)
        {
            if (!hasOwnCapabilities || ownCapabilities is not { Count: > 0 })
            {
                return AutomationAccessDenial.MissingCapabilities;
            }

            if (!ownCapabilities.Contains(command.ToString()))
            {
                return AutomationAccessDenial.MissingCommandCapability;
            }

            if (!hasOwnGrants || ownGrants is not { Count: > 0 })
            {
                return AutomationAccessDenial.MissingGrant;
            }

            if (!ownGrants.Contains(command))
            {
                return AutomationAccessDenial.MissingCommandGrant;
            }

            return AutomationAccessDenial.None;
        }

        var capabilities = hasOwnCapabilities && ownCapabilities is not null
            ? ownCapabilities
            : Capabilities;
        var grants = hasOwnGrants && ownGrants is not null
            ? ownGrants
            : GrantedCommands;
        if (!capabilities.Contains(command.ToString()))
        {
            return AutomationAccessDenial.MissingCommandCapability;
        }

        return grants.Contains(command)
            ? AutomationAccessDenial.None
            : AutomationAccessDenial.MissingCommandGrant;
    }
}

/// <summary>Why one target/command pair is not admitted by a capability snapshot.</summary>
public enum AutomationAccessDenial
{
    None,
    NoSnapshot,
    NotAuthorized,
    InvalidTarget,
    /// <summary>A non-selected car has no proven per-vehicle capability entry.</summary>
    MissingCapabilities,
    MissingCommandCapability,
    /// <summary>A non-selected car has no proven per-vehicle grant entry.</summary>
    MissingGrant,
    MissingCommandGrant
}

/// <summary>
/// Bounded dedupe set used for fired calendar occurrences and report periods. A caller may inject
/// its own <see cref="ISet{T}"/> and own its lifetime; the default self-trims so a long-running
/// shell cannot accumulate keys without limit.
/// </summary>
public sealed class BoundedFiredSet : HashSet<string>, ISet<string>
{
    private const int Limit = 4096;
    private readonly Queue<string> insertionOrder = new();

    public BoundedFiredSet() : base(StringComparer.Ordinal)
    {
    }

    public new bool Add(string item)
    {
        if (!base.Add(item))
        {
            return false;
        }

        insertionOrder.Enqueue(item);
        while (insertionOrder.Count > Limit && insertionOrder.Dequeue() is { } oldest)
        {
            base.Remove(oldest);
        }

        return true;
    }

    bool ISet<string>.Add(string item) => Add(item);
}

/// <summary>
/// Everything the evaluation needs, injected so no rule ever performs I/O. Capabilities use the
/// same command-name keys as <see cref="CommandAuthority.SetCapability"/>. A record so callers can
/// attach shell observations with a <c>with</c> expression without losing any injected state.
/// </summary>
public sealed record AutomationContext
{
    public TimeZoneInfo? HomeTimeZone { get; init; }

    /// <summary>The explicit opt-in for unattended dispatch. False denies every rule.</summary>
    public bool Authorized { get; init; }

    /// <summary>
    /// True when the owner asked for verification on every command. An unattended run cannot
    /// answer that prompt, so rules without recorded consent are denied while it is set.
    /// </summary>
    public bool OwnerVerificationRequiredForEveryCommand { get; init; }

    public IReadOnlySet<string> Capabilities { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Explicit write-grant set, empty by default so a legacy context never grants by accident.
    /// Production should inject <see cref="Session"/> instead.
    /// </summary>
    public IReadOnlySet<CommandCase>? GrantedCommands { get; init; } = new HashSet<CommandCase>();

    /// <summary>The shell snapshot. When present, it is authoritative over the legacy fields.</summary>
    public AutomationCapabilitySnapshot? Session { get; init; }

    public IAutomationSink? Sink { get; init; }

    public VehiclePosition? VehiclePosition { get; init; }

    public TimeSpan StaleWindow { get; init; } = TimeSpan.FromMinutes(15);

    public TimeSpan ScheduleCatchUp { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Per-rule geofence baseline. Absence means the position was never observed.</summary>
    public IDictionary<string, bool> GeofenceState { get; init; } = new Dictionary<string, bool>(StringComparer.Ordinal);

    public IReadOnlyList<CalendarEvent> CalendarEvents { get; init; } = [];

    public ISet<string> FiredCalendarOccurrences { get; init; } = new BoundedFiredSet();

    public IReadOnlyList<PriceSlot> PriceSlots { get; init; } = [];

    public ElectricityRatePolicy RatePolicy { get; init; } = DefaultRatePolicy();

    public PriceBasis PriceAlertBasis { get; init; } = PriceBasis.Retail;

    public TimeSpan PriceQuietPeriod { get; init; } = PriceAlertPolicy.DefaultQuietPeriod;

    public DateTimeOffset? LastPriceAlertAt { get; init; }

    public DateTimeOffset? LastPriceAlertedSlotStart { get; init; }

    /// <summary>Period keys already reported, shared across recurring-report rules.</summary>
    public ISet<string> FiredReportPeriods { get; init; } = new BoundedFiredSet();

    /// <summary>VAT follows the stored preference rather than a hard-coded assumption.</summary>
    public static ElectricityRatePolicy DefaultRatePolicy() =>
        new(ElectricityRateMode.Automatic, 0, 0, PreferenceKeys.ElectricityIncludesVat.Default);

    /// <summary>Builds a context from a shell snapshot. An absent snapshot still denies every rule.</summary>
    public static AutomationContext ForSession(AutomationCapabilitySnapshot session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new AutomationContext
        {
            Authorized = session.Authorized,
            OwnerVerificationRequiredForEveryCommand = session.OwnerVerificationRequiredForEveryCommand,
            Capabilities = session.Capabilities,
            GrantedCommands = session.GrantedCommands,
            Session = session,
            HomeTimeZone = session.HomeTimeZone?.Zone
        };
    }

    /// <summary>Attaches calendar observations fetched by the shell; no I/O happens here.</summary>
    public AutomationContext WithCalendarEvents(IReadOnlyList<CalendarEvent> events) =>
        this with { CalendarEvents = events ?? [] };
}

/// <summary>Stable reason why a rule can or cannot run, for the editor and the run-now path.</summary>
public enum AutomationRuleBlock
{
    None,
    RuleDisabled,
    InvalidRule,
    NotAuthorized,
    NoSelectedVehicle,
    TargetNotSelected,
    MissingCapability,
    MissingGrant,
    InteractiveCommand,
    OwnerConfirmationRequired,
    FleetOptInMissing,
    NoOptedInVehicle
}

/// <summary>One readiness answer. <see cref="Detail"/> carries the validator or access reason.</summary>
public readonly record struct AutomationRuleReadiness(
    bool CanRun, AutomationRuleBlock Block, string Detail = "");

/// <summary>
/// Pure scheduler for saved automations. A rule produces at most one dispatch per day, only after
/// an explicit authorization flag, a capability check and the command's routine-risk gate pass.
/// </summary>
public static class AutomationEngine
{
    /// <summary>
    /// The non-trigger gates shared by evaluation, the editor's disabled reason and run-now. A
    /// missing capability and a missing grant stay distinct so the reader can fix the right one.
    /// </summary>
    public static AutomationRuleReadiness Readiness(AutomationRule rule, AutomationContext context)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(context);
        if (!rule.Enabled)
        {
            return new(false, AutomationRuleBlock.RuleDisabled);
        }

        if (!AutomationRuleValidator.TryValidate(rule, out var invalidReason))
        {
            return new(false, AutomationRuleBlock.InvalidRule, invalidReason);
        }

        if (!context.Authorized)
        {
            return new(false, AutomationRuleBlock.NotAuthorized);
        }

        var fleet = rule.Kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport;
        if (fleet)
        {
            if (!rule.FleetOptIn || !AutomationRuleValidator.HasVehicleOptIn(rule))
            {
                return new(false, AutomationRuleBlock.FleetOptInMissing);
            }

            // A report reads the selected car's history. A broadcast may target another car, but
            // only through its per-vehicle capability entry; the broadcast path reports each skip.
            if (rule.Kind == AutomationRuleKind.RecurringReport && context.Session is { } reportSession)
            {
                var reportTarget = rule.Target.IsEmpty ? reportSession.ActiveTarget : rule.Target;
                if (reportTarget.IsEmpty || !reportTarget.IsValid)
                {
                    return new(false, AutomationRuleBlock.NoSelectedVehicle);
                }

                if (!reportTarget.Equals(reportSession.ActiveTarget))
                {
                    return new(false, AutomationRuleBlock.TargetNotSelected);
                }
            }

            return new(true, AutomationRuleBlock.None);
        }

        if (context.Session is { } session)
        {
            var target = rule.Target.IsEmpty ? session.ActiveTarget : rule.Target;
            if (target.IsEmpty || !target.IsValid)
            {
                return new(false, AutomationRuleBlock.NoSelectedVehicle);
            }

            // Trigger-style rules follow the garage. Only a fleet broadcast may address another
            // vehicle, and that path checks each per-vehicle entry separately.
            if (!rule.Target.IsEmpty && !rule.Target.Equals(session.ActiveTarget))
            {
                return new(false, AutomationRuleBlock.TargetNotSelected);
            }

            var denial = session.DenialFor(target, rule.Command);
            if (denial is AutomationAccessDenial.MissingCapabilities
                or AutomationAccessDenial.MissingCommandCapability)
            {
                return new(false, AutomationRuleBlock.MissingCapability);
            }

            if (denial is AutomationAccessDenial.MissingGrant or AutomationAccessDenial.MissingCommandGrant)
            {
                return new(false, AutomationRuleBlock.MissingGrant);
            }

            if (denial != AutomationAccessDenial.None)
            {
                return new(false, AutomationRuleBlock.NotAuthorized, denial.ToString());
            }
        }
        else
        {
            if (!rule.Target.IsValid)
            {
                return new(false, AutomationRuleBlock.InvalidRule, "target");
            }

            if (!context.Capabilities.Contains(rule.Command.ToString()))
            {
                return new(false, AutomationRuleBlock.MissingCapability);
            }

            if (context.GrantedCommands?.Contains(rule.Command) != true)
            {
                return new(false, AutomationRuleBlock.MissingGrant);
            }
        }

        if (rule.RequiresConfirmation || CommandRisk.RequiresConfirmation(rule.Command))
        {
            return new(false, AutomationRuleBlock.InteractiveCommand);
        }

        if (context.OwnerVerificationRequiredForEveryCommand && !rule.ConfirmedByOwner)
        {
            return new(false, AutomationRuleBlock.OwnerConfirmationRequired);
        }

        return new(true, AutomationRuleBlock.None);
    }

    /// <summary>
    /// The dispatch one genuine run-now produces. It deliberately ignores the trigger: the reader
    /// asked for this rule now. Every non-trigger gate still applies, and the occurrence is unique
    /// so a manual run neither pretends the schedule fired nor closes the scheduled day.
    /// </summary>
    public static AutomationDispatch? ForcedDispatch(
        AutomationRule rule, AutomationContext context, DateTimeOffset now)
    {
        var readiness = Readiness(rule, context);
        if (!readiness.CanRun || rule.Kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport)
        {
            return null;
        }

        var target = rule.Target.IsEmpty ? context.Session?.ActiveTarget ?? AutomationTarget.Empty : rule.Target;
        var key = FormattableString.Invariant(
            $"run-now|{rule.Id}|{target.Vin}|{now.UtcTicks}|{(int)rule.Command}");
        return new AutomationDispatch(rule.Id, rule.Command, now, "run now", key, rule.Target, rule.Parameters);
    }

    public static IReadOnlyList<AutomationDispatch> Evaluate(
        IReadOnlyList<AutomationRule> rules, AutomationContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);

        var dispatches = new List<AutomationDispatch>();
        var today = LocalDay(now, context.HomeTimeZone);

        foreach (var rule in rules)
        {
            // Broadcast and recurring reports are not trigger/command rules: they are sent or
            // surfaced through their own public APIs below.
            if (rule.Kind is AutomationRuleKind.Broadcast or AutomationRuleKind.RecurringReport
                || !Readiness(rule, context).CanRun)
            {
                continue;
            }

            // Geofence baselines advance even on a day that already fired, so a later crossing
            // cannot be mistaken for a new one tomorrow.
            if (rule.Trigger is not GeofenceTrigger && rule.LastFiredDay == today)
            {
                continue;
            }

            var reason = TriggerReason(rule, context, now);
            if (reason is null || rule.LastFiredDay == today)
            {
                continue;
            }

            // A rule fires at most once per local day, so the day plus the rule and command is the
            // occurrence. It does not change with the evaluation instant, so a relaunch matches it.
            var vin = rule.Target.IsEmpty ? string.Empty : rule.Target.Vin.ToUpperInvariant();
            var occurrenceKey = FormattableString.Invariant(
                $"{rule.Id}|{vin}|{today:yyyy-MM-dd}|{(int)rule.Command}");
            var dispatch = new AutomationDispatch(
                rule.Id, rule.Command, now, reason, occurrenceKey, rule.Target, rule.Parameters, today);
            dispatches.Add(dispatch);
            context.Sink?.Dispatch(dispatch);
            rule.LastFiredDay = today;
        }

        return dispatches;
    }

    private static string? TriggerReason(AutomationRule rule, AutomationContext context, DateTimeOffset now) =>
        rule.Trigger switch
        {
            ScheduleTrigger schedule => ScheduleReason(schedule, context, now),
            GeofenceTrigger geofence => GeofenceReason(rule.Id, geofence, context, now),
            CalendarEventTrigger calendar => CalendarReason(rule, calendar, context, now),
            PriceThresholdTrigger price => PriceReason(price, context, now),
            _ => null
        };

    private static string? ScheduleReason(ScheduleTrigger schedule, AutomationContext context, DateTimeOffset now)
    {
        var hour = Math.Clamp(schedule.Hour, 0, 23);
        var minute = Math.Clamp(schedule.Minute, 0, 59);
        var homeZone = context.HomeTimeZone;
        var homeNow = homeZone is not null ? TimeZoneInfo.ConvertTime(now, homeZone) : now;
        var today = DateOnly.FromDateTime(homeNow.DateTime);

        for (var offset = 0; offset <= 7; offset++)
        {
            var day = today.AddDays(-offset);
            if (!schedule.FiresEveryDay && !schedule.Weekdays.Contains(day.DayOfWeek))
            {
                continue;
            }

            var fire = homeZone is not null
                ? GridTariffZones.ResolveWallTime(
                    new DateTime(day.Year, day.Month, day.Day, hour, minute, 0, DateTimeKind.Unspecified), homeZone)
                : new DateTimeOffset(day.Year, day.Month, day.Day, hour, minute, 0, homeNow.Offset);
            var elapsed = now - fire;
            if (elapsed >= TimeSpan.Zero && elapsed <= context.ScheduleCatchUp)
            {
                return $"schedule {hour:00}:{minute:00}";
            }
        }

        return null;
    }

    internal static DateOnly LocalDay(DateTimeOffset instant, TimeZoneInfo? zone)
    {
        var local = zone is null ? instant : TimeZoneInfo.ConvertTime(instant, zone);
        return DateOnly.FromDateTime(local.DateTime);
    }

    private static string? GeofenceReason(
        string ruleId, GeofenceTrigger geofence, AutomationContext context, DateTimeOffset now)
    {
        if (context.VehiclePosition is not { } position
            || now - position.ObservedAt > context.StaleWindow
            || position.ObservedAt - now > TimeSpan.FromMinutes(1))
        {
            return null;
        }

        var inside = geofence.Contains(position);
        if (!context.GeofenceState.TryGetValue(ruleId, out var previouslyInside))
        {
            // The first observation only records where the car is; it is not a crossing.
            context.GeofenceState[ruleId] = inside;
            return null;
        }

        context.GeofenceState[ruleId] = inside;
        if (inside == previouslyInside)
        {
            return null;
        }

        var matches = geofence.Event switch
        {
            GeofenceEvent.Entry => inside && !previouslyInside,
            GeofenceEvent.Exit => !inside && previouslyInside,
            _ => false
        };
        return matches ? $"geofence {geofence.Event.ToString().ToLowerInvariant()}" : null;
    }

    private static string? CalendarReason(
        AutomationRule rule, CalendarEventTrigger trigger, AutomationContext context, DateTimeOffset now)
    {
        var leadMinutes = rule.Kind == AutomationRuleKind.CalendarPreconditioning && rule.LeadMinutes > 0
            ? rule.LeadMinutes
            : trigger.LeadMinutes;
        var lead = TimeSpan.FromMinutes(Math.Max(1, leadMinutes));
        foreach (var calendarEvent in context.CalendarEvents)
        {
            if (calendarEvent.IsAllDay || calendarEvent.Start <= now || calendarEvent.Start - lead > now
                || (calendarEvent.ObservedAt is { } observed
                    && (now - observed > context.StaleWindow
                        || observed - now > TimeSpan.FromMinutes(1)))
                || (rule.CalendarIds.Count > 0 && calendarEvent.CalendarId.Length > 0
                    && !rule.CalendarIds.Contains(calendarEvent.CalendarId, StringComparer.Ordinal)))
            {
                continue;
            }

            var key = $"{calendarEvent.Id}|{calendarEvent.Start.ToUnixTimeSeconds()}";
            if (!context.FiredCalendarOccurrences.Add(key))
            {
                continue;
            }

            return $"calendar lead {leadMinutes}";
        }

        return null;
    }

    private static string? PriceReason(PriceThresholdTrigger trigger, AutomationContext context, DateTimeOffset now)
    {
        var decision = PriceAlertPolicy.Evaluate(
            context.PriceSlots, context.RatePolicy, trigger.Basis, now, trigger.ThresholdSekPerKwh,
            context.PriceQuietPeriod, context.LastPriceAlertAt, context.LastPriceAlertedSlotStart);
        return decision.Kind == PriceAlertDecisionKind.Alert && decision.Crossing is { } crossing
            ? $"price {crossing.Window.ToString().ToLowerInvariant()} crossing"
            : null;
    }
}

/// <summary>
/// A calendar fetch the lead must perform. This layer never reads EventKit or any external
/// calendar: it only describes which calendars, lead time and lookahead a preconditioning rule
/// needs, and accepts the observations back through <see cref="AutomationContext.WithCalendarEvents"/>.
/// </summary>
public readonly record struct CalendarEventRequest(
    string RuleId,
    IReadOnlyList<string> CalendarIds,
    int LeadMinutes,
    TimeSpan Lookahead,
    DateTimeOffset RequestedAt);

/// <summary>Likewise for planner auto-start: the window is supplied by the lead's planner.</summary>
public readonly record struct PlannerAutoStartRequest(
    string RuleId,
    AutomationTarget Target,
    int LeadMinutes,
    bool ConfirmedByOwner,
    bool RequiresConfirmation,
    DateTimeOffset RequestedAt);

public static class AutomationRequests
{
    public static CalendarEventRequest CalendarFor(AutomationRule rule, DateTimeOffset now) =>
        new(rule.Id, rule.CalendarIds.ToArray(),
            rule.LeadMinutes > 0 ? rule.LeadMinutes : Math.Max(1, (rule.Trigger as CalendarEventTrigger)?.LeadMinutes ?? 15),
            TimeSpan.FromHours(48), now);

    public static PlannerAutoStartRequest PlannerAutoStartFor(AutomationRule rule, DateTimeOffset now) =>
        new(rule.Id, rule.Target, rule.LeadMinutes, rule.ConfirmedByOwner, rule.RequiresConfirmation, now);
}

/// <summary>One completed reporting window a recurring-report rule asks to surface.</summary>
public readonly record struct RecurringReportOccurrence(
    string RuleId,
    AutomationTarget Target,
    ReportCadence Cadence,
    DateOnly WindowStart,
    DateOnly WindowEnd,
    string OccurrenceKey);

public static class RecurringReports
{
    /// <summary>The half-open window containing <paramref name="day"/>, Monday-based for weeks.</summary>
    public static (DateOnly Start, DateOnly End) Window(DateOnly day, ReportCadence cadence)
    {
        if (cadence == ReportCadence.Monthly)
        {
            var start = new DateOnly(day.Year, day.Month, 1);
            return (start, start.AddMonths(1));
        }

        // DayOfWeek.Sunday == 0; shift so Monday is the first day of the week.
        var daysSinceMonday = ((int)day.DayOfWeek + 6) % 7;
        var monday = day.AddDays(-daysSinceMonday);
        return (monday, monday.AddDays(7));
    }

    /// <summary>A report is due when the window that just ended begins.</summary>
    public static bool IsDue(DateOnly day, ReportCadence cadence) => Window(day, cadence).Start == day;

    /// <summary>
    /// Due recurring reports for the supplied rules. No command is sent and no history is read;
    /// the lead uses the returned occurrence key to keep one banner per period.
    /// </summary>
    public static IReadOnlyList<RecurringReportOccurrence> Due(
        IReadOnlyList<AutomationRule> rules, AutomationContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);

        var due = new List<RecurringReportOccurrence>();
        var today = AutomationEngine.LocalDay(now, context.HomeTimeZone);
        foreach (var rule in rules)
        {
            if (rule.Kind != AutomationRuleKind.RecurringReport || !rule.Enabled || !rule.ConfirmedByOwner
                || !rule.FleetOptIn || !context.Authorized || rule.LastFiredDay == today
                || !HasContextVehicle(context, rule.Target)
                || !rule.AllowsVehicle(Vin(context, rule.Target)) || !IsDue(today, rule.ReportCadence))
            {
                continue;
            }

            var (start, end) = Window(today, rule.ReportCadence);
            var key = $"{rule.Id}|{rule.ReportCadence}|{start:yyyy-MM-dd}";
            if (!context.FiredReportPeriods.Add(key))
            {
                continue;
            }

            due.Add(new RecurringReportOccurrence(rule.Id, rule.Target, rule.ReportCadence, start, end, key));
        }

        return due;
    }

    private static bool HasContextVehicle(AutomationContext context, AutomationTarget target)
    {
        if (context.Session is { } session)
        {
            var selected = target.IsEmpty ? session.ActiveTarget : target;
            return session.IsPresent && selected.IsValid && !selected.IsEmpty
                && (target.IsEmpty || target.Equals(session.ActiveTarget));
        }

        return !target.IsEmpty || context.Capabilities.Count > 0;
    }

    private static string Vin(AutomationContext context, AutomationTarget target) =>
        target.IsEmpty ? context.Session?.ActiveTarget.Vin ?? string.Empty : target.Vin;
}

/// <summary>One ordered step with its own authorization decision and optional command payload.</summary>
public readonly record struct RoutineStep(
    CommandCase Command,
    bool Authorized,
    IReadOnlyDictionary<string, string>? Parameters = null);

public enum RoutineOutcome
{
    Completed,
    Stopped,
    /// <summary>The owner declined the run confirmation before anything was sent.</summary>
    Declined
}

/// <summary>What happened to one step, for the Plan/Controls report surface.</summary>
public readonly record struct RoutineStepReport(
    int Index,
    CommandCase Command,
    bool Sent,
    string Reason,
    string ReceiptId);

public readonly record struct RoutineReport(
    string Name,
    RoutineOutcome Outcome,
    int TotalSteps,
    IReadOnlyList<CommandCase> SentSteps,
    int StoppedAtIndex,
    string? Reason,
    IReadOnlyList<RoutineStepReport>? StepReports = null);

/// <summary>
/// A named, ordered routine the owner can author in the Settings/Controls editor. The immutable
/// edit methods keep reordering, adding and deleting deterministic and easy to persist atomically.
/// </summary>
public sealed record RoutineDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<RoutineStep> Steps { get; init; } = [];

    public static RoutineDefinition Create(string id, string name) =>
        new() { Id = id.Trim(), Name = name.Trim() };

    public RoutineDefinition Rename(string name) => this with { Name = name.Trim() };

    public RoutineDefinition AddStep(
        CommandCase command, bool authorized = true, IReadOnlyDictionary<string, string>? parameters = null) =>
        this with { Steps = [.. Steps, new RoutineStep(command, authorized, parameters)] };

    public RoutineDefinition InsertStep(int index, RoutineStep step)
    {
        var steps = Steps.ToList();
        steps.Insert(Math.Clamp(index, 0, steps.Count), step);
        return this with { Steps = steps };
    }

    public RoutineDefinition MoveStep(int from, int to)
    {
        if (from < 0 || from >= Steps.Count || to < 0 || to >= Steps.Count)
        {
            return this;
        }

        var steps = Steps.ToList();
        var moved = steps[from];
        steps.RemoveAt(from);
        steps.Insert(to, moved);
        return this with { Steps = steps };
    }

    public RoutineDefinition RemoveStep(int index)
    {
        if (index < 0 || index >= Steps.Count)
        {
            return this;
        }

        var steps = Steps.ToList();
        steps.RemoveAt(index);
        return this with { Steps = steps };
    }

    public RoutineDefinition ReplaceStep(int index, RoutineStep step)
    {
        if (index < 0 || index >= Steps.Count)
        {
            return this;
        }

        var steps = Steps.ToList();
        steps[index] = step;
        return this with { Steps = steps };
    }

    public bool IsValid(out string reason)
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 128 || string.IsNullOrWhiteSpace(Name) || Name.Length > 80)
        {
            reason = "id or name";
            return false;
        }

        if (Steps.Count is < 1 or > 16)
        {
            reason = "step count";
            return false;
        }

        foreach (var step in Steps)
        {
            if (!Enum.IsDefined(step.Command) || !AutomationParameters.IsValid(step.Command, step.Parameters))
            {
                reason = "step";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    public Routine ToRoutine() => new() { Name = Name, Steps = Steps };
}

/// <summary>
/// An ordered command sequence. Each step carries independent authorization; a denied or
/// capability-blocked step cancels the rest while the steps already sent stay sent.
/// </summary>
public sealed class Routine
{
    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<RoutineStep> Steps { get; init; } = [];

    /// <summary>
    /// Legacy form: each step's own flag and the optional capability check decide. Security-sensitive
    /// steps are still refused because an unattended run cannot answer an owner verification prompt.
    /// Prefer <see cref="Run(IAutomationSink, DateTimeOffset, AutomationContext)"/>, which also
    /// requires the unattended opt-in.
    /// </summary>
    public RoutineReport Run(
        IAutomationSink sink,
        DateTimeOffset at,
        Func<CommandCase, bool>? capabilityCheck = null) =>
        Execute(sink, at, optedIn: true, capabilityCheck, ownerVerificationRequired: false);

    /// <summary>
    /// Runs the steps with the same gates as an automation rule: the unattended opt-in, the
    /// capability set, the owner-verification preference and the routine-risk gate. A step's own
    /// <see cref="RoutineStep.Authorized"/> flag is necessary but never sufficient.
    /// </summary>
    public RoutineReport Run(IAutomationSink sink, DateTimeOffset at, AutomationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = context.Session;
        return Execute(
            sink,
            at,
            context.Authorized,
            command => session is { } live
                ? live.Allows(live.ActiveTarget, command)
                : context.Capabilities.Contains(command.ToString()),
            context.OwnerVerificationRequiredForEveryCommand,
            context.GrantedCommands);
    }

    /// <summary>
    /// Runs a routine the owner started from the Plan editor. Capability, grant and step flags
    /// still apply, but the unattended confirmation gate does not: the Plan sheet listed every
    /// step before the run, and the command router asks for owner verification when a step needs
    /// it. This is the path that lets a saved routine contain unlock, windows, tailgate or engine
    /// steps instead of stopping at the first one.
    /// </summary>
    public RoutineReport RunInteractive(IAutomationSink sink, DateTimeOffset at, AutomationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = context.Session;
        return Execute(
            sink,
            at,
            context.Authorized,
            command => session is { } live
                ? live.Allows(live.ActiveTarget, command)
                : context.Capabilities.Contains(command.ToString()),
            ownerVerificationRequired: false,
            context.GrantedCommands,
            interactive: true);
    }

    private RoutineReport Execute(
        IAutomationSink sink,
        DateTimeOffset at,
        bool optedIn,
        Func<CommandCase, bool>? capabilityCheck,
        bool ownerVerificationRequired,
        IReadOnlySet<CommandCase>? grants = null,
        bool interactive = false)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var sent = new List<CommandCase>();
        var stepReports = new List<RoutineStepReport>();
        for (var index = 0; index < Steps.Count; index++)
        {
            var step = Steps[index];
            var allowed = capabilityCheck?.Invoke(step.Command) ?? true;
            if (!step.Authorized || !allowed || (grants is not null && !grants.Contains(step.Command)))
            {
                return Stopped(index, "step authorization failed");
            }

            if (!optedIn)
            {
                return Stopped(index, "unattended automation is not opted in");
            }

            if (!interactive
                && (CommandRisk.RequiresConfirmation(step.Command) || ownerVerificationRequired))
            {
                return Stopped(index, "owner confirmation required");
            }

            sink.Dispatch(new AutomationDispatch(
                Name, step.Command, at, $"routine step {index + 1}", string.Empty, default, step.Parameters));
            sent.Add(step.Command);
            stepReports.Add(new RoutineStepReport(index + 1, step.Command, true, string.Empty, string.Empty));
        }

        return new RoutineReport(Name, RoutineOutcome.Completed, Steps.Count, sent, -1, null, stepReports);

        RoutineReport Stopped(int stoppedAt, string reason)
        {
            RoutineStep? failed = stoppedAt >= 0 && stoppedAt < Steps.Count ? Steps[stoppedAt] : null;
            stepReports.Add(new RoutineStepReport(
                stoppedAt + 1, failed?.Command ?? default, false, reason, string.Empty));
            return new RoutineReport(
                Name, RoutineOutcome.Stopped, Steps.Count, sent, stoppedAt, reason, stepReports);
        }
    }
}

internal static class Geo
{
    private const double EarthRadiusMeters = 6_371_000;

    public static double DistanceMeters(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        var dLatitude = (latitude2 - latitude1) * Math.PI / 180;
        var dLongitude = (longitude2 - longitude1) * Math.PI / 180;
        var a = Math.Sin(dLatitude / 2) * Math.Sin(dLatitude / 2)
            + Math.Cos(latitude1 * Math.PI / 180) * Math.Cos(latitude2 * Math.PI / 180)
            * Math.Sin(dLongitude / 2) * Math.Sin(dLongitude / 2);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
