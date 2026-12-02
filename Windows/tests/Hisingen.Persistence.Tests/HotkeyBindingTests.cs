using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Covers the stored side of editable shortcuts: coercion, persistence and transfer.
/// Win32 registration belongs to the app layer and is not simulated here.</summary>
[TestClass]
public sealed class HotkeyBindingTests
{
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-hotkey-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private static PreferenceDescriptor<string> Descriptor(HotkeyAction action) =>
        new(HotkeyBindings.PreferenceKey(action), HotkeyBindings.DefaultText(action),
            value => HotkeyBindings.Normalize(value, action), transferable: true);

    [TestMethod]
    public void ShortcutIsCoercedBeforeItIsStored()
    {
        var descriptor = Descriptor(HotkeyAction.Refresh);
        var store = new PreferencesStore(filePath);

        store.Set(descriptor, "shift+alt+ctrl+r");
        Assert.AreEqual("Ctrl+Alt+Shift+R", store.Get(descriptor));

        store.Set(descriptor, "R");
        Assert.AreEqual(HotkeyBindings.DefaultText(HotkeyAction.Refresh), store.Get(descriptor));

        store.Set(descriptor, "Ctrl+Alt+1");
        Assert.AreEqual(HotkeyBindings.DefaultText(HotkeyAction.Refresh), store.Get(descriptor));
    }

    [TestMethod]
    public void ShortcutSurvivesAReopenedStore()
    {
        var descriptor = Descriptor(HotkeyAction.Settings);
        new PreferencesStore(filePath).Set(descriptor, "Win+S");

        var reopened = new PreferencesStore(filePath);
        Assert.AreEqual("Win+S", reopened.Get(descriptor));
        Assert.IsFalse(CredentialKeyDetector.IsCredentialKey(descriptor.Key));
    }

    [TestMethod]
    public void ShortcutsTravelWithoutCredentialShapedKeys()
    {
        var key = HotkeyBindings.PreferenceKey(HotkeyAction.Panel);
        var stored = new Dictionary<string, string>(StringComparer.Ordinal) { [key] = "Ctrl+Alt+P" };

        var archive = SettingsTransfer.Export(stored);
        var imported = SettingsTransfer.Import(archive);
        Assert.AreEqual("Ctrl+Alt+P", imported[key]);

        // A credential-shaped key rejects the whole archive rather than being quietly applied.
        Assert.ThrowsExactly<InvalidDataException>(
            () => SettingsTransfer.Import("{\"hotkey_action_token\":\"x\"}"));
    }
}
