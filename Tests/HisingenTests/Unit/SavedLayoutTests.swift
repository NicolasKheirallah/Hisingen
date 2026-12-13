import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SavedLayoutTests {
    @Test
    func optInProfileRestoresAutomaticUnitsAndQuietHours() throws {
        let scoped = ScopedPreferences(label: "LayoutProfile")
        let store = scoped.store
        store.distanceUnit = .miles
        store.menuBarStyle = .range
        store.quietHoursEnabled = true
        store.quietHoursStartHour = 21
        store.quietHoursEndHour = 6
        #expect(store.saveLayout(named: "Trip", includeProfile: true))
        let trip = try #require(store.savedLayouts.first)
        store.distanceUnit = .kilometers
        store.temperatureUnit = .celsius
        store.menuBarStyle = .battery
        store.quietHoursEnabled = false
        store.quietHoursStartHour = 9
        #expect(store.saveLayout(named: "Normal"))
        let layout = try #require(store.savedLayouts.last)
        store.applyLayout(trip)
        #expect(!store.hasExplicitTemperatureUnit)
        #expect(store.temperatureUnit == .fahrenheit)
        #expect(store.menuBarStyle == .range)
        #expect(store.quietHoursEnabled && store.quietHoursStartHour == 21 && store.quietHoursEndHour == 6)
        store.applyLayout(layout)
        #expect(store.menuBarStyle == .range)
        #expect(store.quietHoursEnabled)
    }

    @Test
    func restoreAndDeleteAreScopedToTheLayout() throws {
        let scoped = ScopedPreferences(label: "SavedLayout")
        let store = scoped.store
        store.nowQuickControls = [.locks, .charging]
        #expect(!store.compactNowSummary)
        store.compactNowSummary = true
        let original = store.tabComposition
        #expect(store.saveLayout(named: "  Commute "))
        #expect(!store.saveLayout(named: "commute"))
        #expect(!store.saveLayout(named: " "))
        let saved = try #require(store.savedLayouts.first)
        #expect(saved.name == "Commute")
        store.setCustomNowControls([.climate], for: "TEST")
        store.nowQuickControls = []
        store.compactNowSummary = false
        store.applyLayout(saved)
        #expect(store.compactNowSummary)
        #expect(store.tabComposition == original.normalized())
        #expect(store.nowQuickControls == [.locks, .charging])
        #expect(store.customNowControls(for: "TEST") == [.climate])
        store.deleteLayout(saved.id)
        #expect(store.savedLayouts.isEmpty)
        #expect(store.nowQuickControls == [.locks, .charging])
    }
}
