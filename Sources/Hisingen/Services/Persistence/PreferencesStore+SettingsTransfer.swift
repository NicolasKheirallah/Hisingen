import Foundation
import OSLog
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    enum SettingsTransferError: LocalizedError {
        case invalidArchive
        var errorDescription: String? { L10n.text("The selected file is not a valid Hisingen settings archive.") }
    }

    /// Automation lists name cars and saved places, and switch themselves on. They travel with
    /// both removed.
    private static let automationKeys: Set<String> = [
        scheduledCommandsKey, locationTriggersKey, conditionTriggersKey
    ]

    /// Settings transfer deliberately excludes account identifiers, vehicle identifiers,
    /// Keychain material, and session/cache state. The exported property list is suitable
    /// for moving presentation and alert preferences between Macs without leaking identity.
    private static func isTransferableSettingsKey(_ key: String) -> Bool {
        // Checked first: "driving" contains "vin", which the identity filter below rejects.
        if LogChart.storageKeys.contains(key) { return true }
        if let item = SettingsCatalog.item(for: key) { return item.travel == .yes }
        let folded = key.lowercased()
        let forbiddenFragments = ["email", "password", "secret", "api_key", "session", "token", "vin", "nickname"]
        guard !forbiddenFragments.contains(where: folded.contains) else { return false }
        return key == "app_theme"
            || ["notify_", "remote_", "night_", "electricity_", "theme_for_"].contains(where: key.hasPrefix)
    }

    private static func transferableFeatures(_ rawFeatures: [String]) -> [String] {
        rawFeatures.filter { AppFeature(rawValue: $0)?.isRemoteControl == false }
    }

    /// The value as it may leave or enter this Mac. Used in both directions, so a hand-edited file
    /// cannot switch on a remote control or an automation either.
    private static func portableValue(_ value: Any, for key: String) -> Any? {
        if key == SettingsCatalog.featuresKey {
            return (value as? [String]).map(transferableFeatures)
        }
        guard automationKeys.contains(key) else { return value }
        guard let data = value as? Data else { return nil }
        let decoder = JSONDecoder(), encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        switch key {
        case scheduledCommandsKey:
            guard var rules = try? decoder.decode([ScheduledCommand].self, from: data) else { return nil }
            for index in rules.indices { (rules[index].isEnabled, rules[index].targetVIN) = (false, nil) }
            return try? encoder.encode(rules)
        case locationTriggersKey:
            guard var rules = try? decoder.decode([LocationTrigger].self, from: data) else { return nil }
            for index in rules.indices {
                (rules[index].isEnabled, rules[index].targetVIN, rules[index].locationID) = (false, nil, nil)
            }
            return try? encoder.encode(rules)
        default:
            guard var rules = try? decoder.decode([ConditionTrigger].self, from: data) else { return nil }
            for index in rules.indices { (rules[index].isEnabled, rules[index].targetVIN) = (false, nil) }
            return try? encoder.encode(rules)
        }
    }

    /// Lists the settings the exporting version could have written. One that is listed and missing was
    /// at its default there; one that is not listed was unknown there, which says nothing about it.
    private static let coveredKey = "hisingen_settings_covered"

    private static var coveredSettings: [String] {
        SettingsCatalog.items.filter { $0.travel == .yes }.map(\.key).sorted()
    }

    /// A settings file as this version understands it.
    private struct Archive {
        var values: [String: Any] = [:]
        var covered: Set<String> = []

        func speaks(of key: String) -> Bool { values[key] != nil || covered.contains(key) }
    }

    func exportSettingsPropertyList() throws -> Data {
        var values: [String: Any] = [Self.coveredKey: Self.coveredSettings]
        // What a Focus arranged for now is not the reader's choice to take along.
        var current = d.dictionaryRepresentation()
        for (key, value) in replacedByFocus { current[key] = value }
        for (key, value) in current where Self.isTransferableSettingsKey(key) {
            values[key] = Self.portableValue(value, for: key)
        }
        return try PropertyListSerialization.data(fromPropertyList: values, format: .xml, options: 0)
    }

    private static func archive(from data: Data) throws -> Archive {
        guard data.count <= 1_000_000,
              let file = try? PropertyListSerialization.propertyList(from: data, options: [], format: nil) as? [String: Any]
        else { throw SettingsTransferError.invalidArchive }
        // Another version may have written settings this one does not know or does not move, such as
        // the overstay fees in files from 3.1.3. They are left out rather than refusing the rest.
        var archive = Archive(covered: Set(file[coveredKey] as? [String] ?? []))
        for (key, value) in file where isTransferableSettingsKey(key) { archive.values[key] = portableValue(value, for: key) }
        guard file.isEmpty || !archive.values.isEmpty || !archive.covered.isEmpty else { throw SettingsTransferError.invalidArchive }
        return archive
    }

    /// Where imported settings come from, which decides what they may replace.
    enum SettingsSource {
        /// A file the reader picked. It replaces their choices, and remote controls end up off.
        case file
        /// The reader's other Mac. Automations and remote controls here stay as they are.
        case otherMac
    }

    /// One page of an import preview: the settings on it that would change.
    struct ImportPreviewGroup: Identifiable, Equatable {
        let section: SettingsSection
        let names: [String]
        var id: String { section.id }
    }

    private static func merged<Value: Codable & Identifiable>(
        _ type: Value.Type, local: NSObject?, incoming: Any?, replacing: Bool
    ) -> NSObject? {
        guard let data = incoming as? Data, let added = try? JSONDecoder().decode([Value].self, from: data) else { return local }
        let mine = (local as? Data).flatMap { try? JSONDecoder().decode([Value].self, from: $0) } ?? []
        var result = mine
        for value in added {
            if let index = result.firstIndex(where: { $0.id == value.id }) {
                if replacing { result[index] = value }
            } else {
                result.append(value)
            }
        }
        guard !result.isEmpty else { return local }
        return (try? JSONEncoder().encode(result)) as NSObject?
    }

    private static func mergedLayouts(local: NSObject?, incoming: Any?) -> NSObject? {
        var records = local as? [Data] ?? []
        var known = records.compactMap { try? JSONDecoder().decode(SavedLayout.self, from: $0) }
        for data in incoming as? [Data] ?? [] {
            guard let layout = try? JSONDecoder().decode(SavedLayout.self, from: data),
                  !known.contains(where: { $0.id == layout.id || $0.name.localizedCaseInsensitiveCompare(layout.name) == .orderedSame })
            else { continue }
            known.append(layout)
            records.append(data)
        }
        return records.isEmpty ? local : records as NSArray
    }

    /// The value one setting would have after an import. Everything the reader made is added to,
    /// never replaced: an automation that runs here is not switched off by a file.
    private func imported(_ item: SettingsCatalog.Item, from archive: Archive, source: SettingsSource) -> NSObject? {
        let local = d.object(forKey: item.key) as? NSObject
        let incoming = archive.values[item.key]
        switch item.key {
        case Self.scheduledCommandsKey, Self.locationTriggersKey, Self.conditionTriggersKey:
            guard source == .file else { return local }
            switch item.key {
            case Self.scheduledCommandsKey:
                return Self.merged(ScheduledCommand.self, local: local, incoming: incoming, replacing: false)
            case Self.locationTriggersKey:
                return Self.merged(LocationTrigger.self, local: local, incoming: incoming, replacing: false)
            default:
                return Self.merged(ConditionTrigger.self, local: local, incoming: incoming, replacing: false)
            }
        case Self.commandRoutinesKey:
            return Self.merged(CommandRoutine.self, local: local, incoming: incoming, replacing: true)
        case CustomThemeStore.key:
            return Self.merged(CustomThemeDefinition.self, local: local, incoming: incoming, replacing: true)
        case Self.layoutsKey:
            return Self.mergedLayouts(local: local, incoming: incoming)
        case SettingsCatalog.featuresKey:
            let kept = source == .otherMac ? features.enabled.filter(\.isRemoteControl).map(\.rawValue).sorted() : []
            guard let list = incoming as? [String] else {
                return kept.isEmpty ? nil : (FeatureSelection.default.enabled.map(\.rawValue).sorted() + kept) as NSArray
            }
            return (list + kept) as NSArray
        default:
            return incoming as? NSObject
        }
    }

    /// What an import would do, one setting at a time. The preview and the import both read it, so
    /// they cannot disagree.
    private func importPlan(_ archive: Archive, source: SettingsSource)
        -> [(item: SettingsCatalog.Item, old: NSObject?, new: NSObject?)] {
        _ = CustomThemeStore.all(defaults: d)
        // Compared with the reader's own choices, not with what a Focus arranged for now.
        let own = replacedByFocus
        return SettingsCatalog.items.compactMap { item in
            guard item.travel == .yes, archive.speaks(of: item.key) else { return nil }
            let old = own[item.key] ?? d.object(forKey: item.key) as? NSObject
            let new = imported(item, from: archive, source: source)
            if SettingsCatalog.differences(in: item.key, from: old, to: new).isEmpty { return nil }
            if item.key != SettingsCatalog.featuresKey, SettingsCatalog.isDefault(old, for: item), SettingsCatalog.isDefault(new, for: item) {
                return nil
            }
            return (item, old, new)
        }
    }

    /// What importing `data` would change, grouped by section. Empty means it would change nothing.
    func previewSettingsImport(_ data: Data, source: SettingsSource = .file) throws -> [ImportPreviewGroup] {
        let plan = importPlan(try Self.archive(from: data), source: source)
        return SettingsSection.allCases.compactMap { section in
            let parts = plan.filter { $0.item.page.section == section }
                .flatMap { SettingsCatalog.differences(in: $0.item.key, from: $0.old, to: $0.new).keys }
            let names = SettingsCatalog.names(of: parts)
            return names.isEmpty ? nil : ImportPreviewGroup(section: section, names: names)
        }
    }

    /// Takes the settings in `data`, on the chosen pages or on all of them.
    func importSettingsPropertyList(_ data: Data, source: SettingsSource = .file, sections: Set<SettingsSection>? = nil) throws {
        let archive = try Self.archive(from: data)
        let plan = importPlan(archive, source: source).filter { sections?.contains($0.item.page.section) ?? true }
        keepAfterFocus(plan.map(\.item.key))
        for change in plan {
            if let value = change.new { d.set(value, forKey: change.item.key) } else { d.removeObject(forKey: change.item.key) }
        }
        // Choices made outside Settings, such as each Log chart's view, have no page to pick.
        if sections == nil {
            for (key, value) in archive.values where SettingsCatalog.item(for: key) == nil { d.set(value, forKey: key) }
        }
        // An archive exported before a theme was renamed still carries the old identifier.
        migrateRenamedThemeIdentifiers()
        settingsWereReplaced()
    }

    /// Puts every setting back to how Hisingen came. The reader's themes, their saved layouts and what
    /// they typed about each car stay.
    func resetAllSettings() {
        let kept = SettingsCatalog.ownWork.union(SettingsCatalog.carDetails)
        for item in SettingsCatalog.items where !kept.contains(item.key) {
            d.removeObject(forKey: item.key)
            d.removeObject(forKey: Self.unreadableCopyKey(for: item.key))
        }
        for key in d.dictionaryRepresentation().keys
        where SettingsCatalog.item(for: key) == nil && Self.isTransferableSettingsKey(key) {
            d.removeObject(forKey: key)
        }
        settingsWereReplaced()
    }
}
