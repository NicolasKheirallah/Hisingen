import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

/// A setting that no longer decodes reads as empty, and the reader's next edit replaces it. The
/// original bytes have to outlive that edit.
@MainActor
struct UnreadableSettingTests {
    private static let damaged = Data("{\"not\": \"a list\"}".utf8)

    private static let settings: [(key: String, readThenSave: @MainActor (PreferencesStore) -> Bool)] = [
        (PreferencesStore.scheduledCommandsKey, { store in
            let isEmpty = store.scheduledCommands.isEmpty
            store.scheduledCommands = [ScheduledCommand(hour: 7, minute: 0, command: .lock)]
            return isEmpty
        }),
        (PreferencesStore.locationTriggersKey, { store in
            let isEmpty = store.locationTriggers.isEmpty
            store.locationTriggers = []
            return isEmpty
        }),
        (PreferencesStore.conditionTriggersKey, { store in
            let isEmpty = store.conditionTriggers.isEmpty
            store.conditionTriggers = []
            return isEmpty
        }),
        (PreferencesStore.commandRoutinesKey, { store in
            let isEmpty = store.commandRoutines.isEmpty
            store.commandRoutines = []
            return isEmpty
        }),
        ("global_hotkeys_v1", { store in
            let isDefault = store.globalHotkeys == .default
            store.globalHotkeys = .default
            return isDefault
        })
    ]

    @Test(arguments: ["scheduled_commands_v1", "location_triggers_v1", "condition_triggers_v1",
                      "command_routines_v1", "global_hotkeys_v1"])
    func theOriginalBytesSurviveTheNextEdit(_ key: String) throws {
        let scoped = ScopedPreferences(label: "unreadable-setting")
        let setting = try #require(Self.settings.first { $0.key == key })
        // A string is unreadable for every one of these, whether it holds a list or an object.
        let original = Data("\"damaged\"".utf8)
        scoped.defaults.set(original, forKey: key)

        #expect(setting.readThenSave(scoped.store), "an unreadable value reads as the fallback")
        #expect(scoped.defaults.data(forKey: key) != original, "the edit replaces the stored value")
        #expect(scoped.defaults.data(forKey: PreferencesStore.unreadableCopyKey(for: key)) == original)
    }

    @Test
    func aReadableSettingLeavesNoCopy() {
        let scoped = ScopedPreferences(label: "readable-setting")
        scoped.store.scheduledCommands = [ScheduledCommand(hour: 7, minute: 0, command: .lock)]
        #expect(scoped.store.scheduledCommands.count == 1)
        let copyKey = PreferencesStore.unreadableCopyKey(for: PreferencesStore.scheduledCommandsKey)
        #expect(scoped.defaults.object(forKey: copyKey) == nil)
    }

    /// The copy can hold a saved place or a car, so it stays out of an exported file and goes when
    /// the reader resets everything.
    @Test
    func theCopyIsNotExportedAndIsRemovedByAFullReset() throws {
        let scoped = ScopedPreferences(label: "unreadable-reset")
        let key = PreferencesStore.locationTriggersKey
        let copyKey = PreferencesStore.unreadableCopyKey(for: key)
        scoped.defaults.set(Self.damaged, forKey: key)
        #expect(scoped.store.locationTriggers.isEmpty)
        #expect(scoped.defaults.data(forKey: copyKey) == Self.damaged)

        let exported = try PropertyListSerialization.propertyList(
            from: scoped.store.exportSettingsPropertyList(), format: nil) as? [String: Any]
        #expect(exported?[copyKey] == nil)

        scoped.store.resetAllSettings()
        #expect(scoped.defaults.object(forKey: copyKey) == nil)
    }
}
