import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

struct SavedLayout: Codable, Identifiable {
    let id: UUID
    let name: String
    let tabs: TabComposition
    let width: WideCardLayout
    let controls: [String]
    let compactSummary: Bool?
    let profile: Profile?

    struct Profile: Codable {
        let menu: MenuBarStyle
        let distance: DistanceUnit
        let temperature: TemperatureUnit?
        let pressure: PressureUnit?
        let volume: FuelVolumeUnit
        let economy: FuelEconomyUnit
        let consumption: EnergyConsumptionUnit?
        let quiet: Bool
        let start: Int
        let end: Int
        /// Added after the hours, which stay so an earlier version still reads the file.
        var startMinute: Int?
        var endMinute: Int?
        var menuLayout: MenuBarLayout?
    }
}

extension PreferencesStore {
    static let layoutsKey = "saved_panel_layouts_v1"

    var savedLayouts: [SavedLayout] {
        let records = d.array(forKey: Self.layoutsKey) as? [Data] ?? []
        return records.compactMap { try? JSONDecoder().decode(SavedLayout.self, from: $0) }
    }

    @discardableResult
    func saveLayout(named name: String, includeProfile: Bool = false) -> Bool {
        let title = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !title.isEmpty, !savedLayouts.contains(where: { $0.name.localizedCaseInsensitiveCompare(title) == .orderedSame }) else {
            return false
        }
        let profile = includeProfile ? SavedLayout.Profile(
            menu: menuBarStyle, distance: distanceUnit,
            temperature: hasExplicitTemperatureUnit ? temperatureUnit : nil,
            pressure: hasExplicitPressureUnit ? pressureUnit : nil,
            volume: fuelVolumeUnit, economy: fuelEconomyUnit,
            consumption: hasExplicitEnergyConsumptionUnit ? energyConsumptionUnit : nil,
            quiet: quietHoursEnabled, start: quietHoursStartHour, end: quietHoursEndHour,
            startMinute: quietHoursStartMinuteOfDay, endMinute: quietHoursEndMinuteOfDay, menuLayout: menuBarLayout
        ) : nil
        let layout = SavedLayout(id: UUID(), name: title, tabs: tabComposition,
                                 width: wideCardLayout, controls: nowQuickControls.map(\.rawValue),
                                 compactSummary: compactNowSummary, profile: profile)
        return append(layout)
    }

    private func append(_ layout: SavedLayout) -> Bool {
        guard let data = try? JSONEncoder().encode(layout) else { return false }
        var records = d.array(forKey: Self.layoutsKey) as? [Data] ?? []
        records.append(data)
        d.set(records, forKey: Self.layoutsKey)
        return true
    }

    /// Adds a layout from a file under a new identity. False when the name is taken or empty.
    func addSharedLayout(_ layout: SavedLayout) -> Bool {
        let name = String(layout.name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(60))
        guard !name.isEmpty, savedLayout(named: name) == nil else { return false }
        return append(SavedLayout(id: UUID(), name: name, tabs: layout.tabs.normalized(), width: layout.width,
                                  controls: layout.controls, compactSummary: layout.compactSummary, profile: layout.profile))
    }

    func savedLayout(named name: String) -> SavedLayout? {
        savedLayouts.first { $0.name.localizedCaseInsensitiveCompare(name) == .orderedSame }
    }

    func deleteLayout(_ id: UUID) {
        let records = d.array(forKey: Self.layoutsKey) as? [Data] ?? []
        d.set(records.filter { (try? JSONDecoder().decode(SavedLayout.self, from: $0))?.id != id },
              forKey: Self.layoutsKey)
    }

