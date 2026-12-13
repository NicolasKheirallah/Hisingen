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
    }
}

extension PreferencesStore {
    private static let layoutsKey = "saved_panel_layouts_v1"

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
            quiet: quietHoursEnabled, start: quietHoursStartHour, end: quietHoursEndHour
        ) : nil
        let layout = SavedLayout(id: UUID(), name: title, tabs: tabComposition,
                                 width: wideCardLayout, controls: nowQuickControls.map(\.rawValue),
                                 compactSummary: compactNowSummary, profile: profile)
        guard let data = try? JSONEncoder().encode(layout) else { return false }
        var records = d.array(forKey: Self.layoutsKey) as? [Data] ?? []
        records.append(data)
        d.set(records, forKey: Self.layoutsKey)
        return true
    }

    func deleteLayout(_ id: UUID) {
        let records = d.array(forKey: Self.layoutsKey) as? [Data] ?? []
        d.set(records.filter { (try? JSONDecoder().decode(SavedLayout.self, from: $0))?.id != id },
              forKey: Self.layoutsKey)
    }

    func applyLayout(_ layout: SavedLayout) {
        if let profile = layout.profile {
            menuBarStyle = profile.menu
            resetMeasurementUnits()
            distanceUnit = profile.distance
            if let value = profile.temperature { temperatureUnit = value }
            if let value = profile.pressure { pressureUnit = value }
            if let value = profile.consumption { energyConsumptionUnit = value }
            fuelVolumeUnit = profile.volume
            fuelEconomyUnit = profile.economy
            quietHoursStartHour = profile.start
            quietHoursEndHour = profile.end
            quietHoursEnabled = profile.quiet
        }
        tabComposition = layout.tabs
        wideCardLayout = layout.width
        compactNowSummary = layout.compactSummary ?? false
        nowQuickControls = layout.controls.compactMap(NowQuickControl.init(rawValue:))
    }
}
