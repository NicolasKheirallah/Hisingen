namespace Hisingen.Domain;

/// <summary>
/// How loudly the tray icon is speaking. Ordered from quiet to urgent; a value is never a
/// user-facing string, so a caller can choose artwork and localized text independently.
/// </summary>
public enum TraySeverity
{
    Normal = 0,
    Connected = 1,
    Activity = 2,
    Warning = 3,
    Critical = 4
}

/// <summary>
/// The winning tray state. Values mirror the macOS icon-state priority: a warning outranks an
/// in-flight command, which outranks charging, climate and merely being plugged in. Offline is
/// an override rather than a rung on that ladder.
/// </summary>
public enum TrayState
{
    Normal = 0,
    Connected = 1,
    Climate = 2,
    Charging = 3,
    ChargingComplete = 4,
    RemoteOperation = 5,
    Warning = 6,
    Offline = 7
}

/// <summary>Stable, locale-independent artwork identifiers. Never shown to the reader.</summary>
public static class TrayGlyphKey
{
    public const string Normal = "normal";
    public const string Connected = "plugged-in";
    public const string Climate = "climate-active";
    public const string Charging = "charging";
    public const string ChargingComplete = "fully-charged";
    public const string RemoteOperation = "remote-operation";
    public const string Warning = "warning";
    public const string Offline = "offline";

    /// <summary>Every glyph key the resolver can produce, so artwork can be checked against it.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Normal,
        Connected,
        Climate,
        Charging,
        ChargingComplete,
        RemoteOperation,
        Warning,
        Offline
    ];
}

/// <summary>
/// Resource keys for the tray tooltip. The shell layer resolves these through the app's
/// ResourceLoader; the domain never constructs a sentence.
/// </summary>
public static class TrayTooltipKey
{
    public const string Normal = "TrayTooltip.Normal";
    public const string Connected = "TrayTooltip.Connected";
    public const string Climate = "TrayTooltip.Climate";
    public const string Charging = "TrayTooltip.Charging";
    public const string ChargingComplete = "TrayTooltip.ChargingComplete";
    public const string RemoteOperation = "TrayTooltip.RemoteOperation";
    public const string Warning = "TrayTooltip.Warning";
    public const string Offline = "TrayTooltip.Offline";
}

/// <summary>The complete, stable description of what the tray icon currently says.</summary>
public readonly record struct TrayStatus(
    TrayState State,
    string GlyphKey,
    string TooltipKey,
    TraySeverity Severity);

/// <summary>
/// Raw signals captured at one instant. A switch is permission, not evidence that a reading
/// exists; <see cref="ChargingCompletedAt"/> is a transition observed by the caller, not a field
/// on a vehicle snapshot.
/// </summary>
public readonly record struct TrayStatusInputs(
    bool IsCharging = false,
    bool PluggedIn = false,
    bool ClimateActive = false,
    bool RemoteOperationInProgress = false,
    bool AlarmTriggered = false,
    bool ChargingFault = false,
    bool Offline = false,
    bool ConnectionGlyphsEnabled = true,
    DateTimeOffset? ChargingCompletedAt = null,
    bool ChargingUnconfirmed = false,
    DateTimeOffset? RemoteOperationUntil = null)
{
    /// <summary>An alarm or a charging fault is never allowed to sit under a calmer glyph.</summary>
    public bool IsCritical => AlarmTriggered || ChargingFault;

    /// <summary>
    /// Applies the compact flyout's rule: charging shows only with a current power figure. A car
    /// that still reports charging without one is unconfirmed, which is not a completion.
    /// </summary>
    public TrayStatusInputs RequireLiveCharging(bool liveCharging) => this with
    {
        IsCharging = IsCharging && liveCharging,
        ChargingUnconfirmed = IsCharging && !liveCharging
    };
}

/// <summary>
/// Pure tray-status precedence. The signals are plain values so the priority ladder and the
/// completion dwell are testable without a vehicle, a timer or a shell handle.
/// </summary>
public static class TrayStatusResolver
{
    /// <summary>
    /// How long a just-finished charge keeps its quiet acknowledgement. A half-open window:
    /// the completion shows from the observed instant up to, but not including, the expiry.
    /// </summary>
    public static readonly TimeSpan ChargingCompleteDwell = TimeSpan.FromMinutes(3);

    /// <summary>The winning status for <paramref name="inputs"/> at <paramref name="now"/>.</summary>
    public static TrayStatus Resolve(TrayStatusInputs inputs, DateTimeOffset now)
    {
        // A stale or absent snapshot cannot support any car-specific claim, not even a warning.
        if (inputs.Offline)
        {
            return Of(TrayState.Offline);
        }

        if (inputs.IsCritical)
        {
            return Of(TrayState.Warning);
        }

        // An in-flight command is the loudest non-critical statement; the underlying car state
        // is still available to the tooltip, but the glyph must not hide the activity.
        if (inputs.RemoteOperationInProgress || inputs.RemoteOperationUntil > now)
        {
            return Of(TrayState.RemoteOperation);
        }

        var showConnection = inputs.ConnectionGlyphsEnabled;
        if (showConnection && inputs.IsCharging)
        {
            return Of(TrayState.Charging);
        }

        if (showConnection && !inputs.IsCharging && IsWithinDwell(inputs.ChargingCompletedAt, now))
        {
            return Of(TrayState.ChargingComplete);
        }

        if (inputs.ClimateActive)
        {
            return Of(TrayState.Climate);
        }

        if (showConnection && inputs.PluggedIn)
        {
            return Of(TrayState.Connected);
        }

        return Of(TrayState.Normal);
    }

    /// <summary>
    /// True while a completion is still being acknowledged. A completion stamped in the future
    /// is not yet evidence, and the exact expiry instant ends the acknowledgement.
    /// </summary>
    public static bool IsWithinDwell(DateTimeOffset? chargingCompletedAt, DateTimeOffset now)
    {
        if (chargingCompletedAt is not { } completedAt)
        {
            return false;
        }

        var elapsed = now - completedAt;
        return elapsed >= TimeSpan.Zero && elapsed < ChargingCompleteDwell;
    }

    private static TrayStatus Of(TrayState state) => state switch
    {
        TrayState.Normal => new TrayStatus(state, TrayGlyphKey.Normal, TrayTooltipKey.Normal, TraySeverity.Normal),
        TrayState.Connected => new TrayStatus(state, TrayGlyphKey.Connected, TrayTooltipKey.Connected, TraySeverity.Connected),
        TrayState.Climate => new TrayStatus(state, TrayGlyphKey.Climate, TrayTooltipKey.Climate, TraySeverity.Activity),
        TrayState.Charging => new TrayStatus(state, TrayGlyphKey.Charging, TrayTooltipKey.Charging, TraySeverity.Activity),
        TrayState.ChargingComplete => new TrayStatus(state, TrayGlyphKey.ChargingComplete, TrayTooltipKey.ChargingComplete, TraySeverity.Activity),
        TrayState.RemoteOperation => new TrayStatus(state, TrayGlyphKey.RemoteOperation, TrayTooltipKey.RemoteOperation, TraySeverity.Activity),
        TrayState.Warning => new TrayStatus(state, TrayGlyphKey.Warning, TrayTooltipKey.Warning, TraySeverity.Critical),
        TrayState.Offline => new TrayStatus(state, TrayGlyphKey.Offline, TrayTooltipKey.Offline, TraySeverity.Warning),
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown tray state.")
    };
}
