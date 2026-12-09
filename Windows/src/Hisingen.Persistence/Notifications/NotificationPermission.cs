namespace Hisingen.Persistence.Notifications;

/// <summary>What the host can prove about Windows notification permission.</summary>
public enum NotificationPermissionState
{
    Enabled,
    DisabledForApplication,
    DisabledForUser,
    DisabledByGroupPolicy,
    DisabledByManifest,
    Unsupported,
    RegistrationFailed,
    QueryFailed
}

/// <summary>Stable wording for the permission line, independent of the WinUI projection.</summary>
public static class NotificationPermissionText
{
    public static bool AllowsBanners(NotificationPermissionState state) => state == NotificationPermissionState.Enabled;

    public static string Describe(NotificationPermissionState state) => state switch
    {
        NotificationPermissionState.Enabled => "Windows notifications are enabled.",
        NotificationPermissionState.DisabledForApplication => "Windows notifications are turned off for Hisingen.",
        NotificationPermissionState.DisabledForUser => "Windows notifications are turned off for this user.",
        NotificationPermissionState.DisabledByGroupPolicy => "Windows notifications are blocked by Group Policy.",
        NotificationPermissionState.DisabledByManifest => "Windows notifications are blocked by the app manifest.",
        NotificationPermissionState.Unsupported => "This Windows build does not support app notifications.",
        NotificationPermissionState.RegistrationFailed =>
            "Hisingen could not register for notifications. Banners and quick actions are unavailable.",
        _ => "The notification permission state could not be read. Open Windows notification settings."
    };
}
