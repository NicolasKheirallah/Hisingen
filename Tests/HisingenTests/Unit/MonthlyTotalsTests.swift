import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Monthly totals outlive the rows they were counted from")
struct MonthlyTotalsTests {
    private let vin = "MONTHLY-TOTALS-VIN"
    private let day: TimeInterval = 86_400

    private func telemetry(_ handle: SQLiteDatabase, _ odometer: Double, daysAgo: Double) throws {
        let time = Date().timeIntervalSince1970 - daysAgo * day
        try handle.execute(sql: "INSERT INTO telemetry_logs (vin, timestamp, odometer_km) VALUES ('\(vin)', \(time), \(odometer));")
    }

    private func charge(_ database: VehicleDatabase, kwh: Double, cost: Double, currency: String = "kr", daysAgo: Double) {
        let start = Date().addingTimeInterval(-daysAgo * day)
        _ = database.charging.addManualChargingSession(
            vin: vin, startedAt: start, endedAt: start.addingTimeInterval(3_600), locationName: nil, place: .home,
            energyKwh: kwh, totalCost: cost, pricePerKwh: nil, currencySymbol: currency)
    }

    private func sum(_ database: VehicleDatabase) -> MonthlyVehicleTotals {
        database.history.monthlyTotals(for: vin, policy: .fixed).values.reduce(into: MonthlyVehicleTotals()) { $0.add($1) }
    }

    @Test("Pruning changes no total, however often it runs")
    func pruningKeepsTotals() throws {
        let handle = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: handle)
        for (odometer, age) in [(1_000.0, 800.0), (4_000, 500), (4_600, 100), (5_000, 40), (5_250, 1)] {
            try telemetry(handle, odometer, daysAgo: age)
        }
        charge(database, kwh: 40, cost: 80, daysAgo: 790)
        charge(database, kwh: 10, cost: 5, currency: "EUR", daysAgo: 780)
        charge(database, kwh: 20, cost: 30, daysAgo: 10)
        let before = sum(database)
        #expect(before.distanceKm == 4_250)
        #expect(before.energyKwh == 70)
        #expect(before.costs == ["kr": 110, "€": 5])

        try database.pruneAgedHistoryOrThrow(sampleRetentionDays: 90)
        try database.pruneAgedHistoryOrThrow(sampleRetentionDays: 90)

        #expect(database.recordCounts().telemetry == 2)
        #expect(database.recordCounts().chargingSessions == 1)
        #expect(sum(database) == before)

        // A shorter retention later moves more rows into the archive without counting any twice.
        try database.pruneAgedHistoryOrThrow(sampleRetentionDays: 30)
        #expect(database.recordCounts().telemetry == 1)
        #expect(sum(database) == before)
    }

    @Test("The manual prune archives distance too")
    func manualPruneKeepsDistance() throws {
        let handle = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: handle)
        for (odometer, age) in [(1_000.0, 200.0), (1_700, 120), (2_000, 5)] { try telemetry(handle, odometer, daysAgo: age) }
        try database.pruneHistoricalSamplesOrThrow(olderThanDays: 90)
        #expect(database.recordCounts().telemetry == 1)
        #expect(sum(database).distanceKm == 1_000)
    }

    @Test("An unreadable archive stops the prune instead of being overwritten")
    func unreadableArchiveStopsPrune() throws {
        let handle = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: handle)
        charge(database, kwh: 40, cost: 80, daysAgo: 790)
        let month = MonthlyVehicleTotals.monthKey(Date().addingTimeInterval(-790 * day))
        try handle.execute(sql: "INSERT INTO monthly_vehicle_rollups VALUES ('\(vin)', '\(month)', x'00');")
        #expect(throws: (any Error).self) { try database.pruneAgedHistoryOrThrow(sampleRetentionDays: 90) }
        #expect(database.recordCounts().chargingSessions == 1)
    }

    @Test("Cost per kilometre uses energy from the same months as the distance")
    func comparableUseSharesOneWindow() throws {
        let handle = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: handle)
        charge(database, kwh: 900, cost: 900, daysAgo: 600)
        charge(database, kwh: 30, cost: 30, daysAgo: 20)
        try telemetry(handle, 10_000, daysAgo: 80)
        try telemetry(handle, 10_200, daysAgo: 2)
        let use = try #require(database.history.lifetime(vin: vin, hasCombustionEngine: false).comparableUse)
        #expect(use.distanceKm == 200)
        #expect(use.energyKwh == 30)
    }

    @Test("Odometer glitches add no distance")
    func glitchesAreIgnored() {
        var distance = OdometerDistance()
        let start = Date(timeIntervalSince1970: 1_780_000_000)
        for (index, km) in [1_000, 1_100, 0, 40, 1_100, 5_000_000, 1_150].enumerated() {
            distance.observe(Double(km), at: start.addingTimeInterval(Double(index) * 60))
        }
        #expect(distance.months.values.reduce(0) { $0 + $1.distanceKm } == 150)
    }

    @Test("Years sum their months, newest first")
    func yearsSumMonths() {
        let months = ["2025-12": MonthlyVehicleTotals(sessions: 1, energyKwh: 5), "2026-01": .init(sessions: 1, energyKwh: 2),
                      "2026-02": .init(sessions: 2, energyKwh: 3)]
        let years = VehicleHistoryLedger.yearTotals(from: months)
        #expect(years.map(\.year) == [2026, 2025])
        #expect(years.first?.totals.energyKwh == 5)
    }

    @Test("Erasing a vehicle removes its archive, and a backup carries it")
    func eraseAndBackup() throws {
        let handle = try SQLiteDatabase.inMemory()
        let database = VehicleDatabase(database: handle)
        for (odometer, age) in [(1_000.0, 200.0), (1_700, 120), (2_000, 5)] { try telemetry(handle, odometer, daysAgo: age) }
        try database.pruneAgedHistoryOrThrow(sampleRetentionDays: 90)
        let backup = String(decoding: try database.exportBackupJSON(includeCoordinates: false), as: UTF8.self)
        #expect(backup.contains("monthlyTotals"))
        #expect(backup.contains("\"distanceKm\" : 700"))
        try database.wipeVehicleOrThrow(for: vin)
        #expect(try database.archivedMonthsAll().isEmpty)
        #expect(sum(database) == MonthlyVehicleTotals())
    }
}
