import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Hidden data dependencies")
@MainActor
struct DataDependencyTests {
    @Test("Only dependents that are in use and need a lost reading are named")
    func affected() {
        let inUse: Set<DataDependency> = [.openingAlerts, .tripReport, .serviceAlerts]
        #expect(DataDependency.affected(by: [.exteriorStatus, .tripMeters], inUse: inUse) == [.tripReport, .openingAlerts])
        #expect(DataDependency.affected(by: [.airQuality], inUse: inUse).isEmpty)
        #expect(DataDependency.affected(by: [], inUse: inUse).isEmpty)
    }

    @Test("A reading is lost only when the last visible card that shows it goes")
    func shownFeatures() {
        var composition = TabComposition.default
        #expect(composition.shownFeatures.contains(.exteriorStatus))
        for tab in composition.visibleTabs() {
            for item in composition.renderableItems(for: tab) where TabItemCatalog.item(item)?.feature == .exteriorStatus {
                composition.setItem(item, shown: false, on: tab)
            }
        }
        #expect(!composition.shownFeatures.contains(.exteriorStatus))
    }

    @Test("Alerts count only while notifications and the alert are on")
    func inUse() throws {
        let preferences = PreferencesStore(defaults: try #require(UserDefaults(suiteName: TestDefaults.suite("deps.\(UUID())"))))
        preferences.features = FeatureSelection.default
        preferences.storeChargingHistory = false
        #expect(preferences.dataDependenciesInUse.contains(.openingAlerts))
        #expect(!preferences.dataDependenciesInUse.contains(.tripReport))
        var features = preferences.features
        features.set(.notifications, enabled: false)
        preferences.features = features
        #expect(!preferences.dataDependenciesInUse.contains(.openingAlerts))
    }
}
