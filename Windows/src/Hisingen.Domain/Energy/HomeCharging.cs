namespace Hisingen.Domain;

/// <summary>Where Hisingen gets one home charger's readings and sends its commands.</summary>
public enum ChargerKind
{
    NexBlue,
    Easee,
    Zaptec,
    HomeAssistant
}

public static class ChargerKindExtensions
{
    /// <summary>The name used in settings and diagnostics, matched to the Swift source.</summary>
    public static string ProviderName(this ChargerKind kind) => kind switch
    {
        ChargerKind.NexBlue => "NexBlue",
        ChargerKind.Easee => "Easee",
        ChargerKind.Zaptec => "Zaptec",
        ChargerKind.HomeAssistant => "Home Assistant",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>Direct kinds sign in with a vendor account; Home Assistant uses a token.</summary>
    public static bool IsDirect(this ChargerKind kind) => kind != ChargerKind.HomeAssistant;

    /// <summary>Only the Home Assistant component runs adaptive charging plans.</summary>
    public static bool SupportsPlans(this ChargerKind kind) => kind == ChargerKind.HomeAssistant;
}

/// <summary>
/// The charger's own state. This stays deliberately separate from any vehicle charging state:
/// `WaitingForPower`, `WaitingForVehicle` and `DelayedStart` say what the charger is doing, not
/// what the car's battery is doing, and must not be folded into a shared vehicle state.
/// </summary>
public enum ChargerState
{
    Unplugged,
    PluggedIn,
    Charging,
    Finished,
    Error,
    WaitingForPower,
    DelayedStart,
    WaitingForVehicle,
    Unavailable,
    Unrecognised
}

public static class ChargerStates
{
    /// <summary>
    /// Parses a charger-reported status token. An unknown token stays `Unrecognised` instead of
    /// being guessed into a known state.
    /// </summary>
    public static ChargerState FromRaw(string raw)
    {
        var token = (raw ?? string.Empty).ToLowerInvariant()
            .Replace(' ', '_').Replace('-', '_');
        return token switch
        {
            "idle" or "available" or "disconnected" or "unplugged" => ChargerState.Unplugged,
            "connected" or "plugged_in" or "preparing" => ChargerState.PluggedIn,
            "charging" => ChargerState.Charging,
            "finished" or "complete" or "completed" => ChargerState.Finished,
            "error" or "fault" or "faulted" => ChargerState.Error,
            "lb_waiting" or "load_balancing" or "waiting_for_power" => ChargerState.WaitingForPower,
            "delay_waiting" or "delayed" or "delayed_start" => ChargerState.DelayedStart,
            "ev_waiting" or "waiting_for_vehicle" or "waiting_for_car" => ChargerState.WaitingForVehicle,
            "unavailable" or "unknown" or "" => ChargerState.Unavailable,
            _ => ChargerState.Unrecognised
        };
    }

    /// <summary>
    /// The states the charging switch reports as on: charging and the two waiting tokens. A start
    /// command is confirmed by one of these.
    /// </summary>
    public static bool IsChargingEnabled(ChargerState state) => state is
        ChargerState.Charging or ChargerState.WaitingForPower or ChargerState.WaitingForVehicle;

