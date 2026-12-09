using Hisingen.Persistence.Commands;

namespace Hisingen.Persistence.Notifications;

/// <summary>The quick action a toast button asked for.</summary>
public enum NotificationQuickAction
{
    Body,
    Open,
    Dismiss,
    Lock,
    Unlock,
    StartClimate,
    ResumeChargeSchedule,
    Mute
}

/// <summary>One button on a banner, with its stable token and resource-backed label.</summary>
public sealed record NotificationActionButton(
    string Action,
    string LabelKey,
    string FallbackLabel);

/// <summary>
/// The quick actions each banner family offers. The set mirrors the macOS categories without
/// offering a command the source app does not: security notices can lock, unlock, start climate
/// and mute; a charging interruption can resume the schedule and mute; every other vehicle notice
/// can be muted. Price and daily-summary banners are not vehicle-scoped, so they carry no mute.
/// </summary>
public static class NotificationActionCatalog
{
    private static readonly NotificationActionButton Lock =
        new(NotificationActivationRouter.LockAction, "Notification.Action.Lock", "Lock");
    private static readonly NotificationActionButton Unlock =
        new(NotificationActivationRouter.UnlockAction, "Notification.Action.Unlock", "Unlock");
    private static readonly NotificationActionButton Climate =
        new(NotificationActivationRouter.StartClimateAction, "Notification.Action.StartClimate",
            "Start climate");
    private static readonly NotificationActionButton Resume =
        new(NotificationActivationRouter.ResumeScheduleAction, "Notification.Action.ResumeSchedule",
            "Resume schedule");
    private static readonly NotificationActionButton Mute =
        new(NotificationActivationRouter.MuteAction, "Notification.Action.Mute", "Mute this vehicle");

    public static IReadOnlyList<NotificationActionButton> For(NotificationKind kind) => kind switch
    {
        NotificationKind.EveningUnlocked
            or NotificationKind.OpeningsLeftOpen
            or NotificationKind.RainWithWindows => [Lock, Unlock, Climate, Mute],
        NotificationKind.ChargingProblem => [Resume, Mute],
        NotificationKind.DailySummary
            or NotificationKind.PriceAlert
            or NotificationKind.PlannerPricesPublished => [],
        _ => [Mute]
    };
}

/// <summary>The shared command each command-shaped quick action resolves to.</summary>
public static class NotificationActionCommand
{
    public static CommandCase? For(NotificationQuickAction action) => action switch
    {
        NotificationQuickAction.Lock => CommandCase.Lock,
        NotificationQuickAction.Unlock => CommandCase.Unlock,
        NotificationQuickAction.StartClimate => CommandCase.StartClimate,
        NotificationQuickAction.ResumeChargeSchedule => CommandCase.StartChargingOverride,
        _ => null
    };

    public static bool IsMute(NotificationQuickAction action) =>
        action == NotificationQuickAction.Mute;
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
    public const string LockAction = "lock";
    public const string UnlockAction = "unlock";
    public const string StartClimateAction = "start-climate";
    public const string ResumeScheduleAction = "resume-schedule";
    public const string MuteAction = "mute-vehicle";

    public static NotificationQuickAction ParseAction(string? value) => value switch
    {
        OpenAction => NotificationQuickAction.Open,
        DismissAction => NotificationQuickAction.Dismiss,
        LockAction => NotificationQuickAction.Lock,
        UnlockAction => NotificationQuickAction.Unlock,
        StartClimateAction => NotificationQuickAction.StartClimate,
        ResumeScheduleAction => NotificationQuickAction.ResumeChargeSchedule,
        MuteAction => NotificationQuickAction.Mute,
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

        if (action is NotificationQuickAction.Lock or NotificationQuickAction.Unlock
            or NotificationQuickAction.StartClimate or NotificationQuickAction.ResumeChargeSchedule
            or NotificationQuickAction.Mute)
        {
            // The button itself is the explicit confirmation. The app still resolves the opaque
            // reference and the shared authority still checks consent, capability and grant.
            return new ActivationRequest(
                kind ?? inMemory?.Kind ?? NotificationKind.StaleTelemetry,
                inMemory?.VehicleId ?? string.Empty,
                string.Empty,
                inMemory?.CreatedAt ?? now,
                Confirmed: true,
                VehicleReference: inMemory is { VehicleReference.Length: > 0 } held
                    ? held.VehicleReference
                    : vehicleReference ?? string.Empty,
                QuickAction: action);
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
            VehicleReference: inMemory is { VehicleReference.Length: > 0 } heldReference
                ? heldReference.VehicleReference
                : vehicleReference ?? string.Empty);
    }
}
