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

    @Test @MainActor
    func manualChargesKeepTheCurrencyRecordedBeforePreferencesChangeAndPruning() throws {
        let database = VehicleDatabase.inMemory()
        let scoped = ScopedPreferences(label: "annual-manual-charging")
        let preferences = scoped.store
        preferences.marketCountry = .sweden
        preferences.currencySymbol = "kr"
        let history = HistoryWorkspace(database: database, preferences: preferences)
        let vin = "TEST-ANNUAL-MANUAL"
        let start = date(2024, 1)
        let end = start.addingTimeInterval(3_600)
        let id = history.addManualChargingSession(
            vin: vin, startedAt: start, endedAt: end, locationName: nil, place: .publicCharging,
            energyKwh: 10, totalCost: 25, pricePerKwh: nil)
        let legacy = database.charging.addManualChargingSession(
            vin: vin, startedAt: start.addingTimeInterval(7_200), endedAt: end.addingTimeInterval(7_200),
            locationName: nil, place: .publicCharging, energyKwh: 20,
            totalCost: 50, pricePerKwh: nil, currencySymbol: "kr")
        let records = database.charging.recentChargingSessions(for: vin)
        #expect(records.first { $0.id == id }?.currencyCode == "SEK")
        #expect(records.first { $0.id == id }?.currencySymbol == "kr")
        #expect(records.first { $0.id == legacy }?.currencyCode == nil)

        preferences.marketCountry = .other
        preferences.currencySymbol = "NOK"
        let now = date(2025, 1)
        let before = try #require(database.annualOwnershipCosts(vin: vin, policy: .fixed, now: now).first)
        #expect(before.costs == ["SEK": [.charging: 25]])
        #expect(before.missingCosts == 1)
        #expect(before.chargingEnergyKwh == 30)

        try database.pruneAgedHistoryOrThrow(chargingSessionsOlderThanDays: 1, now: now)
        #expect(database.charging.recentChargingSessions(for: vin).isEmpty)
        let after = try #require(database.annualOwnershipCosts(vin: vin, policy: .fixed, now: now).first)
        #expect(after.costs == before.costs)
        #expect(after.missingCosts == before.missingCosts)
        #expect(after.chargingEnergyKwh == before.chargingEnergyKwh)
    }

    @Test @MainActor
    func automaticChargeCapturesStartCurrencyAndUsesMeteredCurrencyWhenTheChargerWins() async throws {
        let database = VehicleDatabase.inMemory()
        let scoped = ScopedPreferences(label: "annual-automatic-charging")
        let preferences = scoped.store
        preferences.marketCountry = .sweden
        preferences.currencySymbol = "kr"
        preferences.storeChargingHistory = true
        let recorder = VehicleHistoryRecorder(database: database, preferences: preferences)
        let vin = "TEST-ANNUAL-AUTO"
        let start = date(2024, 1)
        let end = start.addingTimeInterval(1_800)
        recorder.record(vehicle(vin: vin, battery: 50, state: .charging, connection: .connected,
                                chargingType: .ac, powerWatts: 7_200, fetchedAt: start, reportedAt: start))
        await recorder.drain()
        preferences.currencySymbol = "NOK"
        recorder.record(vehicle(vin: vin, battery: 60, state: .complete, connection: .connected,
                                chargingType: .ac, fetchedAt: end, reportedAt: end))
        await recorder.drain()
        let record = try #require(database.charging.recentChargingSessions(for: vin).first)
        #expect(record.currencyCode == "SEK")
        #expect(record.currencySymbol == "kr")

        let now = date(2025, 1)
        let before = try #require(database.annualOwnershipCosts(vin: vin, policy: .fixed, now: now).first)
        #expect((before.costs["SEK"]?[.charging] ?? 0) > 0)
        let candidate = HomeChargingSessionCandidate(
            key: "fixture:metered", keyKind: .history, chargerID: "fixture",
            startedAt: start, endedAt: end, energyKwh: 8, energySource: "ha_session_energy_sensor",
            measuredAt: end, intervals: [], peakPowerKw: 7.2)
        let cost = HomeSessionCost(method: .intervalTibber, amount: 8, partialAmount: nil, pricedKwh: 8,
                                   missingKwh: 0, priceSource: HomeSessionPricer.tibberSource, assumptions: [],
                                   currency: "EUR")
        let result = database.charging.recordWallboxSession(
            candidate, decision: .enrich(rowID: record.id, vin: vin), cost: cost, locationName: nil)
        #expect(result?.kind == .enriched)

        let after = try #require(database.annualOwnershipCosts(vin: vin, policy: .fixed, now: now).first)
        #expect(after.costs == ["EUR": [.charging: 8]])
        #expect(after.missingCosts == 0)
    }

    private func date(_ year: Int, _ month: Int) -> Date {
        MonthlyVehicleRollup.calendar.date(from: DateComponents(year: year, month: month, day: 1))!
    }
}