    /// <summary>Whether the charger itself reported a cable in the car; silence says nothing.</summary>
    public static bool? CableConnected(ChargerState state) => state switch
    {
        ChargerState.Unplugged => false,
        ChargerState.PluggedIn or ChargerState.Charging or ChargerState.Finished or
            ChargerState.WaitingForPower or ChargerState.DelayedStart or ChargerState.WaitingForVehicle => true,
        _ => null
    };
}

/// <summary>
/// The writeable current-limit window. Hardware allows 6...32 A; a device-reported min/max can
/// only narrow that window, never widen it.
/// </summary>
public readonly record struct ChargerCurrentLimitRange
{
    public ChargerCurrentLimitRange(int lower, int upper)
    {
        if (lower > upper)
        {
            throw new ArgumentException("The lower bound cannot exceed the upper bound.", nameof(upper));
        }

        Lower = lower;
        Upper = upper;
    }

    public static ChargerCurrentLimitRange Hardware => new(6, 32);

    public int Lower { get; }

    public int Upper { get; }

    /// <summary>
    /// Narrows the hardware bounds to the device's own bounds: the lower edge rounds up, the upper
    /// edge rounds down. Missing, non-finite, absurd or contradictory values leave hardware bounds.
    /// </summary>
    public static ChargerCurrentLimitRange FromReported(double? minimum, double? maximum)
    {
        if (minimum is not double low || maximum is not double high ||
            !double.IsFinite(low) || !double.IsFinite(high) ||
            Math.Abs(low) >= 1_000_000 || Math.Abs(high) >= 1_000_000)
        {
            return Hardware;
        }

        var lower = Math.Max(Hardware.Lower, (int)Math.Ceiling(low));
        var upper = Math.Min(Hardware.Upper, (int)Math.Floor(high));
        return lower <= upper ? new ChargerCurrentLimitRange(lower, upper) : Hardware;
    }

    public int Clamp(int amps) => Math.Min(Upper, Math.Max(Lower, amps));
}

/// <summary>Whether a session's energy was measured by the charger or estimated by the app.</summary>
public enum EnergyProvenance
{
    Measured,
    Estimated
}

/// <summary>One supply phase as the charger reports it.</summary>
public readonly record struct PhaseReading(double Volts, double Amps)
{
    /// <summary>A phase below this voltage is not wired or not energised.</summary>
    public const double EnergisedVolts = 50.0;

    public bool IsEnergised => Volts >= EnergisedVolts;
}

/// <summary>An action sent to a charger, awaiting the charger's own answer.</summary>
public enum ChargerAction
{
    Start,
    Pause
}

/// <summary>How strongly a session is tied to a completed charger action.</summary>
public enum SessionConfirmation
{
    Unconfirmed,
    Confirmed,
    Stale
}

public static class HomeChargingConfirmation
{
    /// <summary>
    /// Two and a half minutes covers a missed poll without holding a failed action open.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(150);

    /// <summary>
    /// A fresh receipt and a reading stamped after it are both required. An older reading cannot
    /// confirm the action, and a receipt outside its window has gone stale.
    /// </summary>
    public static SessionConfirmation Evaluate(ActionReceipt? receipt, DateTimeOffset observationAt, DateTimeOffset now)
    {
        if (receipt is not { } action)
        {
            return SessionConfirmation.Unconfirmed;
        }

        if (!action.IsFreshAt(now))
        {
            return SessionConfirmation.Stale;
        }

        return observationAt >= action.IssuedAt
            ? SessionConfirmation.Confirmed
            : SessionConfirmation.Unconfirmed;
    }
}

/// <summary>The receipt an accepted action leaves behind before the charger has answered.</summary>
public readonly record struct ActionReceipt
{
    public ActionReceipt(string chargerId, ChargerAction action, DateTimeOffset issuedAt, TimeSpan? window = null)
    {
        ChargerId = chargerId ?? string.Empty;
        Action = action;
        IssuedAt = issuedAt;
        Window = window ?? HomeChargingConfirmation.Window;
    }

    public string ChargerId { get; }

    public ChargerAction Action { get; }

    public DateTimeOffset IssuedAt { get; }

    public TimeSpan Window { get; }

    public DateTimeOffset Deadline => IssuedAt + Window;

    public bool IsFreshAt(DateTimeOffset now) => now >= IssuedAt && now < Deadline;
}

/// <summary>The stable identity of a charger session across repeated imports.</summary>
public readonly record struct SessionKey(string ChargerId, DateTimeOffset Start, DateTimeOffset End);

/// <summary>One stretch of energy the charger measured inside a session.</summary>
public readonly record struct ChargingEnergyInterval(
    DateTimeOffset Start, DateTimeOffset End, double Kwh);

/// <summary>
/// A charger session reduced to what history needs: energy, the phases that carried it, where the
/// number came from, and whether an action receipt confirmed it.
/// </summary>
public sealed record NormalizedChargingSession
{
    public bool IsValid => !string.IsNullOrWhiteSpace(ChargerId) && EndedAt > StartedAt;

