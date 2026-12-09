using System.Globalization;
using System.Text.RegularExpressions;
using Hisingen.Domain;

namespace Hisingen.Persistence.Notifications;

/// <summary>The banner families ported from the macOS notifier.</summary>
public enum NotificationKind
{
    PlannerWindowStart,
    ChargingStarted,
    ChargingComplete,
    ChargingProblem,
    LowBattery,
    PluginReminder,
    SoftwareUpdate,
    VehicleWarning,
    OpeningsLeftOpen,
    RainWithWindows,
    EveningUnlocked,
    ServiceDue,
    StaleTelemetry,
    SlowCharging,
    PriceAlert,
    DailySummary,
    ClimateChange,
    ChargerConnection,
    PlannerPricesPublished
}

public enum ActivationStatus
{
    Allowed,
    Deferred,
    Suppressed
}

/// <summary>
/// Per-alert switches and the quiet-hours window. The defaults mirror
/// <c>PreferencesStore+Notifications.swift</c>: event alerts, sounds and private details start
/// on; the convenience, summary, price, tomorrow-prices, quiet-hours and badge switches start off.
/// </summary>
public sealed class NotificationPolicy
{
    private int quietHoursStartHour = 22;
    private int quietHoursEndHour = 7;

    // Swift boolDefaultTrue preferences (sixteen alert families plus sounds and private details).
    public bool PlannerWindowStart { get; set; } = true;
    public bool ChargingStarted { get; set; } = true;
    public bool ChargingComplete { get; set; } = true;
    public bool ChargingProblem { get; set; } = true;
    public bool LowBattery { get; set; } = true;
    public bool PluginReminder { get; set; } = true;
    public bool SoftwareUpdate { get; set; } = true;
    public bool VehicleWarning { get; set; } = true;
    public bool OpeningsLeftOpen { get; set; } = true;
    public bool ServiceDue { get; set; } = true;
    public bool StaleTelemetry { get; set; } = true;
    public bool SlowCharging { get; set; } = true;
    public bool RainWithWindowsOpen { get; set; } = true;
    public bool EveningUnlocked { get; set; } = true;
    public bool ChargerConnection { get; set; } = true;
    public bool ClimateChanges { get; set; } = true;
    public bool Sounds { get; set; } = true;
    public bool PrivateDetails { get; set; } = true;

    // Swift d.bool preferences: absent means off.
    public bool DailySummary { get; set; }
    public bool UsageConvenience { get; set; }
    public bool PriceThreshold { get; set; }
    public bool QuietHours { get; set; }
    public bool ShowWarningBadge { get; set; }

    /// <summary>
    /// The tomorrow-prices switch is owned by the app producer because its preference lives beside
    /// the planner controls. The publisher sets this flag only for the gated publish call, so the
    /// default policy never enables the family on its own.
    /// </summary>
    public bool PlannerPricesPublished { get; set; }

    /// <summary>The whole-body replacement used when the reader asked for private notification details.</summary>
    public string PrivateDetailsBody { get; set; } = "Open Hisingen for details.";

    /// <summary>Optional per-car mute question. The app binds it to the vehicle-scoped preference.</summary>
    public Func<string, bool>? VehicleMuteProbe { get; set; }

    public TimeZoneInfo? HomeTimeZone { get; private set; }

    public bool IsVehicleMuted(string? vehicleId) =>
        !string.IsNullOrWhiteSpace(vehicleId) && VehicleMuteProbe?.Invoke(vehicleId) == true;

    /// <summary>True while at least one banner family is on. A master switch clears every family.</summary>
    public bool AnyEventEnabled =>
        PlannerWindowStart || ChargingStarted || ChargingComplete || ChargingProblem
        || LowBattery || PluginReminder || SoftwareUpdate || VehicleWarning
        || OpeningsLeftOpen || ServiceDue || StaleTelemetry || SlowCharging
        || RainWithWindowsOpen || EveningUnlocked || ChargerConnection || ClimateChanges
        || DailySummary || PriceThreshold || PlannerPricesPublished;

    public NotificationPolicy UseHomeTimeZone(ResolvedHomeTimeZone homeTimeZone)
    {
        ArgumentNullException.ThrowIfNull(homeTimeZone);
        HomeTimeZone = homeTimeZone.Zone;
        return this;
    }

    public int QuietHoursStartHour
    {
        get => quietHoursStartHour;
        set => quietHoursStartHour = Math.Clamp(value, 0, 23);
    }

    public int QuietHoursEndHour
    {
        get => quietHoursEndHour;
        set => quietHoursEndHour = Math.Clamp(value, 0, 23);
    }

