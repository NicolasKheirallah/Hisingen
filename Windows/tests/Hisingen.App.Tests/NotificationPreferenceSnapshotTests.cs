using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class NotificationPreferenceSnapshotTests
{
    [TestMethod]
    public void TomorrowPricesStaysEnabledInThePublisherSnapshotUntilMasterOff()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-notification-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            store.Set(SettingsPreferences.MasterNotifications, true);
            store.Set(NotificationPreferenceDescriptors.PlannerPricesPublished, true);
            Assert.IsTrue(NotificationPreferences.Snapshot(store).PlannerPricesPublished,
                "The deferred retry must still see the dedicated opt-in.");

            store.Set(SettingsPreferences.MasterNotifications, false);
            Assert.IsFalse(NotificationPreferences.Snapshot(store).PlannerPricesPublished,
                "The master switch clears the family in the snapshot.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }

    [TestMethod]
    public void NotificationsFeatureOffSuppressesEveryFamilyEvenWithMasterOn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-notification-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            store.Set(SettingsPreferences.MasterNotifications, true);
            store.Set(NotificationPreferenceDescriptors.PlannerPricesPublished, true);

            // Fresh installs carry the feature by default, so existing behavior is unchanged.
            var fresh = NotificationPreferences.Snapshot(store);
            Assert.IsTrue(fresh.ChargingStarted);
            Assert.IsTrue(fresh.ChargingComplete);
            Assert.IsTrue(fresh.PlannerPricesPublished);
            Assert.IsTrue(fresh.AnyEventEnabled);

            store.Set(PreferenceKeys.EnabledDataFeatures,
                [AppFeatures.Id(AppFeature.VehicleIdentity)]);
            var gated = NotificationPreferences.Snapshot(store);
            Assert.IsFalse(gated.ChargingStarted);
            Assert.IsFalse(gated.ChargingComplete);
            Assert.IsFalse(gated.LowBattery);
            Assert.IsFalse(gated.DailySummary);
            Assert.IsFalse(gated.PlannerPricesPublished);
            Assert.IsFalse(gated.AnyEventEnabled,
                "With the feature off the snapshot must read as a master-off snapshot.");

            store.Set(PreferenceKeys.EnabledDataFeatures,
                AppFeatures.DefaultEnabled.Select(AppFeatures.Id).ToArray());
            var restored = NotificationPreferences.Snapshot(store);
            Assert.IsTrue(restored.ChargingStarted);
            Assert.IsTrue(restored.PlannerPricesPublished);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }

    // Quiet hours are the observable seam: a banner that passes the family gate is
    // Deferred (never posted, never claims the day), while a gated-off family is
    // Suppressed before quiet hours are even consulted. No native manager is needed.
    private static readonly DateTimeOffset QuietNow = new(2026, 12, 10, 23, 0, 0, TimeSpan.Zero);

    private static readonly NotificationDraft TomorrowPricesDraft = new(
        NotificationKind.PlannerPricesPublished, "Tomorrow's prices", "Cheapest hour tomorrow",
        IsUrgent: false, "VIN-1");

    [TestMethod]
    public void TomorrowPricesFallbackIsSuppressedWhenNotificationsFeatureIsOff()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-notification-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            store.Set(SettingsPreferences.MasterNotifications, true);
            store.Set(NotificationPreferenceDescriptors.PlannerPricesPublished, true);
            store.Set(PreferenceKeys.EnabledDataFeatures,
                [AppFeatures.Id(AppFeature.VehicleIdentity)]);

            var gated = SnapshotInQuietHours(store);
            Assert.IsFalse(gated.PlannerPricesPublished,
                "Precondition: the feature gate already cleared the family in the snapshot.");

            // The fallback passes the raw master switch, which is on here.
            var decision = PublishPlannerPrices(gated, enabled: true, masterEnabled: true);

            Assert.AreEqual(ActivationStatus.Suppressed, decision.Status,
                "A raw master switch must not resurrect a feature-gated family, not even as a deferral.");
            Assert.IsFalse(decision.ShouldPost);
            Assert.IsNull(decision.Activation);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }

    [TestMethod]
    public void TomorrowPricesFallbackStillDefersInQuietHoursWhenEverythingIsOn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-notification-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            store.Set(SettingsPreferences.MasterNotifications, true);
            store.Set(NotificationPreferenceDescriptors.PlannerPricesPublished, true);

            var snapshot = SnapshotInQuietHours(store);
            Assert.IsTrue(snapshot.PlannerPricesPublished,
                "Precondition: feature, master and the dedicated toggle are all on.");

            var decision = PublishPlannerPrices(snapshot, enabled: true, masterEnabled: true);

            Assert.AreEqual(ActivationStatus.Deferred, decision.Status,
                "All-on must keep the existing quiet-hours defer path.");
            Assert.IsFalse(decision.ShouldPost);
            Assert.IsNull(decision.Activation);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }

    [TestMethod]
    public void TomorrowPricesCallerSwitchesCanOnlyNarrowAnEnabledSnapshot()
    {
        var toggleOff = PublishPlannerPrices(
            EnabledSnapshotInQuietHours(), enabled: false, masterEnabled: true);
        Assert.AreEqual(ActivationStatus.Suppressed, toggleOff.Status,
            "The dedicated toggle off must suppress, never defer.");

        var masterOff = PublishPlannerPrices(
            EnabledSnapshotInQuietHours(), enabled: true, masterEnabled: false);
        Assert.AreEqual(ActivationStatus.Suppressed, masterOff.Status,
            "The master switch off must suppress, never defer.");
    }

    private static NotificationPolicy SnapshotInQuietHours(PreferencesStore store)
    {
        var policy = NotificationPreferences.Snapshot(store);
        policy.QuietHours = true;
        policy.QuietHoursStartHour = 22;
        policy.QuietHoursEndHour = 7;
        return policy;
    }

    private static NotificationPolicy EnabledSnapshotInQuietHours() => new()
    {
        PlannerPricesPublished = true,
        QuietHours = true,
        QuietHoursStartHour = 22,
        QuietHoursEndHour = 7
    };

    private static PublishDecision PublishPlannerPrices(
        NotificationPolicy policy, bool enabled, bool masterEnabled)
    {
        using var publisher = new NativeNotificationPublisher(
            () => policy,
            new NotificationPublishPolicy(),
            static () => QuietNow,
            vehicleMuted: static _ => false,
            windowHandle: static () => nint.Zero);
        return publisher.PublishPlannerPrices(TomorrowPricesDraft, enabled, masterEnabled);
    }
}