    public NormalizedChargingSession(
        ChargerKind kind,
        string chargerId,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        double energyKwh,
        EnergyProvenance provenance,
        IReadOnlyList<PhaseReading>? phases = null,
        SessionConfirmation confirmation = SessionConfirmation.Unconfirmed)
    {
        Kind = kind;
        ChargerId = chargerId ?? string.Empty;
        StartedAt = startedAt;
        EndedAt = endedAt;
        EnergyKwh = double.IsFinite(energyKwh) && energyKwh > 0 ? energyKwh : 0;
        Provenance = provenance;
        Phases = (phases ?? Array.Empty<PhaseReading>())
            .Select(phase => new PhaseReading(
                double.IsFinite(phase.Volts) ? phase.Volts : 0,
                double.IsFinite(phase.Amps) ? phase.Amps : 0))
            .ToArray();
        Confirmation = confirmation;
        Key = WindowKey;
    }

    public ChargerKind Kind { get; init; }

    public string ChargerId { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset EndedAt { get; init; }

    public double EnergyKwh { get; init; }

    public EnergyProvenance Provenance { get; init; }

    public IReadOnlyList<PhaseReading> Phases { get; init; }

    public SessionConfirmation Confirmation { get; init; }

    /// <summary>
    /// The source's stable key for this session. A vendor id stays the same when a fresher report
    /// extends the end time, so a repeated import can find the row it already wrote. When the
    /// source publishes no key, the start/end window names the session.
    /// </summary>
    public string Key { get; init; }

    /// <summary>How the source derived <see cref="Key"/>, when it names the kind.</summary>
    public string? KeyKind { get; init; }

    /// <summary>Which source reading produced <see cref="EnergyKwh"/>, when the source says.</summary>
    public string? EnergySource { get; init; }

    /// <summary>When the source last measured the energy behind this report.</summary>
    public DateTimeOffset? MeasuredAt { get; init; }

    /// <summary>The stretches the source measured, when it publishes a profile.</summary>
    public IReadOnlyList<ChargingEnergyInterval> Intervals { get; init; }
        = Array.Empty<ChargingEnergyInterval>();

    /// <summary>The source's own cost for the session, when it reports one.</summary>
    public double? Cost { get; init; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>How strongly the source's figures are trusted, when it says.</summary>
    public string? Confidence { get; init; }

    /// <summary>The share of the session the source's readings cover, when it says.</summary>
    public double? SampleCoverage { get; init; }

    public bool IsConfirmed => Confirmation == SessionConfirmation.Confirmed;

    /// <summary>The start/end window that names the same charge within one charger.</summary>
    public SessionKey Window => new(ChargerId, StartedAt, EndedAt);

    private string WindowKey => "window:" + ChargerId + ":" + StartedAt.UtcTicks + ":" + EndedAt.UtcTicks;

    /// <summary>Only the phases with voltage on them; a single-phase charger shows one.</summary>
    public IReadOnlyList<PhaseReading> EnergisedPhases => Phases.Where(phase => phase.IsEnergised).ToArray();

    public static NormalizedChargingSession Measured(
        ChargerKind kind, string chargerId, DateTimeOffset startedAt, DateTimeOffset endedAt,
        double energyKwh, IReadOnlyList<PhaseReading>? phases = null) =>
        new(kind, chargerId, startedAt, endedAt, energyKwh, EnergyProvenance.Measured, phases);

    public static NormalizedChargingSession Estimated(
        ChargerKind kind, string chargerId, DateTimeOffset startedAt, DateTimeOffset endedAt,
        double energyKwh, IReadOnlyList<PhaseReading>? phases = null) =>
        new(kind, chargerId, startedAt, endedAt, energyKwh, EnergyProvenance.Estimated, phases);

    public NormalizedChargingSession WithConfirmation(SessionConfirmation confirmation) =>
        this with { Confirmation = confirmation };

    /// <summary>
    /// Confirms a session only when the receipt belongs to this charger, is still fresh, and the
    /// observation was stamped after the action was accepted.
    /// </summary>
    public NormalizedChargingSession ConfirmedBy(ActionReceipt receipt, DateTimeOffset observationAt, DateTimeOffset now)
    {
        var confirmation = string.Equals(receipt.ChargerId, ChargerId, StringComparison.Ordinal)
            ? HomeChargingConfirmation.Evaluate(receipt, observationAt, now)
            : SessionConfirmation.Unconfirmed;
        return WithConfirmation(confirmation);
    }
}

/// <summary>
/// In-memory set of imported sessions. Imports from the same charger that overlap in time are
/// treated as alternate reports of one session because the provider adapters expose no stable
/// session id. The most useful report is retained rather than adding their energy together.
/// </summary>
public sealed class ChargingSessionImportSet
{
    private readonly Dictionary<SessionKey, NormalizedChargingSession> _sessions = [];

    public int Count => _sessions.Count;

    public IReadOnlyList<NormalizedChargingSession> Sessions => _sessions.Values.ToArray();

    public double TotalEnergyKwh => _sessions.Values.Sum(session => session.EnergyKwh);

    /// <summary>Whether two sessions describe the same charging event: same charger and overlapping
    /// time ranges, or the identical source key.</summary>
    public static bool Overlaps(NormalizedChargingSession a, NormalizedChargingSession b) =>
        string.Equals(a.ChargerId, b.ChargerId, StringComparison.Ordinal)
        && ((a.Key.Length > 0 && string.Equals(a.Key, b.Key, StringComparison.Ordinal))
            || (a.StartedAt < b.EndedAt && b.StartedAt < a.EndedAt));

    /// <summary>Returns true only when this import added a session. Overlapping reports from one
    /// charger are alternate accounts of the same event: the preferred one is kept and their energy
    /// is never added together.</summary>
    public bool Import(NormalizedChargingSession session)
    {
        if (!session.IsValid)
        {
            return false;
        }

        var overlapping = _sessions.Values.Where(existing => Overlaps(existing, session)).ToArray();
        if (overlapping.Length == 0)
        {
            _sessions.Add(session.Window, session);
            return true;
        }

        var preferred = overlapping.Aggregate((best, candidate) =>
            IsPreferred(candidate, best) ? candidate : best);
        if (IsPreferred(session, preferred))
        {
            foreach (var existing in overlapping)
            {
                _sessions.Remove(existing.Window);
            }

            _sessions[session.Window] = session;
        }

        return false;
    }

    /// <summary>Prefers a measured reading, then a confirmed report, then the one covering the
    /// longer interval; ties keep the report already held.</summary>
    private static bool IsPreferred(NormalizedChargingSession candidate, NormalizedChargingSession current)
    {
        if (candidate.Provenance != current.Provenance)
        {
            return candidate.Provenance == EnergyProvenance.Measured;
        }

        var candidateConfirmation = ConfirmationRank(candidate.Confirmation);
        var currentConfirmation = ConfirmationRank(current.Confirmation);
        if (candidateConfirmation != currentConfirmation)
        {
            return candidateConfirmation > currentConfirmation;
        }

        return candidate.EndedAt - candidate.StartedAt > current.EndedAt - current.StartedAt;
    }

    private static int ConfirmationRank(SessionConfirmation confirmation) => confirmation switch
    {
        SessionConfirmation.Confirmed => 2,
        SessionConfirmation.Unconfirmed => 1,
        _ => 0
    };

    public int ImportAll(IEnumerable<NormalizedChargingSession> sessions)
    {
        var added = 0;
        foreach (var session in sessions)
        {
            if (Import(session))
            {
                added++;
            }
        }

        return added;
    }
}
