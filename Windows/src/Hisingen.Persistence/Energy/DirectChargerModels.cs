using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>One vendor account, held only while a provider call runs. The password is never
/// written to preferences or diagnostics.</summary>
public sealed record DirectChargerCredentials(string Username, string Password)
{
    public override string ToString() => "DirectChargerCredentials(redacted)";
}

/// <summary>A charger the account can control, reduced to what a pairing list needs.</summary>
public sealed record DirectChargerSummary(
    string Id, string Name, string? SiteName = null, bool? IsOnline = null);

/// <summary>The charger's own state, kept separate from the vehicle's charging state.</summary>
public enum HomeChargerStatus
{
    Unavailable,
    Unplugged,
    PluggedIn,
    Charging,
    Finished,
    Error,
    WaitingForPower,
    DelayedStart,
    WaitingForVehicle,
    Unrecognised
}

public static class HomeChargerStatuses
{
    public static bool IsChargingEnabled(this HomeChargerStatus status) => status is
        HomeChargerStatus.Charging or HomeChargerStatus.WaitingForPower or HomeChargerStatus.WaitingForVehicle;

    public static bool? CableConnected(this HomeChargerStatus status) => status switch
    {
        HomeChargerStatus.Unplugged => false,
        HomeChargerStatus.PluggedIn or HomeChargerStatus.Charging or HomeChargerStatus.Finished
            or HomeChargerStatus.WaitingForPower or HomeChargerStatus.DelayedStart
            or HomeChargerStatus.WaitingForVehicle => true,
        _ => null
    };
}

/// <summary>A value and the instant the cloud last vouched for it.</summary>
public readonly record struct HomeChargerReading<T>(T Value, DateTimeOffset Timestamp) where T : notnull;

public readonly record struct HomeChargerPhase(double Volts, double Amps)
{
    public const double EnergisedVolts = 50.0;

    public bool IsEnergised => Volts >= EnergisedVolts;
}

public enum HomeChargerPhaseMode
{
    SinglePhase,
    ThreePhase,
    Adaptive
}

public enum HomeChargerNetwork
{
    None,
    Wifi,
    Mobile,
    Ethernet
}

public enum HomeChargerCommandKind
{
    Start,
    Pause
}

/// <summary>
/// One poll of a charger. Every reading says when the cloud last vouched for it; a charger the
/// cloud reports offline is <see cref="HomeChargerStatus.Unavailable"/> and carries no readings.
/// </summary>
public sealed record HomeChargerTelemetry
{
    public HomeChargerReading<HomeChargerStatus>? Status { get; init; }
    public HomeChargerReading<double>? PowerKw { get; init; }
    public HomeChargerReading<double>? SessionEnergyKwh { get; init; }
    public HomeChargerReading<double>? LifetimeEnergyKwh { get; init; }
    public HomeChargerReading<double>? CurrentLimitAmps { get; init; }
    public HomeChargerReading<double>? CableLimitAmps { get; init; }
    public HomeChargerReading<double>? CircuitFuseAmps { get; init; }
    public HomeChargerReading<bool>? ChargingEnabled { get; init; }
    public HomeChargerReading<bool>? IsDisabled { get; init; }
    public HomeChargerReading<bool>? CableLocked { get; init; }
    public HomeChargerReading<IReadOnlyList<HomeChargerPhase>>? Phases { get; init; }
    public HomeChargerReading<HomeChargerPhaseMode>? PhaseMode { get; init; }
    public HomeChargerReading<HomeChargerNetwork>? Network { get; init; }

    public HomeChargerStatus? State => Status?.Value;

    public IReadOnlyList<HomeChargerPhase> EnergisedPhases =>
        Phases?.Value.Where(phase => phase.IsEnergised).ToArray() ?? Array.Empty<HomeChargerPhase>();
}

/// <summary>One stretch of delivered energy inside a session.</summary>
public readonly record struct HomeEnergyInterval(DateTimeOffset Start, DateTimeOffset End, double Kwh);

