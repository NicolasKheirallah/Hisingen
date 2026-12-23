import EventKit
import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsShortcutTests {
    @Test
    func appearanceSearchFindsTheExactLocalizedControl() {
        for label in ["Panel size", "Panel auto-close", "Floating Charging Panel"] {
            let query = L10n.text(label)
            #expect(SettingsDestination.panel.matchedLabel(query) == query)
        }
        let density = L10n.text("Content density")
        #expect(SettingsDestination.textSize.matchedLabel(density) == density)
        let menu = L10n.text("Menu bar display")
        #expect(SettingsDestination.menuBar.matchedLabel(menu) == menu)
    }

    @Test
    func connectionFailuresUseTheRightRecoveryAndHideProviderDetails() {
        #expect(SettingsServiceOverview.chargerStatus(.unauthorized, direct: true) == L10n.text("Sign-in rejected"))
        #expect(SettingsServiceOverview.chargerStatus(.unauthorized, direct: false) == L10n.text("Token rejected"))
        #expect(SettingsServiceOverview.chargerStatus(.unreachable("private"), direct: false) == L10n.text("Unreachable"))
        #expect(SettingsServiceOverview.meterStatus(.unreachable("private")) == L10n.text("Unreachable"))
        #expect(SettingsServiceOverview.meterStatus(.meterMissing) != SettingsServiceOverview.meterStatus(.live))
    }

    @Test
    func calendarWriteAccessDoesNotImplyReadAccess() {
        #expect(SettingsPermissionsCard.calendarStatus(.fullAccess) == L10n.text("Granted"))
        #expect(SettingsPermissionsCard.calendarStatus(.writeOnly) == L10n.text("Write only"))
        #expect(SettingsPermissionsCard.calendarStatus(.restricted) == L10n.text("Restricted"))
        #expect(SettingsPermissionsCard.calendarStatus(.notDetermined) == L10n.text("Not requested"))
        #expect(SettingsPermissionsCard.calendarStatus(.denied) == L10n.text("Not granted"))
    }

    @Test
    func recentSettingsAreUniqueBoundedAndClearable() {
        let scoped = ScopedPreferences(label: "RecentSettings")
        let store = scoped.store
        for target in [SettingsDestination.general, .privacy, .tabLayout, .panel, .notifications, .nowControls, .privacy] {
            store.recordSettingsChange(target)
        }
        #expect(store.recentSettings == [.privacy, .nowControls, .notifications, .panel, .tabLayout])
        store.clearRecentSettings()
        #expect(store.recentSettings.isEmpty)
    }

    @Test
    func localizedControlTitlesFindTheirParent() {
        for target in SettingsDestination.allCases {
            for label in target.controlLabels {
                #expect(target.matches(label))
                #expect(target.matchedLabel(label) != nil)
            }
            #expect(target.matchedLabel("  ") == nil)
        }
        #expect(SettingsDestination.shortcuts.matches("hotkeys"))
    }

    @Test
    func resetReturnsToDerivedUnitsAndKeepsOtherPreferences() {
        let scoped = ScopedPreferences(label: "ResetUnits")
        let store = scoped.store
        store.distanceUnit = .miles
        store.temperatureUnit = .celsius
        store.pressureUnit = .kilopascals
        store.energyConsumptionUnit = .kwhPer100Km
        store.nowQuickControls = [.locks]
        store.resetMeasurementUnits()
        #expect(store.distanceUnit == .kilometers)
        #expect(!store.hasExplicitTemperatureUnit)
        #expect(!store.hasExplicitPressureUnit)
        #expect(!store.hasExplicitEnergyConsumptionUnit)
        store.distanceUnit = .miles
        #expect(store.temperatureUnit == .fahrenheit)
        #expect(store.pressureUnit == .psi)
        #expect(store.energyConsumptionUnit == .milesPerKwh)
        #expect(store.nowQuickControls == [.locks])
    }
}
