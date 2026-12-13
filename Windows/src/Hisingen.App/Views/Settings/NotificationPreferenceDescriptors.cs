using Hisingen.Persistence.Preferences;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Notification preferences that live outside the shared settings descriptor file. The mute
/// choice is stored in the vehicle partition, so the existing per-vehicle erase list removes it
/// with the car; the key carries no value on its own.
/// </summary>
public static class NotificationPreferenceDescriptors
{
    public static readonly PreferenceDescriptor<bool> VehicleMuted =
        new("muted_vehicle_vins_v1", false, value => value, transferable: false, nonSecretIdentityKey: true);

    /// <summary>
    /// The planner's "tomorrow's prices" notice. Off by default in the source; the producer checks
    /// this switch and the master consent before it creates a draft.
    /// </summary>
    public static readonly PreferenceDescriptor<bool> PlannerPricesPublished =
        new("notify_planner_prices_published", false, value => value, transferable: true);
}