/// <summary>
/// Splits hourly energy readings into the intervals a session covers. Readings outside the
/// session are ignored, and the stretch before the first reading is not invented: its energy is
/// whatever the first reading already holds.
/// </summary>
public static class HomeEnergyProfile
{
    public const string Note =
        "Energy profile from the charger's hourly readings; used to price the hours that drew energy.";

    public static IReadOnlyList<HomeEnergyInterval>? Intervals(
        IEnumerable<HomeEnergyProfileHour> hours, DateTimeOffset startedAt, DateTimeOffset endedAt,
        double totalKwh)
    {
        ArgumentNullException.ThrowIfNull(hours);
        if (endedAt <= startedAt || !double.IsFinite(totalKwh) || totalKwh <= 0)
        {
            return null;
        }

        var ordered = hours
            .Where(hour => hour.End > startedAt && hour.Start < endedAt
                && double.IsFinite(hour.Kwh) && hour.Kwh > 0)
            .OrderBy(hour => hour.Start)
            .ToArray();
        if (ordered.Length == 0)
        {
            return null;
        }

        return ordered
            .Select(hour => new HomeEnergyInterval(
                hour.Start < startedAt ? startedAt : hour.Start,
                hour.End > endedAt ? endedAt : hour.End,
                hour.Kwh))
            .Where(interval => interval.End > interval.Start)
            .ToArray();
    }
}

/// <summary>One hourly consumption reading as the vendor publishes it.</summary>
public readonly record struct HomeEnergyProfileHour(DateTimeOffset Start, DateTimeOffset End, double Kwh);

/// <summary>How a vendor session is identified across repeated imports.</summary>
public enum HomeChargingSessionKeyKind
{
    /// <summary>A vendor-issued stable session id.</summary>
    VendorSessionId,

    /// <summary>The vendor publishes no id, so the start/end window names the session.</summary>
    VendorWindow
}