    public bool IsEnabled(NotificationKind kind) => kind switch
    {
        NotificationKind.PlannerWindowStart => PlannerWindowStart,
        NotificationKind.ChargingStarted => ChargingStarted,
        NotificationKind.ChargingComplete => ChargingComplete,
        NotificationKind.ChargingProblem => ChargingProblem,
        NotificationKind.LowBattery => LowBattery,
        NotificationKind.PluginReminder => PluginReminder,
        NotificationKind.SoftwareUpdate => SoftwareUpdate,
        NotificationKind.VehicleWarning => VehicleWarning,
        NotificationKind.OpeningsLeftOpen => OpeningsLeftOpen,
        NotificationKind.RainWithWindows => RainWithWindowsOpen,
        NotificationKind.EveningUnlocked => EveningUnlocked,
        NotificationKind.ServiceDue => ServiceDue,
        NotificationKind.StaleTelemetry => StaleTelemetry,
        NotificationKind.SlowCharging => SlowCharging,
        NotificationKind.PriceAlert => PriceThreshold,
        NotificationKind.DailySummary => DailySummary,
        NotificationKind.ClimateChange => ClimateChanges,
        NotificationKind.ChargerConnection => ChargerConnection,
        NotificationKind.PlannerPricesPublished => PlannerPricesPublished,
        _ => false
    };

    /// <summary>
    /// Urgent security banners break through Focus and quiet hours. Charging faults and low
    /// battery are only .attention in the source and respect quiet hours.
    /// </summary>
    public static bool IsUrgent(NotificationKind kind) => kind is
        NotificationKind.VehicleWarning or NotificationKind.OpeningsLeftOpen
        or NotificationKind.RainWithWindows or NotificationKind.EveningUnlocked;

    /// <summary>
    /// Audible alert kinds. Sound follows the same urgency split as macOS: urgent security banners
    /// and attention alerts both play, while informational/background digests stay silent. Quiet
    /// hours and the master Sounds switch still gate playback in the native publisher.
    /// </summary>
    public static bool IsAudible(NotificationKind kind) => IsUrgent(kind) || kind is
        NotificationKind.ChargingProblem or NotificationKind.LowBattery
        or NotificationKind.SlowCharging or NotificationKind.ChargerConnection
        or NotificationKind.ClimateChange or NotificationKind.PluginReminder;

    /// <summary>The families that are vehicle warnings for the optional Windows badge.</summary>
    public static bool IsWarningBadgeKind(NotificationKind kind) => kind is NotificationKind.VehicleWarning;

    /// <summary>
    /// Start equal to end disables the window. A window that wraps midnight matches either
    /// side of the day boundary, exactly like <c>Notifier.isQuietHour</c>.
    /// </summary>
    public bool IsQuietHour(DateTimeOffset now)
    {
        if (!QuietHours || QuietHoursStartHour == QuietHoursEndHour)
        {
            return false;
        }

        var hour = HomeTimeZone is { } zone ? TimeZoneInfo.ConvertTime(now, zone).Hour : now.Hour;
        return QuietHoursStartHour < QuietHoursEndHour
            ? hour >= QuietHoursStartHour && hour < QuietHoursEndHour
            : hour >= QuietHoursStartHour || hour < QuietHoursEndHour;
    }
}

/// <summary>Notification copy before privacy scrubbing.</summary>
public readonly record struct NotificationDraft(
    NotificationKind Kind,
    string Title,
    string Body,
    bool IsUrgent,
    string VehicleId);

/// <summary>
/// Deterministic scrub for notification bodies. Private details stay out of routine logs,
/// support archives and transfer files: the VIN is reduced to its last four characters and
/// coordinates, addresses and token-like strings are replaced. Titles are never rewritten.
/// </summary>
public static class Redactor
{
    private const string Marker = "[redacted]";

