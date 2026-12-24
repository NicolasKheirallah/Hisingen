import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsHistoryTests {
    private let scoped = ScopedPreferences(label: "SettingsHistory")
    private var store: PreferencesStore { scoped.store }
    private let start = Date(timeIntervalSince1970: 1_780_000_000)

    @Test func aChangeIsNamedAndCanBeTakenBack() throws {
        let history = store.settingsHistory
        #expect(!store.notifyDailySummary)
        store.notifyDailySummary = true
        history.record(on: .notifications, now: start)

        let change = try #require(history.changes.first)
        #expect(change.names == [L10n.text("Daily summary")])
        #expect(history.canUndo(change))
        #expect(history.undo(change.id, preferences: store))
        #expect(!store.notifyDailySummary)
        #expect(history.changes.isEmpty)
        #expect(history.replacements == 1)
    }

    @Test func aPresetIsOneChange() throws {
        store.settingsHistory.synchronize()
        store.applyAlertPreset(.essential)
        store.settingsHistory.record(on: .notifications, now: start)
        #expect(store.settingsHistory.changes.count == 1)
        #expect(try #require(store.settingsHistory.changes.first).names.count > 3)
        store.settingsHistory.undo(store.settingsHistory.changes[0].id, preferences: store)
        #expect(store.notifyClimateChanges)
    }

    @Test func typingIsOneChangeAndComingBackIsNone() {
        let history = store.settingsHistory
        store.slowChargingWatts = 3_000
        history.record(on: .notifications, now: start)
        store.slowChargingWatts = 3_500
        history.record(on: .notifications, now: start.addingTimeInterval(3))
        #expect(history.changes.count == 1)
        store.slowChargingWatts = 4_000
        history.record(on: .notifications, now: start.addingTimeInterval(60))
        #expect(history.changes.count == 2)
        store.slowChargingWatts = 3_500
        history.record(on: .notifications, now: start.addingTimeInterval(62))
        #expect(history.changes.count == 1)
    }

    @Test func aNewerChoiceForTheSameSettingBlocksTheOlderUndo() throws {
        let history = store.settingsHistory
        store.slowChargingMinutes = 20
        history.record(on: .notifications, now: start)
        store.slowChargingMinutes = 40
        history.record(on: .notifications, now: start.addingTimeInterval(300))
        let older = try #require(history.changes.last)
        #expect(!history.canUndo(older))
        #expect(!history.undo(older.id, preferences: store))
        #expect(store.slowChargingMinutes == 40)
    }

    @Test func changesMadeElsewhereAreNotTheReadersToUndo() {
        let history = store.settingsHistory
        store.notifySounds = false
        history.synchronize()
        history.record(on: .notifications, now: start)
        #expect(history.changes.isEmpty)
    }

    @Test func theCatalogKnowsWhatDiffersFromANewInstall() {
        for section in SettingsSection.allCases {
            #expect(SettingsCatalog.changedNames(in: section, preferences: store).isEmpty, "\(section) starts out changed")
        }
        store.notifyDailySummary = true
        #expect(SettingsCatalog.changedNames(in: .notifications, preferences: store) == [L10n.text("Daily summary")])
        // Writing the default back is not a difference.
        store.notifyDailySummary = false
        #expect(SettingsCatalog.changedNames(in: .notifications, preferences: store).isEmpty)
    }

    @Test func resettingOneSectionLeavesTheOthers() {
        store.notifyDailySummary = true
        store.privacyRedactionEnabled = true
        store.settingsHistory.replace(on: .notifications) { SettingsCatalog.reset(.notifications, preferences: store) }
        #expect(!store.notifyDailySummary)
        #expect(store.privacyRedactionEnabled)
        store.settingsHistory.undo(store.settingsHistory.changes[0].id, preferences: store)
        #expect(store.notifyDailySummary)
    }

    @Test func aRuleActionCanBeUndoneWithoutTouchingItsRule() throws {
        let trigger = ConditionTrigger(event: .chargingStopped, command: .lock)
        store.conditionTriggers = [trigger]
        store.ruleEffects = [trigger.id.uuidString: .notify]
        let history = store.settingsHistory
        history.synchronize()

        store.ruleEffects = [:]
        history.record(on: .automation, now: start)
        let change = try #require(history.changes.first)
        #expect(change.names == [L10n.text("Action")])
        #expect(history.undo(change.id, preferences: store))
        #expect(store.ruleEffects[trigger.id.uuidString] == .notify)
        #expect(store.conditionTriggers == [trigger])
    }

    @Test func resettingAutomationDropsRuleActionsAndUndoBringsThemBack() throws {
        let trigger = ConditionTrigger(event: .chargingStopped, command: .lock)
        store.conditionTriggers = [trigger]
        store.ruleEffects = [trigger.id.uuidString: .notify]
        let history = store.settingsHistory
        history.synchronize()

        history.replace(on: .automation) { SettingsCatalog.reset(.automations, preferences: store) }
        #expect(store.conditionTriggers.isEmpty)
        #expect(store.ruleEffects.isEmpty)
        let change = try #require(history.changes.first)
        #expect(history.undo(change.id, preferences: store))
        #expect(store.conditionTriggers == [trigger])
        #expect(store.ruleEffects[trigger.id.uuidString] == .notify)
    }

    @Test func removingARuleAlsoRemovesItsActionAsOneChange() throws {
        let trigger = ConditionTrigger(event: .chargingStopped, command: .lock)
        store.conditionTriggers = [trigger]
        store.ruleEffects = [trigger.id.uuidString: .notify]
        let history = store.settingsHistory
        history.synchronize()

        store.conditionTriggers = []
        store.pruneRuleEffects()
        history.record(on: .automation, now: start)
        #expect(history.changes.count == 1)
        let change = try #require(history.changes.first)
        #expect(history.undo(change.id, preferences: store))
        #expect(store.conditionTriggers == [trigger])
        #expect(store.ruleEffects[trigger.id.uuidString] == .notify)
    }

    @Test func theCatalogHasOneRowPerKeyAndEveryPageIsReal() {
        #expect(Set(SettingsCatalog.items.map(\.key)).count == SettingsCatalog.items.count)
        // The Touch ID check is a safeguard, so no reset, import or undo may touch it.
        #expect(SettingsCatalog.item(for: "require_biometrics_for_remote_controls") == nil)
    }

    @Test func theImportPreviewListsExactlyWhatChanges() throws {
        let other = ScopedPreferences(label: "SettingsHistoryOther")
        other.store.notifyDailySummary = true
        other.store.slowChargingWatts = 5_000
        let file = try other.store.exportSettingsPropertyList()

        let preview = try store.previewSettingsImport(file)
        #expect(preview.map(\.section) == [.notifications])
        #expect(preview.first?.names.count == 2)
        try store.importSettingsPropertyList(file)
        #expect(try store.previewSettingsImport(file).isEmpty)
        #expect(store.notifyDailySummary)
    }

    @Test func importedAutomationsArriveOffAndWithoutACar() throws {
        let other = ScopedPreferences(label: "SettingsHistoryRules")
        other.store.scheduledCommands = [
            ScheduledCommand(hour: 7, minute: 0, weekdays: [2], command: .lock, isEnabled: true, targetVIN: "YSMTEST")
        ]
        try store.importSettingsPropertyList(other.store.exportSettingsPropertyList())
        let rule = try #require(store.scheduledCommands.first)
        #expect(!rule.isEnabled)
        #expect(rule.targetVIN == nil)
    }

    @Test func aFileAddsAutomationsAndLeavesTheRunningOneAlone() throws {
        let running = ScheduledCommand(hour: 6, minute: 30, weekdays: [3], command: .lock, isEnabled: true, targetVIN: "YSMTEST")
        store.scheduledCommands = [running]
        let other = ScopedPreferences(label: "SettingsHistoryAdds")
        other.store.scheduledCommands = [ScheduledCommand(hour: 7, minute: 0, weekdays: [2], command: .lock)]
        let file = try other.store.exportSettingsPropertyList()
        try store.importSettingsPropertyList(file)
        #expect(store.scheduledCommands.count == 2)
        #expect(store.scheduledCommands.first { $0.id == running.id }?.isEnabled == true)
        #expect(try store.previewSettingsImport(file).isEmpty)
    }

    @Test func aFileFromAnotherVersionKeepsWhatThisOneKnows() throws {
        let file = try PropertyListSerialization.data(fromPropertyList: [
            "notify_daily_summary": true, PreferencesStore.chargingOverstayRulesKey: Data("[]".utf8), "from_the_future": 4
        ], format: .xml, options: 0)
        try store.importSettingsPropertyList(file)
        #expect(store.notifyDailySummary)
        #expect(store.d.object(forKey: "from_the_future") == nil)
        let foreign = try PropertyListSerialization.data(fromPropertyList: ["some_other_app": true], format: .xml, options: 0)
        #expect(throws: PreferencesStore.SettingsTransferError.self) { try store.previewSettingsImport(foreign) }
    }

    @Test func aFileLeavesAloneWhatItsVersionDidNotKnow() throws {
        // A file from before files said what they cover.
        store.notifySounds = false
        let old = try PropertyListSerialization.data(fromPropertyList: ["notify_daily_summary": true], format: .xml, options: 0)
        #expect(try store.previewSettingsImport(old).first?.names == [L10n.text("Daily summary")])
        try store.importSettingsPropertyList(old)
        #expect(store.notifyDailySummary)
        #expect(!store.notifySounds)

        // One that covers the sound setting and leaves it out had it at its default.
        let current = try PropertyListSerialization.data(
            fromPropertyList: ["hisingen_settings_covered": ["notify_sounds"]], format: .xml, options: 0)
        try store.importSettingsPropertyList(current)
        #expect(store.notifySounds)
        #expect(store.notifyDailySummary)
        #expect(store.d.object(forKey: "hisingen_settings_covered") == nil)
    }

    @Test func aFileFromAMacWithEverythingAtItsDefaultCountsAsSettings() throws {
        store.notifyDailySummary = true
        try store.importSettingsPropertyList(ScopedPreferences(label: "SettingsHistoryPlain").store.exportSettingsPropertyList())
        #expect(!store.notifyDailySummary)
    }

    @Test func aChoiceMadeOnThePanelIsNotUndoneWithTheNextOne() throws {
        let history = store.settingsHistory
        store.compactNowSummary = true
        // What Settings does when it opens.
        history.synchronize()
        store.historySampleRetentionDays = 30
        history.record(on: .localData, now: start)
        let change = try #require(history.changes.first)
        #expect(change.names == [L10n.text("Keep detailed readings for")])
        #expect(history.undo(change.id, preferences: store))
        #expect(store.historySampleRetentionDays == 90)
        #expect(store.compactNowSummary)
    }

    @Test func resettingAPageKeepsWhatWasTypedAboutTheCar() {
        store.setVehicleNickname("Winter car", for: "YSMTEST")
        store.setMuted(true, for: "YSMTEST")
        let section = SettingsDestination.garage.section
        #expect(SettingsCatalog.changedNames(in: section, preferences: store) == [L10n.text("Mute alerts")])
        SettingsCatalog.reset(section, preferences: store)
        #expect(!store.isMuted(vin: "YSMTEST"))
        #expect(store.vehicleNickname(for: "YSMTEST") == "Winter car")
    }

    @Test func onlyTheTickedPagesAreImported() throws {
        let other = ScopedPreferences(label: "SettingsHistoryPages")
        other.store.notifyDailySummary = true
        other.store.privacyRedactionEnabled = true
        let file = try other.store.exportSettingsPropertyList()
        let privacy = SettingsDestination.privacy.section
        let pages = try store.previewSettingsImport(file).map(\.section)
        #expect(Set(pages) == [.notifications, privacy])
        try store.importSettingsPropertyList(file, sections: [privacy])
        #expect(store.privacyRedactionEnabled)
        #expect(!store.notifyDailySummary)
    }

    @Test func dataSwitchesAreUndoneOneAtATime() throws {
        let history = store.settingsHistory
        let optional = AppFeature.allCases.filter { !$0.isRemoteControl && !store.features.contains($0) }
        let first = try #require(optional.first), second = try #require(optional.dropFirst().first)
        store.features = store.features.adding([first])
        history.record(on: .privacy, now: start)
        store.features = store.features.adding([second])
        history.record(on: .privacy, now: start.addingTimeInterval(1))
        #expect(history.changes.count == 2)
        let older = try #require(history.changes.last)
        #expect(history.undo(older.id, preferences: store))
        #expect(!store.features.contains(first))
        #expect(store.features.contains(second))
    }

    @Test func resetClearsWhatAFileNeverCarriesAndKeepsTheReadersWork() {
        store.d.set(true, forKey: "planner_auto_start_enabled")
        store.requireBiometricsForRemoteControls = true
        store.setVehicleNickname("Winter car", for: "YSMTEST")
        #expect(store.saveLayout(named: "Commute"))
        CustomThemeStore.save(.blank(named: "Mine"), defaults: store.d)
        store.resetAllSettings()
        #expect(store.d.object(forKey: "planner_auto_start_enabled") == nil)
        #expect(store.requireBiometricsForRemoteControls)
        #expect(store.vehicleNickname(for: "YSMTEST") == "Winter car")
        #expect(store.savedLayouts.map(\.name) == ["Commute"])
        #expect(CustomThemeStore.all(defaults: store.d).map(\.name) == ["Mine"])
    }

    @Test func undoingAnImportedThemeAlsoRemovesItsLastingCopy() throws {
        let database = VehicleDatabase.inMemory()
        let kept = CustomThemeDefinition.blank(named: "Kept"), imported = CustomThemeDefinition.blank(named: "Imported")
        CustomThemeStore.save(kept, defaults: store.d, database: database)
        let before = try #require(store.d.data(forKey: CustomThemeStore.key))
        CustomThemeStore.save(imported, defaults: store.d, database: database)
        store.d.set(before, forKey: CustomThemeStore.key)
        CustomThemeStore.adoptPreferences(defaults: store.d, database: database)
        CustomThemeStore.reconcile(defaults: store.d, database: database)
        #expect(CustomThemeStore.all(defaults: store.d).map(\.name) == ["Kept"])
        #expect(database.customThemes.all().map(\.name) == ["Kept"])
    }

    @Test func aFocusLayoutEndsWithTheFocusAndKeepsLaterChoices() throws {
        store.compactNowSummary = true
        store.menuBarStyle = .range
        #expect(store.saveLayout(named: "Work", includeProfile: true))
        let work = try #require(store.savedLayouts.first)
        store.compactNowSummary = false
        store.menuBarStyle = .battery
        store.beginFocusLayout(work)
        #expect(store.compactNowSummary && store.menuBarStyle == .range)
        // The same Focus reported twice must still lead back to the first arrangement.
        store.beginFocusLayout(work)
        store.menuBarStyle = .custom
        #expect(store.endFocusLayout())
        #expect(!store.compactNowSummary)
        #expect(store.menuBarStyle == .custom)
        #expect(!store.endFocusLayout())
    }

    @Test func aFileMadeDuringAFocusHoldsTheReadersOwnLayout() throws {
        store.compactNowSummary = true
        store.menuBarStyle = .range
        #expect(store.saveLayout(named: "Work", includeProfile: true))
        store.compactNowSummary = false
        store.menuBarStyle = .battery
        let own = try store.exportSettingsPropertyList()
        store.beginFocusLayout(try #require(store.savedLayouts.first))
        #expect(store.compactNowSummary)
        // The reader's own choices have not changed, so another Mac with the same ones is no news.
        #expect(try store.previewSettingsImport(own, source: .otherMac).isEmpty)

        let other = ScopedPreferences(label: "SettingsHistoryFocusFile").store
        try other.importSettingsPropertyList(store.exportSettingsPropertyList())
        #expect(!other.compactNowSummary)
        #expect(other.menuBarStyle == .battery)
        // A choice made while the Focus is on is the reader's own again.
        store.menuBarStyle = .custom
        try other.importSettingsPropertyList(store.exportSettingsPropertyList())
        #expect(other.menuBarStyle == .custom)
    }

    @Test func whatIsImportedDuringAFocusOutlivesIt() throws {
        store.compactNowSummary = true
        store.menuBarStyle = .range
        #expect(store.saveLayout(named: "Work", includeProfile: true))
        store.compactNowSummary = false
        store.menuBarStyle = .battery
        store.beginFocusLayout(try #require(store.savedLayouts.first))
        // The other Mac happens to use one value the Focus chose too.
        let other = ScopedPreferences(label: "SettingsHistoryFocusImport").store
        other.compactNowSummary = true
        other.menuBarStyle = .battery
        try store.importSettingsPropertyList(other.exportSettingsPropertyList(), source: .otherMac)
        store.endFocusLayout()
        #expect(store.compactNowSummary)
        #expect(store.menuBarStyle == .battery)
    }

    /// Undo while the Focus lasts, and undo once it is over: both lead back to the reader's own layout.
    @Test(arguments: [true, false]) func undoingAnImportMadeDuringAFocusLeadsToTheReadersLayout(first: Bool) throws {
        store.menuBarStyle = .range
        #expect(store.saveLayout(named: "Work", includeProfile: true))
        store.menuBarStyle = .battery
        store.beginFocusLayout(try #require(store.savedLayouts.first))
        let other = ScopedPreferences(label: "SettingsHistoryFocusUndo").store
        other.menuBarStyle = .custom
        let file = try other.exportSettingsPropertyList()
        let history = store.settingsHistory
        try history.replace(on: .backup) { try store.importSettingsPropertyList(file) }
        #expect(store.menuBarStyle == .custom)
        let change = try #require(history.changes.first)
        if !first { store.endFocusLayout() }
        #expect(history.undo(change.id, preferences: store))
        if first {
            #expect(store.menuBarStyle == .range)
            store.endFocusLayout()
        }
        #expect(store.menuBarStyle == .battery)
    }

    @Test func undoingAChoiceMadeDuringAFocusAfterItsEndSkipsTheFocusValue() throws {
        store.menuBarStyle = .range
        #expect(store.saveLayout(named: "Work", includeProfile: true))
        store.menuBarStyle = .battery
        store.beginFocusLayout(try #require(store.savedLayouts.first))
        store.menuBarStyle = .custom
        store.settingsHistory.record(on: .menuBar)
        store.endFocusLayout()
        #expect(store.menuBarStyle == .custom)
        let change = try #require(store.settingsHistory.changes.first)
        #expect(store.settingsHistory.undo(change.id, preferences: store))
        #expect(store.menuBarStyle == .battery)
    }

    @Test func everySettingIsCalledWhatThePageCallsIt() throws {
        let sources = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Sources/Hisingen")
        var text = try String(contentsOf: sources.appendingPathComponent("Services/Notifications/AlertKind.swift"), encoding: .utf8)
        let files = FileManager.default.enumerator(at: sources.appendingPathComponent("UI"), includingPropertiesForKeys: nil)
        while let file = files?.nextObject() as? URL {
            if file.pathExtension == "swift" { text += try String(contentsOf: file, encoding: .utf8) }
        }
        // Lists and maps the page shows without a heading of their own.
        let unlabelled: Set = ["Your Themes", "Vehicle order", "Mileage rate", "Alert delivery", "Price level"]
        for label in Set(SettingsCatalog.items.map(\.label)).subtracting(unlabelled) {
            #expect(text.contains("\"\(label)\""), "\(label) is not on any page")
        }
    }

    @Test func cardDescriptionsAreTranslated() {
        func details() -> [String] { TabItemCatalog.all.map(\.detail) }
        let english = L10n.withInterfaceLanguageOverride("en", body: details)
        for language in ["da", "de", "es", "fi", "fr", "it", "ko", "nb", "nl", "nn", "pl", "pt", "sv", "zh"] {
            let translated = L10n.withInterfaceLanguageOverride(language, body: details)
            for (source, text) in zip(english, translated) { #expect(source != text, "\(language): \(source)") }
        }
    }
}

@MainActor
struct SettingsSyncTests {
    private func folder() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("hisingen-sync-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    @Test func aSecondMacIsOfferedWhatDiffersOnce() async throws {
        let folder = try folder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let desk = ScopedPreferences(label: "SyncDesk"), laptop = ScopedPreferences(label: "SyncLaptop")
        for mac in [desk, laptop] { SettingsSync.setFolder(folder, in: mac.defaults) }
        desk.store.notifyDailySummary = true
        try await SettingsSync.write(desk.store, name: "Desk")

        // A Mac is never offered its own file.
        #expect(await SettingsSync.offer(for: desk.store) == nil)
        let offer = try #require(await SettingsSync.offer(for: laptop.store))
        #expect(offer.name == "Desk")
        SettingsSync.markSeen(offer, in: laptop.defaults)
        #expect(await SettingsSync.offer(for: laptop.store) == nil)
    }

    @Test func equalSettingsAreNotAnOffer() async throws {
        let folder = try folder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let desk = ScopedPreferences(label: "SyncEqualA"), laptop = ScopedPreferences(label: "SyncEqualB")
        for mac in [desk, laptop] { SettingsSync.setFolder(folder, in: mac.defaults) }
        try await SettingsSync.write(desk.store, name: "Desk")
        #expect(await SettingsSync.offer(for: laptop.store) == nil)
    }

    @Test func aMissingFolderIsReportedAndNotCreated() async {
        let mac = ScopedPreferences(label: "SyncMissing")
        let missing = FileManager.default.temporaryDirectory.appendingPathComponent("hisingen-gone-\(UUID().uuidString)")
        SettingsSync.setFolder(missing, in: mac.defaults)
        await #expect(throws: SettingsSync.Failure.self) { try await SettingsSync.write(mac.store, name: "Mac") }
        #expect(!FileManager.default.fileExists(atPath: missing.path))
        #expect(SettingsSync.hasProblem(in: mac.defaults))
    }

    @Test func theFileIsRewrittenOnlyWhenSettingsChange() async throws {
        let folder = try folder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let mac = ScopedPreferences(label: "SyncRewrite")
        SettingsSync.setFolder(folder, in: mac.defaults)
        let first = Date(timeIntervalSince1970: 1_780_000_000)
        try await SettingsSync.write(mac.store, name: "Mac", now: first)
        try await SettingsSync.write(mac.store, name: "Mac", now: first.addingTimeInterval(60))
        #expect(SettingsSync.lastWritten(in: mac.defaults) == first)
        mac.store.notifyDailySummary = true
        try await SettingsSync.write(mac.store, name: "Mac", now: first.addingTimeInterval(120))
        #expect(SettingsSync.lastWritten(in: mac.defaults) == first.addingTimeInterval(120))
    }

    @Test func usingAnotherMacsSettingsSettlesAndLeavesAutomationsAndRemoteControls() async throws {
        let folder = try folder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let desk = ScopedPreferences(label: "SyncRulesA"), laptop = ScopedPreferences(label: "SyncRulesB")
        for mac in [desk, laptop] { SettingsSync.setFolder(folder, in: mac.defaults) }
        desk.store.notifyDailySummary = true
        desk.store.scheduledCommands = [ScheduledCommand(hour: 7, minute: 0, weekdays: [2], command: .lock, isEnabled: true)]
        let remote = try #require(AppFeature.remoteFeatures.first)
        laptop.store.features = laptop.store.features.adding([remote])
        let rule = ScheduledCommand(hour: 6, minute: 0, weekdays: [3], command: .lock, isEnabled: true, targetVIN: "YSMTEST")
        laptop.store.scheduledCommands = [rule]
        try await SettingsSync.write(desk.store, name: "Desk")

        let offer = try #require(await SettingsSync.offer(for: laptop.store))
        try laptop.store.importSettingsPropertyList(offer.settings, source: .otherMac)
        #expect(laptop.store.notifyDailySummary)
        #expect(laptop.store.scheduledCommands.map(\.id) == [rule.id])
        #expect(laptop.store.scheduledCommands.first?.isEnabled == true)
        #expect(laptop.store.features.contains(remote))
        #expect(await SettingsSync.offer(for: laptop.store) == nil)
    }
}
