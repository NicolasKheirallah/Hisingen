using System.Text.RegularExpressions;

namespace Hisingen.Persistence.Notifications;

/// <summary>What a caller knows before it asks a native host to post a banner.</summary>
public readonly record struct PublishIntent(
    NotificationDraft Draft,
    string DeepLink,
    bool Confirmed,
    DateTimeOffset? CreatedAt = null);

/// <summary>
/// The outcome of the publish gate. Only an allowed decision carries a typed activation, so a
/// deferred or suppressed banner cannot be turned into navigation by a later tap.
/// </summary>
public readonly record struct PublishDecision(
    ActivationStatus Status,
    NotificationKind Kind,
    string Title,
    string Body,
    ActivationRequest? Activation)
{
    public bool ShouldPost => Status == ActivationStatus.Allowed;
}

/// <summary>
/// Single gate between notification copy and native posting. The existing redactor controls how
/// much detail the reader sees; this adds the hard rule that coordinates, street addresses and
/// token-like strings never enter a payload regardless of that preference. The activation
/// authority stays the owner of staleness, quiet hours and the per-day claim, so a deferred or
/// refused banner never spends the claim.
/// </summary>
public sealed class NotificationPublishPolicy
{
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

    private readonly ActivationAuthority activation;

    public NotificationPublishPolicy(INotificationClaimStore? claims = null) =>
        activation = new ActivationAuthority(claims);

    /// <summary>
    /// Decides whether the banner may be posted and computes the exact body the native host is
    /// allowed to use. A muted car is suppressed before quiet hours or a daily claim. Quiet hours
    /// return Deferred so a host can schedule the alert for later; they do not create an activation
    /// and do not claim the day.
    /// </summary>
    public PublishDecision Evaluate(PublishIntent intent, NotificationPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var draft = intent.Draft;
        // Private details replace the whole body instead of merely masking identifiers. Location
        // and token-like strings are scrubbed even when the reader opted into the detailed banner.
        var body = policy.PrivateDetails
            ? PrivateBody(policy)
            : ScrubPayload(Redactor.Redact(draft, privateDetailsEnabled: false).Body);
        var title = ScrubPayload(draft.Title);

        if (policy.IsVehicleMuted(draft.VehicleId))
        {
            return Denied(ActivationStatus.Suppressed, draft.Kind, title, body);
        }

        if (!policy.IsEnabled(draft.Kind))
        {
            return Denied(ActivationStatus.Suppressed, draft.Kind, title, body);
        }

        var hasDeepLink = !string.IsNullOrEmpty(intent.DeepLink);
        var activationRequest = hasDeepLink ? BuildActivationRequest(intent) : null;
        if (hasDeepLink && activationRequest is null)
        {
            return Denied(ActivationStatus.Suppressed, draft.Kind, title, body);
        }

        if (!NotificationPolicy.IsUrgent(draft.Kind) && policy.IsQuietHour(now))
        {
            return Denied(ActivationStatus.Deferred, draft.Kind, title, body);
        }

        // No typed activation exists before an explicit confirmation. Plain banners carry no
        // deep link, so there is nothing to confirm and no navigation to hand to the host.
        var request = activationRequest ?? new ActivationRequest(
            draft.Kind, draft.VehicleId, string.Empty, intent.CreatedAt);

        var status = activation.Handle(request, policy, now);
        return new PublishDecision(status, draft.Kind, title, body,
            status == ActivationStatus.Allowed ? request : null);
    }

    /// <summary>
    /// The only place a deep-link activation is typed. An unconfirmed tap, category or launch
    /// argument produces no request at all, rather than a request that a later gate has to undo.
    /// </summary>
    public static ActivationRequest? BuildActivationRequest(PublishIntent intent) =>
        string.IsNullOrEmpty(intent.DeepLink) || !intent.Confirmed
            || !NotificationDeepLink.IsAllowed(intent.DeepLink)
            ? null
            : new ActivationRequest(intent.Draft.Kind, intent.Draft.VehicleId, intent.DeepLink,
                intent.CreatedAt, Confirmed: true);

    private static PublishDecision Denied(
        ActivationStatus status, NotificationKind kind, string title, string body) =>
        new(status, kind, title, body, null);

    private static string PrivateBody(NotificationPolicy policy)
    {
        var body = policy.PrivateDetailsBody?.Trim();
        return string.IsNullOrEmpty(body) ? "Open Hisingen for details." : body;
    }

    private static string ScrubPayload(string body)
    {
        var scrubbed = CoordinatePair.Replace(body, "[redacted]");
        scrubbed = LatLonLabel.Replace(scrubbed, "[redacted]");
        scrubbed = AddressLabel.Replace(scrubbed, "[redacted]");
        scrubbed = StreetAddress.Replace(scrubbed, "[redacted]");
        scrubbed = TokenLike.Replace(scrubbed, "[redacted]");
        return ExtraSpaces.Replace(scrubbed, " ").Trim();
    }
}