/// <summary>A finished charger session before it is normalized into the domain's session type.</summary>
public sealed record HomeChargingSessionCandidate
{
    public required string Key { get; init; }
    public required HomeChargingSessionKeyKind KeyKind { get; init; }
    public required string ChargerId { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset EndedAt { get; init; }
    public required double EnergyKwh { get; init; }
    public required string EnergySource { get; init; }
    public required DateTimeOffset MeasuredAt { get; init; }
    public IReadOnlyList<HomeEnergyInterval> Intervals { get; init; } = Array.Empty<HomeEnergyInterval>();
    public string? EnergyProfileNote { get; init; }
    public string? StartReason { get; init; }
    public string? StopReason { get; init; }

    /// <summary>The vendor's own cost for the session, when its API reports one.</summary>
    public double? Cost { get; init; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>How strongly the vendor's figures are trusted, when it says.</summary>
    public string? Confidence { get; init; }

    /// <summary>The share of the session the vendor's readings cover, when it says.</summary>
    public double? SampleCoverage { get; init; }

    public bool IsUsable => !string.IsNullOrWhiteSpace(Key) && !string.IsNullOrWhiteSpace(ChargerId)
        && EndedAt > StartedAt && double.IsFinite(EnergyKwh)
        && EnergyKwh >= HomeSessionReconstructor.MinimumSessionKwh;

    public static string VendorKey(string chargerId, string sessionId) =>
        $"direct:{chargerId}:{sessionId}";
}

public static class HomeSessionReconstructor
{
    /// <summary>A session below this is a plug-in blip, not delivered energy.</summary>
    public const double MinimumSessionKwh = 0.05;

    /// <summary>Turns a vendor candidate into the domain's normalized session. A candidate that
    /// does not cover a positive span is refused rather than stored as a zero-length session.</summary>
    public static NormalizedChargingSession? Normalize(HomeChargingSessionCandidate candidate, ChargerKind kind)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (!candidate.IsUsable)
        {
            return null;
        }

        var session = NormalizedChargingSession.Measured(
            kind, candidate.ChargerId, candidate.StartedAt, candidate.EndedAt, candidate.EnergyKwh);
        return session with
        {
            Key = candidate.Key,
            KeyKind = candidate.KeyKind == HomeChargingSessionKeyKind.VendorSessionId
                ? "vendor_session_id"
                : "vendor_window",
            EnergySource = candidate.EnergySource,
            MeasuredAt = candidate.MeasuredAt,
            Intervals = candidate.Intervals
                .Where(interval => interval.End > interval.Start
                    && double.IsFinite(interval.Kwh) && interval.Kwh > 0)
                .Select(interval => new ChargingEnergyInterval(
                    interval.Start, interval.End, interval.Kwh))
                .ToArray(),
            Cost = candidate.Cost is { } cost && double.IsFinite(cost) && cost >= 0 ? cost : null,
            Currency = string.IsNullOrWhiteSpace(candidate.Currency) ? null : candidate.Currency,
            Confidence = string.IsNullOrWhiteSpace(candidate.Confidence) ? null : candidate.Confidence,
            SampleCoverage = candidate.SampleCoverage is { } coverage
                && double.IsFinite(coverage) && coverage is >= 0 and <= 1
                    ? coverage
                    : null
        };
    }
}

/// <summary>Why a vendor cloud request did not produce a usable answer.</summary>
public enum DirectChargerFailure
{
    Unauthorized,
    Forbidden,
    NotFound,
    RateLimited,
    Rejected,
    Unreachable,
    ChargerOffline,
    MalformedResponse
}

/// <summary>A vendor refusal. Descriptions never carry the account, password, token or a header.</summary>
public sealed class DirectChargerException(
    DirectChargerFailure failure, string? message = null, int statusCode = 0,
    TimeSpan? retryAfter = null) : Exception(message ?? DefaultMessage(failure, statusCode))
{
    public DirectChargerFailure Failure { get; } = failure;
    public int StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;

    public bool IsTransient => Failure is DirectChargerFailure.Unreachable
        or DirectChargerFailure.ChargerOffline or DirectChargerFailure.RateLimited
        || (Failure == DirectChargerFailure.Rejected && StatusCode >= 500);

    private static string DefaultMessage(DirectChargerFailure failure, int status) => failure switch
    {
        DirectChargerFailure.Unauthorized => "The account or password was not accepted.",
        DirectChargerFailure.Forbidden => "This account may not control that charger.",
        DirectChargerFailure.NotFound => "The charger service does not know that item.",
        DirectChargerFailure.RateLimited => "The charger service asked Hisingen to slow down.",
        DirectChargerFailure.Rejected => status >= 500
            ? "The charger service refused the request."
            : "The charger service refused the request.",
        DirectChargerFailure.Unreachable => "The charger service could not be reached.",
        DirectChargerFailure.ChargerOffline => "The charger is offline.",
        _ => "The charger service sent an answer Hisingen could not read."
    };
}

/// <summary>One vendor's cloud, reduced to what the card and the history need.</summary>
public interface IDirectChargerProvider
{
    ChargerKind Kind { get; }

    /// <summary>How far back the vendor can be asked for sessions.</summary>
    TimeSpan SessionLookback { get; }

    Task<IReadOnlyList<DirectChargerSummary>> ChargersAsync(CancellationToken cancellationToken = default);

    Task<HomeChargerTelemetry> TelemetryAsync(
        string chargerId, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task SendAsync(
        HomeChargerCommandKind command, string chargerId, HomeChargerTelemetry telemetry,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HomeChargingSessionCandidate>> SessionsAsync(
        string chargerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);
}

/// <summary>
/// A charger provider that can report its own timer list. Reading is separate from the
/// <see cref="IDirectChargerProvider"/> surface so a vendor without a schedule endpoint stays a
/// valid provider instead of throwing an unimplemented method.
/// </summary>
public interface IDirectChargerScheduleProvider
{
    Task<PlanChargerSchedule> ScheduleAsync(
        string chargerId, CancellationToken cancellationToken = default);
}
