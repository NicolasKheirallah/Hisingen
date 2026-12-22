import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct PeriodReportMemoryTests {
    @Test("A loaded report stays visible while its replacement loads")
    func reportSurvivesInvalidation() {
        let memory = PeriodReportMemory()
        #expect(!memory.hasReport(for: "week"))

        memory.store(nil, window: "week", key: "week|0")
        #expect(memory.hasReport(for: "week"))
        #expect(memory.isCurrent("week|0"))

        let before = memory.generation
        memory.invalidate()
        #expect(memory.generation != before)
        #expect(memory.hasReport(for: "week"))
        #expect(!memory.isCurrent("week|1"))
    }

    @Test("A report is never shown for another period or vehicle")
    func reportBelongsToItsWindow() {
        let memory = PeriodReportMemory()
        memory.store(nil, window: "week", key: "week|0")
        #expect(!memory.hasReport(for: "month"))

        let entry = MaintenanceEntry(vin: "A", date: Date(), odometerKm: nil, kind: .service,
                                     title: "Service", notes: nil, cost: 1)
        memory.store(.init(maintenance: [entry]), for: "A")
        #expect(memory.maintenance(for: "A").count == 1)
        #expect(memory.maintenance(for: "B").isEmpty)
        #expect(memory.ownership(for: "B") == nil)
    }

    @Test("The ownership log reads both records for one vehicle")
    func ownershipLogReadsBothRecords() async {
        let scoped = ScopedPreferences(label: "OwnershipLog")
        let history = HistoryWorkspace(database: .inMemory(), preferences: scoped.store)
        let assumption = DepreciationAssumption(
            purchasePrice: 400_000, purchaseDate: Date(timeIntervalSince1970: 1_680_000_000),
            annualDeclinePercent: 15)
        #expect(history.saveOwnership(VehicleOwnership(vin: "A", assumption: assumption)))
        #expect(history.addMaintenanceEntry(MaintenanceEntry(
            vin: "A", date: Date(), odometerKm: nil, kind: .service, title: "Service", notes: nil, cost: 1)) != nil)

        let log = await history.ownershipLog(for: "A")
        #expect(log.maintenance.map(\.title) == ["Service"])
        #expect(log.ownership?.assumption.purchasePrice == 400_000)
        #expect(await history.ownershipLog(for: "B") == .init())
    }
}
