import Foundation
import Testing
@testable import Hisingen

struct AnnualOwnershipCostTests {
    @Test
    func yearsCompareOnlyStoredCurrenciesAndPreserveGaps() throws {
        let database = VehicleDatabase.inMemory()
        let vin = "TEST-ANNUAL"
        let prior = date(2024, 12)
        let current = date(2025, 1)
        #expect(database.history.addFuelEntry(vin: vin, date: prior, liters: 10, pricePerLiter: 2,
                                             odometerKm: nil, currency: "EUR"))
        #expect(database.history.addFuelEntry(vin: vin, date: current, liters: 12, pricePerLiter: 20,
                                             odometerKm: nil, currency: "NOK"))
        #expect(database.history.addFuelEntry(vin: vin, date: current, liters: 1, pricePerLiter: 50,
                                             odometerKm: nil))
        #expect(database.history.addFuelEntry(vin: "OTHER", date: current, liters: 500, pricePerLiter: 10,
                                             odometerKm: nil, currency: "NOK"))
        let service = MaintenanceEntry(vin: vin, date: current, odometerKm: nil, kind: .other,
                                       title: "Service", notes: nil, cost: 30)
        #expect(database.addMaintenanceEntry(service, currency: "EUR") != nil)
        #expect(database.saveOwnership(
            VehicleOwnership(vin: vin, assumption: .init(purchasePrice: 5_000, purchaseDate: prior,
                                                         annualDeclinePercent: 10)),
            currency: "SEK"
        ))

        let years = try database.annualOwnershipCosts(vin: vin, policy: .fixed, now: date(2025, 6))
        #expect(years.map(\.year) == [2025, 2024])
        let recent = try #require(years.first)
        #expect(recent.costs["NOK"]?[.fuel] == 240)
        #expect(recent.costs["EUR"]?[.maintenance] == 30)
        #expect((recent.costs["SEK"]?[.depreciation] ?? 0) > 0)
        #expect(recent.missingCosts == 1)
        #expect(years.last?.costs["EUR"]?[.fuel] == 20)
    }

    private func date(_ year: Int, _ month: Int) -> Date {
        MonthlyVehicleRollup.calendar.date(from: DateComponents(year: year, month: month, day: 1))!
    }
}
