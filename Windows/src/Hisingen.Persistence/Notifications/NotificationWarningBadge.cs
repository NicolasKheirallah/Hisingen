namespace Hisingen.Persistence.Notifications;

/// <summary>
/// The pure paint rule for the optional Windows warning badge. It follows the notification master
/// switch (through <see cref="NotificationPolicy.AnyEventEnabled"/>), the warning-badge preference,
/// and the number of warning cars the publisher currently holds.
/// </summary>
public static class NotificationWarningBadgeGate
{
    public static bool ShouldShow(int warningVehicleCount, NotificationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return warningVehicleCount > 0 && policy.ShowWarningBadge && policy.AnyEventEnabled;
    }
}