    func applyLayout(_ layout: SavedLayout) {
        if let profile = layout.profile {
            menuBarStyle = profile.menu
            if let layout = profile.menuLayout { menuBarLayout = layout }
            resetMeasurementUnits()
            distanceUnit = profile.distance
            if let value = profile.temperature { temperatureUnit = value }
            if let value = profile.pressure { pressureUnit = value }
            if let value = profile.consumption { energyConsumptionUnit = value }
            fuelVolumeUnit = profile.volume
            fuelEconomyUnit = profile.economy
            quietHoursStartMinuteOfDay = profile.startMinute ?? profile.start * 60
            quietHoursEndMinuteOfDay = profile.endMinute ?? profile.end * 60
            quietHoursEnabled = profile.quiet
        }
        tabComposition = layout.tabs
        wideCardLayout = layout.width
        compactNowSummary = layout.compactSummary ?? false
        nowQuickControls = layout.controls.compactMap(NowQuickControl.init(rawValue:))
    }

    // MARK: Layouts a Focus chooses

    static let focusKey = "focus_previous_arrangement_v1"

    var hasFocusLayout: Bool { d.object(forKey: Self.focusKey) != nil }

    /// The reader's own values for what the Focus still holds; nil where the default applied.
    var replacedByFocus: [String: NSObject?] {
        guard let saved = d.dictionary(forKey: Self.focusKey) else { return [:] }
        let before = saved["before"] as? [String: NSObject] ?? [:], after = saved["after"] as? [String: NSObject] ?? [:]
        let held = (saved["changed"] as? [String] ?? []).filter {
            SettingsCatalog.item(for: $0) != nil && SettingsCatalog.same(d.object(forKey: $0) as? NSObject, after[$0])
        }
        return Dictionary(uniqueKeysWithValues: held.map { ($0, before[$0]) })
    }

    /// Settings chosen anew while a Focus holds them, which its end must not take back.
    func keepAfterFocus(_ keys: [String]) {
        guard var saved = d.dictionary(forKey: Self.focusKey), let changed = saved["changed"] as? [String] else { return }
        saved["changed"] = changed.filter { !keys.contains($0) }
        d.set(saved, forKey: Self.focusKey)
    }

    /// Applies a layout for as long as a Focus lasts, remembering what it replaced.
    func beginFocusLayout(_ layout: SavedLayout) {
        endFocusLayout()
        let before = SettingsCatalog.snapshot(d)
        settingsHistory.replace(on: .tabLayout, isFromFocus: true) { applyLayout(layout) }
        let after = SettingsCatalog.snapshot(d)
        let changed = Set(before.keys).union(after.keys).filter { !SettingsCatalog.same(before[$0], after[$0]) }
        guard !changed.isEmpty else { return }
        d.set(["began": Date(), "changed": Array(changed), "before": before.filter { changed.contains($0.key) },
               "after": after.filter { changed.contains($0.key) }], forKey: Self.focusKey)
    }

    /// Brings back what the Focus replaced, except what the reader has changed since.
    @discardableResult
    func endFocusLayout() -> Bool {
        guard hasFocusLayout else { return false }
        for (key, value) in replacedByFocus {
            if let value { d.set(value, forKey: key) } else { d.removeObject(forKey: key) }
        }
        let record = d.dictionary(forKey: Self.focusKey) ?? [:]
        d.removeObject(forKey: Self.focusKey)
        settingsHistory.focusEnded(record)
        settingsWereReplaced()
        return true
    }

    // MARK: The mute a Focus chooses

    /// Per VIN, whether its alerts were muted before the Focus and what the Focus made of that.
    static let focusMuteKey = "focus_previous_mute_v1"

    /// Mutes or unmutes a vehicle for as long as a Focus lasts.
    func beginFocusMute(_ muted: Bool, for vin: String) {
        let before = isMuted(vin: vin)
        guard before != muted else { return }
        setMuted(muted, for: vin)
        d.set([vin.normalizedVIN: ["before": before, "during": muted]], forKey: Self.focusMuteKey)
        settingsHistory.synchronize()
    }

    /// Gives the vehicle the mute it had, unless the reader has changed it since.
    func endFocusMute() {
        guard let saved = d.dictionary(forKey: Self.focusMuteKey) as? [String: [String: Bool]] else { return }
        d.removeObject(forKey: Self.focusMuteKey)
        for (vin, mute) in saved where isMuted(vin: vin) == mute["during"] { setMuted(mute["before"] ?? false, for: vin) }
        settingsHistory.synchronize()
    }
}
