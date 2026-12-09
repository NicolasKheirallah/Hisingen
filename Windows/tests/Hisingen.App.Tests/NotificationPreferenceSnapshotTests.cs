using Hisingen.App.Views.Settings;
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
}