    private static readonly Regex CoordinatePair = new(
        @"(?<![\d.])-?\d{1,3}\.\d{4,}\s*[,;]\s*-?\d{1,3}\.\d{4,}(?![\d.])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LatLonLabel = new(
        @"(?i)\b(?:lat|latitude|lon|lng|longitude)\b\s*[:=]?\s*-?\d{1,3}(?:\.\d+)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AddressLabel = new(
        @"(?i)\b(?:address|addr)\s*[:=]\s*[^.;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex StreetAddress = new(
        @"(?i)\b\d{1,5}\s+[a-z][a-z.'-]*(?:\s+[a-z][a-z.'-]*){0,3}\s+(?:street|st|avenue|ave|road|rd|boulevard|blvd|lane|ln|drive|dr|way|close|court|ct|place|pl|terrace|terr)\b\.?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TokenLike = new(
        @"(?<![A-Za-z0-9_+./=-])[A-Za-z0-9_+./=-]{20,}(?![A-Za-z0-9_+./=-])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ExtraSpaces = new(
        @"[ \t]{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// The flag follows the source preference: true means private banners, so details are
    /// scrubbed. A caller may wire PreferenceKeys.PrivateNotificationDetails directly.
    /// </summary>
    public static NotificationDraft Redact(NotificationDraft draft, bool privateDetailsEnabled)
    {
        if (!privateDetailsEnabled)
        {
            return draft;
        }

        var body = draft.Body ?? string.Empty;
        if (!string.IsNullOrEmpty(draft.VehicleId))
        {
            var tail = draft.VehicleId.Length >= 4 ? draft.VehicleId[^4..] : draft.VehicleId;
            body = Regex.Replace(body, Regex.Escape(draft.VehicleId), "****" + tail,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        body = CoordinatePair.Replace(body, Marker);
        body = LatLonLabel.Replace(body, Marker);
        body = AddressLabel.Replace(body, Marker);
        body = StreetAddress.Replace(body, Marker);
        body = TokenLike.Replace(body, Marker);
        body = ExtraSpaces.Replace(body, " ").Trim();

        return draft with { Body = body };
    }
}

/// <summary>A typed banner activation. A null creation stamp means "issued now".</summary>
public readonly record struct ActivationRequest(
    NotificationKind Kind,
    string VehicleId,
    string DeepLink,
    DateTimeOffset? CreatedAt = null,
    bool Confirmed = false,
    string VehicleReference = "",
    NotificationQuickAction QuickAction = NotificationQuickAction.Body);

/// <summary>
/// Single policy gate for banner activation. Disabled kinds and stale deliveries are dropped,
/// deep links need an explicit confirmation, routine alerts wait out quiet hours, and one
/// notification is allowed per (kind, opaque car reference, local day). Muted cars are handled
/// by the publish policy before a claim is spent.
/// </summary>
public sealed class ActivationAuthority
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    private readonly INotificationClaimStore claims;

    public ActivationAuthority(INotificationClaimStore? claims = null) =>
        this.claims = claims ?? new InMemoryNotificationClaimStore();

    public ActivationStatus Handle(ActivationRequest request, NotificationPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (!policy.IsEnabled(request.Kind))
        {
            return ActivationStatus.Suppressed;
        }

        if (request.CreatedAt is { } createdAt && now - createdAt > StaleAfter)
        {
            return ActivationStatus.Suppressed;
        }

        // A deep link can navigate or hand off to a command, so it never fires on a tap
        // the reader did not explicitly confirm.
        if (!string.IsNullOrEmpty(request.DeepLink)
            && (!request.Confirmed || !NotificationDeepLink.IsAllowed(request.DeepLink)))
        {
            return ActivationStatus.Suppressed;
        }

        if (!NotificationPolicy.IsUrgent(request.Kind) && policy.IsQuietHour(now))
        {
            return ActivationStatus.Deferred;
        }

        var localNow = policy.HomeTimeZone is { } zone ? TimeZoneInfo.ConvertTime(now, zone) : now;
        var day = localNow.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var reference = NotificationVehicleReference.ForVin(request.VehicleId);
        var key = string.Concat(day, "|", request.Kind.ToString(), "|", reference);
        return claims.TryClaim(key, localNow) ? ActivationStatus.Allowed : ActivationStatus.Suppressed;
    }

    /// <summary>Drops the per-day claim latch, for example when settings are reset.</summary>
    public void Clear() => claims.Clear();
}

public static class NotificationDeepLink
{
    private static readonly Regex VehicleTarget = new(
        @"^[A-Za-z0-9_.-]{1,64}/(?:charge|charging|history|status)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsAllowed(string? deepLink)
    {
        if (string.IsNullOrWhiteSpace(deepLink)
            || !Uri.TryCreate(deepLink.Trim(), UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "hisingen", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || uri.Port >= 0)
        {
            return false;
        }

        if (ViewNavigation.TryParseDeepLink(deepLink.Trim(), out _, out _))
        {
            return true;
        }

        return string.Equals(uri.Host, "vehicle", StringComparison.OrdinalIgnoreCase)
            && VehicleTarget.IsMatch(uri.AbsolutePath.TrimStart('/'));
    }
}
