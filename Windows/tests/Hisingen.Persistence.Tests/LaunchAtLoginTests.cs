using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class LaunchAtLoginTests
{
    private const string ExecutablePath = @"C:\Program Files\Hisingen\Hisingen.exe";
    private const string ExpectedCommand = "\"C:\\Program Files\\Hisingen\\Hisingen.exe\"";
    private const string StaleCommand = "\"C:\\Old\\Hisingen.exe\"";

    private string filePath = null!;
    private PreferencesStore preferences = null!;
    private FakeStartupRegistry registry = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-launch-test-{Guid.NewGuid():N}.sqlite3");
        preferences = new PreferencesStore(filePath);
        registry = new FakeStartupRegistry();
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void EnableWritesQuotedPathAndRecordsPreference()
    {
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);

        var result = controller.SetEnabled(true);

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.IsEnabled);
        Assert.IsNull(result.FailureReason);
        Assert.AreEqual(ExpectedCommand, registry.Value);
        Assert.IsTrue(controller.IsEnabled);
        Assert.IsTrue(preferences.Get(PreferenceKeys.LaunchAtLogin));
    }

    [TestMethod]
    public void DisableRemovesEntryAndRecordsPreference()
    {
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);
        controller.SetEnabled(true);

        var result = controller.SetEnabled(false);

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.IsEnabled);
        Assert.IsNull(registry.Value);
        Assert.IsFalse(controller.IsEnabled);
        Assert.IsFalse(preferences.Get(PreferenceKeys.LaunchAtLogin));
    }

    [TestMethod]
    public void DisableWhenAbsentSucceeds()
    {
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);

        var result = controller.SetEnabled(false);

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(preferences.Get(PreferenceKeys.LaunchAtLogin));
    }

    [TestMethod]
    public void ReconcileRepairsStalePath()
    {
        registry.Value = StaleCommand;
        preferences.Set(PreferenceKeys.LaunchAtLogin, true);
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);

        var result = controller.Reconcile();

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(ExpectedCommand, registry.Value);
        Assert.IsTrue(controller.IsEnabled);
    }

    [TestMethod]
    public void ReconcileRegistersWhenIntentIsOnAndEntryIsMissing()
    {
        preferences.Set(PreferenceKeys.LaunchAtLogin, true);
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);

        var result = controller.Reconcile();

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(ExpectedCommand, registry.Value);
    }

    [TestMethod]
    public void ReconcileAdoptsExistingEntryWhenPreferenceIsOff()
    {
        registry.Value = ExpectedCommand;
        preferences.Set(PreferenceKeys.LaunchAtLogin, false);
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);

        var result = controller.Reconcile();

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.IsEnabled);
        Assert.IsTrue(preferences.Get(PreferenceKeys.LaunchAtLogin));
        Assert.AreEqual(ExpectedCommand, registry.Value);
    }

    [TestMethod]
    public void ReconcileLeavesOffStateAlone()
    {
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);

        var result = controller.Reconcile();

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.IsEnabled);
        Assert.IsNull(registry.Value);
        Assert.IsFalse(preferences.Get(PreferenceKeys.LaunchAtLogin));
    }

    [TestMethod]
    public void WriteFailureReportsAndKeepsPreferenceMatchingRegistry()
    {
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);
        registry.FailWrites = true;

        var result = controller.SetEnabled(true);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.IsEnabled);
        Assert.IsNotNull(result.FailureReason);
        Assert.IsNull(registry.Value);
        Assert.IsFalse(preferences.Get(PreferenceKeys.LaunchAtLogin));
    }

    [TestMethod]
    public void DeleteFailureReportsAndKeepsPreferenceMatchingRegistry()
    {
        registry.Value = ExpectedCommand;
        preferences.Set(PreferenceKeys.LaunchAtLogin, true);
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);
        registry.FailDeletes = true;

        var result = controller.SetEnabled(false);

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.IsEnabled);
        Assert.IsNotNull(result.FailureReason);
        Assert.IsTrue(preferences.Get(PreferenceKeys.LaunchAtLogin));
    }

    [TestMethod]
    public void UnreadableRegistryDoesNotClearStoredIntent()
    {
        preferences.Set(PreferenceKeys.LaunchAtLogin, true);
        var controller = new LaunchAtLoginController(registry, preferences, ExecutablePath);
        registry.FailReads = true;

        var result = controller.Reconcile();

        Assert.IsFalse(result.Succeeded);
        Assert.IsNotNull(result.FailureReason);
        Assert.IsTrue(preferences.Get(PreferenceKeys.LaunchAtLogin));
        Assert.IsFalse(controller.IsEnabled);
    }

    [TestMethod]
    public void RejectsPathThatCannotBeQuoted()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => new LaunchAtLoginController(registry, preferences, "C:\\bad\"path.exe"));
    }

    private sealed class FakeStartupRegistry : IStartupRegistry
    {
        public string? Value { get; set; }

        public bool FailReads { get; set; }

        public bool FailWrites { get; set; }

        public bool FailDeletes { get; set; }

        public string? GetRunValue(string name)
        {
            if (FailReads)
            {
                throw new IOException("Simulated read failure.");
            }

            return Value;
        }

        public void SetRunValue(string name, string command)
        {
            if (FailWrites)
            {
                throw new UnauthorizedAccessException("Simulated write failure.");
            }

            Value = command;
        }

        public void DeleteRunValue(string name)
        {
            if (FailDeletes)
            {
                throw new IOException("Simulated delete failure.");
            }

            Value = null;
        }
    }
}
