using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>The cars the notification mute rows may name. Detached cars are already absent
    /// from the visible fleet, and no VIN is shown or stored in the notification payload.</summary>
    internal IReadOnlyList<FleetVehicle> NotificationVehicles =>
        providers?.Fleet.VisibleVehicles ?? [];

    internal bool IsNotificationMuted(string vin)
    {
        if (preferences is null || string.IsNullOrWhiteSpace(vin))
        {
            return false;
        }

        return preferences.Get(
            NotificationPreferenceDescriptors.VehicleMuted, PreferenceScope.Vehicle(vin));
    }

    /// <summary>Applies a mute change immediately: the publisher keeps the warning badge from
    /// including the car and the next publish reads the new policy through its probe.</summary>
    internal void SetNotificationMuted(string vin, bool muted)
    {
        if (preferences is null || string.IsNullOrWhiteSpace(vin))
        {
            return;
        }

        preferences.Set(NotificationPreferenceDescriptors.VehicleMuted, muted, PreferenceScope.Vehicle(vin));
        if (muted)
        {
            notifications?.ForgetWarning(vin);
        }

        RefreshNotificationWarningBadge();
    }

    /// <summary>Queries the live Windows permission state; registration failure is reported here
    /// for both packaged and unpackaged builds.</summary>
    internal NotificationPermissionState QueryNotificationPermission() =>
        notifications?.PermissionState() ?? NotificationPermissionState.RegistrationFailed;

    /// <summary>
    /// A registration failure is a shell notice in every build. The packaged startup path keeps
    /// its own notice; this one covers the unpackaged development and portable runs that would
    /// otherwise only discover the failure when a test banner never appeared.
    /// </summary>
    internal void ReportNotificationRegistrationFailure()
    {
        if (OAuthProtocolRegistration.HasPackagedIdentity())
        {
            return;
        }

        Enqueue(() => window?.ShowFailureNotice(
            Identifier("notification-registration", "notification registration"), Localized(
                "NotificationRegistrationUnavailable",
                "Windows notifications could not be registered. The app remains usable, but banner activation is unavailable.")));
    }

    /// <summary>
    /// Windows has no runtime prompt, so the request path registers again and reports the state.
    /// When banners remain blocked the system notification page is opened for the reader.
    /// </summary>
    internal async Task<NotificationPermissionState> RequestNotificationPermissionAsync()
    {
        if (notifications is null)
        {
            return NotificationPermissionState.RegistrationFailed;
        }

        var granted = notifications.RequestPermission();
        var state = notifications.PermissionState();
        if (!granted || !NotificationPermissionText.AllowsBanners(state))
        {
            try
            {
                await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));
            }
            catch (Exception exception)
            {
                StartupLog.Write("notification-permission-settings", exception);
            }
        }

        return state;
    }

    /// <summary>Re-paints the warning badge from the same policy snapshot the publisher uses.
    /// Turning the badge or the master switch off clears it at once.</summary>
    internal void RefreshNotificationWarningBadge()
    {
        if (notifications is null || preferences is null)
        {
            return;
        }

        try
        {
            notifications.ApplyWarningBadge(NotificationPreferences.Snapshot(preferences));
        }
        catch (Exception exception)
        {
            StartupLog.Write("notification-warning-badge-refresh", exception);
        }
    }

    internal nint NotificationWindowHandle
    {
        get
        {
            try
            {
                return window is null ? nint.Zero : WindowNative.GetWindowHandle(window);
            }
            catch (Exception exception)
            {
                StartupLog.Write("notification-window-handle", exception);
                return nint.Zero;
            }
        }
    }
}
