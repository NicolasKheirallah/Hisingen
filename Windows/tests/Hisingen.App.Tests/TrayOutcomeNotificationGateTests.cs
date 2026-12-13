using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The tray outcome banner follows the same notification snapshot as every other banner:
/// the Notifications feature gate and the master switch fold into the snapshot families,
/// so a feature-off reader gets no tray banner even with the raw master switch on, and the
/// private-details choice comes from the snapshot rather than a hardcoded scrub.
/// </summary>
[TestClass]
public sealed class TrayOutcomeNotificationGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void NotificationsFeatureOffSuppressesTheTrayOutcomeEvenWithMasterOn()
    {
        WithStore(store =>
        {
            store.Set(SettingsPreferences.MasterNotifications, true);
            store.Set(PreferenceKeys.EnabledDataFeatures,
                [AppFeatures.Id(AppFeature.VehicleIdentity)]);

            var snapshot = NotificationPreferences.Snapshot(store);

            Assert.IsFalse(snapshot.AnyEventEnabled,
                "Precondition: the feature gate reads as master-off in the snapshot.");
            Assert.IsFalse(App.ShouldPostTrayOutcome(snapshot, Now));
        });
    }

    [TestMethod]
    public void MasterOffSuppressesTheTrayOutcome()
    {
        WithStore(store =>
        {
            store.Set(SettingsPreferences.MasterNotifications, false);

            var snapshot = NotificationPreferences.Snapshot(store);

            Assert.IsFalse(App.ShouldPostTrayOutcome(snapshot, Now));
        });
    }

    [TestMethod]
    public void TrayOutcomePostsOutsideQuietHoursAndNotInsideThem()
    {
        var policy = new NotificationPolicy
        {
            QuietHours = true,
            QuietHoursStartHour = 22,
            QuietHoursEndHour = 7
        };

        Assert.IsTrue(App.ShouldPostTrayOutcome(policy, Now));
        Assert.IsFalse(App.ShouldPostTrayOutcome(policy,
            new DateTimeOffset(2026, 12, 10, 23, 0, 0, TimeSpan.Zero)));
    }

    [TestMethod]
    public void PrivateDetailsComeFromTheSnapshotNotAHardcodedScrub()
    {
        const string text = "Command sent for VIN-12345 at 57.7000, 11.9000";

        var scrubbed = App.TrayOutcomeBody(
            new NotificationPolicy { PrivateDetails = true }, "Hisingen", text, "VIN-12345");
        Assert.IsFalse(scrubbed.Contains("57.7000", StringComparison.Ordinal),
            "Private details on must scrub the coordinates.");
        Assert.IsFalse(scrubbed.Contains("VIN-12345", StringComparison.Ordinal),
            "Private details on must mask the vehicle id.");

        var detailed = App.TrayOutcomeBody(
            new NotificationPolicy { PrivateDetails = false }, "Hisingen", text, "VIN-12345");
        Assert.AreEqual(text, detailed,
            "Private details off keeps the reader's chosen detail level.");
    }

    private static void WithStore(Action<PreferencesStore> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-tray-outcome-{Guid.NewGuid():N}.sqlite3");
        try
        {
            body(new PreferencesStore(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }
}
