namespace Hisingen.Persistence.Notifications;

/// <summary>The quick action a toast button asked for.</summary>
public enum NotificationQuickAction
{
    Body,
    Open,
    Dismiss
}

/// <summary>
/// Rebuilds a typed activation from shell arguments. The notification payload carries only the
/// opaque vehicle reference, kind and a destination. A button press is an explicit confirmation;
/// a body tap stays a hint unless the same process already held a confirmed activation. A dismiss
/// never opens the app and never becomes navigation.
/// </summary>
public static class NotificationActivationRouter
{
    public const string OpenAction = "open";
    public const string DismissAction = "dismiss";

    public static NotificationQuickAction ParseAction(string? value) => value switch
    {
        OpenAction => NotificationQuickAction.Open,
        DismissAction => NotificationQuickAction.Dismiss,
        _ => NotificationQuickAction.Body
    };

    /// <summary>
    /// Resolves one invocation, or null when the action was a dismiss. The caller supplies the
    /// in-memory activation only when this process still held it; a cold start has none.
    /// </summary>
    public static ActivationRequest? Resolve(
        NotificationQuickAction action,
        NotificationKind? kind,
        string? vehicleReference,
        string? destination,
        ActivationRequest? inMemory,
        DateTimeOffset now)
    {
        if (action == NotificationQuickAction.Dismiss)
        {
            return null;
        }

        var allowedDestination = NotificationDeepLink.IsAllowed(destination) ? destination : null;
        if (action == NotificationQuickAction.Open)
        {
            var selected = inMemory ?? new ActivationRequest(
                kind ?? NotificationKind.StaleTelemetry,
                string.Empty,
                allowedDestination ?? string.Empty,
                now,
                Confirmed: true,
                VehicleReference: vehicleReference ?? string.Empty);
            return selected with
            {
                DeepLink = allowedDestination ?? string.Empty,
                Confirmed = true,
                VehicleReference = string.IsNullOrWhiteSpace(selected.VehicleReference)
                    ? vehicleReference ?? string.Empty
                    : selected.VehicleReference
            };
        }

        // A body tap on a banner that was published as a confirmed navigation keeps that
        // confirmation only while the process still holds the activation. On a cold start the
        // generic destination argument is metadata and must never be promoted to navigation.
        if (inMemory is { Confirmed: true } confirmed
            && NotificationDeepLink.IsAllowed(confirmed.DeepLink))
        {
            return confirmed;
        }

        return new ActivationRequest(
            kind ?? inMemory?.Kind ?? NotificationKind.StaleTelemetry,
            inMemory?.VehicleId ?? string.Empty,
            string.Empty,
            inMemory?.CreatedAt ?? now,
            Confirmed: false,
            VehicleReference: inMemory is { VehicleReference.Length: > 0 } held
                ? held.VehicleReference
                : vehicleReference ?? string.Empty);
    }
}
