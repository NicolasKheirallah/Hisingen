import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct PanelVisitChangesTests {
    private func car(_ time: TimeInterval, _ battery: Double, vin: String = "TEST-A") -> VehicleState {
        let stamp = Date(timeIntervalSince1970: time)
        return VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: battery),
            identity: VehicleIdentitySnapshot(availability: .unknown, modelName: "Polestar 2", vin: vin),
            freshness: SnapshotFreshness(fetchedAt: stamp, readingDates: [.battery: stamp, .range: stamp]))
    }

    @Test func visitsCompareReportedValuesOnlyAndRetainTheOriginalBaseline() throws {
        let history = PanelVisitHistory(registry: VehicleMemoryCacheRegistry())
        let first = UUID(), second = UUID()
        let old = try #require(PanelVisitHistory.Sample(car(1000, 40)))
        history.record(old, visit: first)
        history.close(first)
        let updated = try #require(PanelVisitHistory.Sample(car(1100, 50)))
        history.record(updated, visit: second)
        let result = try #require(history.changes(updated, visit: second, unit: .kilometers))
        #expect(result.rows.map(\.id) == ["battery"])
        let latest = try #require(PanelVisitHistory.Sample(car(1200, 55)))
        history.record(latest, visit: second)
        let next = try #require(history.changes(latest, visit: second, unit: .kilometers))
        #expect(next.rows.first?.summary == L10n.format("%@ to %@", Format.percent(40), Format.percent(55)))
        var missing = car(1300, 60)
        missing.freshness.readingDates = [:]
        let gap = try #require(PanelVisitHistory.Sample(missing))
        #expect(history.changes(gap, visit: second, unit: .kilometers) == nil)
        missing.freshness.isCached = true
        #expect(PanelVisitHistory.Sample(missing) == nil)
    }

    @Test func vehiclesAndConcurrentPanelsAreIsolatedAndErasureClearsBoth() throws {
        let registry = VehicleMemoryCacheRegistry()
        let history = PanelVisitHistory(registry: registry)
        let first = UUID(), second = UUID()
        let old = try #require(PanelVisitHistory.Sample(car(1000, 40)))
        history.record(old, visit: first)
        let new = try #require(PanelVisitHistory.Sample(car(1100, 45)))
        let other = try #require(PanelVisitHistory.Sample(car(1100, 45, vin: "TEST-B")))
        history.record(new, visit: second)
        history.record(other, visit: second)
        #expect(history.changes(other, visit: second, unit: .kilometers) == nil)
        #expect(history.changes(new, visit: first, unit: .kilometers) == nil)
        registry.drop(.vehicle(" test-b "))
        #expect(history.changes(new, visit: second, unit: .kilometers) != nil)
        registry.drop(.all)
        #expect(history.changes(new, visit: second, unit: .kilometers) == nil)
        history.record(new, visit: UUID())
    }
}
