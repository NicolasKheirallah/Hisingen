import Foundation
import Testing
@testable import Hisingen

struct MonthlyHistoryRollupTests {
    private let vin = "VIN-A"

    private func date(_ month: Int, _ day: Int) -> Date {
        MonthlyVehicleRollup.calendar.date(from: DateComponents(year: 2024, month: month, day: day))!
    }

    private func record(
        _ database: VehicleDatabase, vin: String = "VIN-A", at date: Date, odometer: Double?, temperature: Double?
    ) throws {
        try database.db.query(sql: """
            INSERT INTO telemetry_logs (vin, timestamp, odometer_km, ambient_temp_c)
            VALUES (?, ?, ?, ?);
            """) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindDate(date, at: 2)
            try stmt.bindDouble(odometer, at: 3)
            try stmt.bindDouble(temperature, at: 4)
            try stmt.executeUpdate()
        } process: { _ in }
    }

    private func charge(
        _ database: VehicleDatabase, id: String, at date: Date, energy: Double,
        currency: String?, cost: Double?, spot: Double? = nil, manual: Bool = false
    ) throws {
        try database.db.query(sql: """
            INSERT INTO charging_sessions (id, vin, started_at, ended_at, start_soc, end_soc, created_at,
                energy_delivered_kwh, currency_symbol, estimated_cost, spot_estimated_cost, cost_manually_edited, lifecycle_state)
            VALUES (?, ?, ?3, ?3 + 3600, 40, 70, ?3, ?4, ?5, ?6, ?7, ?8, 'completed');
            """) { stmt in
            try stmt.bindText(id, at: 1)
            try stmt.bindText(vin, at: 2)
            try stmt.bindDate(date, at: 3)
            try stmt.bindDouble(energy, at: 4)
            try stmt.bindText(currency, at: 5)
            try stmt.bindDouble(cost, at: 6)
            try stmt.bindDouble(spot, at: 7)
            try stmt.bindInt64(manual ? 1 : 0, at: 8)
            try stmt.executeUpdate()
        } process: { _ in }
    }

    @Test
    func monthTotalsSurvivePartialPrunesWithoutDoubleCounting() throws {
        let database = VehicleDatabase.inMemory()
        try record(database, at: date(1, 31), odometer: 100, temperature: 4)
        try record(database, at: date(2, 1), odometer: 105, temperature: 8)
        try record(database, at: date(2, 6), odometer: 105, temperature: nil)
        try record(database, at: date(2, 11), odometer: 112, temperature: 12)
        try record(database, at: date(2, 12), odometer: nil, temperature: 16)
        try record(database, vin: "VIN-B", at: date(2, 6), odometer: 820, temperature: 22)
        try charge(database, id: "one", at: date(2, 1), energy: 8, currency: "EUR", cost: 14, manual: true)
        try charge(database, id: "two", at: date(2, 11), energy: 12, currency: "SEK", cost: 30, spot: 10)
        try charge(database, id: "unpriced", at: date(2, 12), energy: 4, currency: nil, cost: nil)

        let before = try database.monthlyHistory.months(for: vin)
        let february = try #require(before.last)
        #expect(february.month == "2024-02")
        #expect(february.distanceKm == 12)
        #expect(february.chargingEnergyKwh == 24)
        #expect(february.ambientTemperatureCelsius == 12)
        #expect(february.chargingCosts(policy: .fixed) == ["EUR": 14, "SEK": 30])
        #expect(february.unpricedSessions(policy: .fixed) == 1)
        var automatic = ElectricityRatePolicy.fixed
        automatic.mode = .automatic
        automatic.markupOrePerKwh = 25
        #expect(february.chargingCosts(policy: automatic) == ["EUR": 14, "SEK": 16.25])

        try database.pruneAgedHistoryOrThrow(
            chargingSessionsOlderThanDays: 12, sampleRetentionDays: 12, now: date(2, 21)
        )
        #expect(database.recordCounts().telemetry == 2)
        #expect(database.recordCounts().chargingSessions == 2)
        #expect(try database.monthlyHistory.months(for: vin) == before)
        let other = try #require(database.monthlyHistory.months(for: "VIN-B").first)
        #expect(other.distanceKm == nil)
        #expect(other.ambientTemperatureCelsius == 22)

        try database.pruneAgedHistoryOrThrow(
            chargingSessionsOlderThanDays: 12, sampleRetentionDays: 12, now: date(2, 21)
        )
        #expect(try database.monthlyHistory.months(for: vin) == before)

        try database.pruneAgedHistoryOrThrow(
            chargingSessionsOlderThanDays: 1, sampleRetentionDays: 1, now: date(3, 1)
        )
        #expect(database.recordCounts().telemetry == 0)
        #expect(database.recordCounts().chargingSessions == 0)
        #expect(try database.monthlyHistory.months(for: vin) == before)

        try record(database, at: date(3, 2), odometer: 120, temperature: nil)
        let after = try database.monthlyHistory.months(for: vin)
        #expect(after.last?.distanceKm == 8)
        #expect(after.last?.ambientTemperatureCelsius == nil)
        let csv = MonthlyVehicleRollup.csv(after, policy: automatic)
        #expect(csv.contains("2024-02,12.00,24.00,12.0,14.00,EUR,1"))
        #expect(csv.contains("2024-02,,,,16.25,SEK,"))
    }

    @Test
    func manualPruneIncludesArchiveInBackupAndErasesOnlyRequestedVehicles() throws {
        let database = VehicleDatabase.inMemory()
        try record(database, at: date(1, 2), odometer: 100, temperature: 4)
        try record(database, vin: "VIN-B", at: date(1, 2), odometer: 200, temperature: 5)
        try database.pruneHistoricalSamplesOrThrow(olderThanDays: 30, now: date(3, 1))
        #expect(database.recordCounts().telemetry == 0)

        let backup = try database.exportBackupJSON(includeCoordinates: false)
        let payload = try #require(JSONSerialization.jsonObject(with: backup) as? [String: Any])
        let archived = try #require(payload["monthlyVehicleRollups"] as? [[String: Any]])
        #expect(archived.compactMap { $0["vin"] as? String } == [vin, "VIN-B"])
        #expect(archived.allSatisfy { $0["latitude"] == nil && $0["longitude"] == nil })

        try database.wipeVehicleOrThrow(for: vin)
        #expect(try database.monthlyHistory.months(for: vin).isEmpty)
        #expect(try database.monthlyHistory.months(for: "VIN-B").count == 1)
        try record(database, at: date(3, 2), odometer: 300, temperature: 6)
        let newMonth = try #require(database.monthlyHistory.months(for: vin).first)
        #expect(newMonth.distanceKm == nil)
        try database.wipeFleetOrThrow()
        #expect(try database.monthlyHistory.archivedMonths().isEmpty)
        #expect(database.recordCounts().telemetry == 0)
    }

    @Test
    func failedDeletionRollsBackTheArchive() throws {
        let database = VehicleDatabase.inMemory()
        try record(database, at: date(1, 1), odometer: 100, temperature: 4)
        try database.db.execute(sql: """
            CREATE TRIGGER fail_prune BEFORE DELETE ON telemetry_logs
            BEGIN SELECT RAISE(ABORT, 'simulated retention failure'); END;
            """)
        #expect(throws: SQLiteError.self) {
            try database.pruneHistoricalSamplesOrThrow(olderThanDays: 30, now: date(3, 1))
        }
        #expect(database.recordCounts().telemetry == 1)
        #expect(try database.monthlyHistory.archivedMonths().isEmpty)
        try database.db.execute(sql: "DROP TRIGGER fail_prune;")
        try database.pruneHistoricalSamplesOrThrow(olderThanDays: 30, now: date(3, 1))
        #expect(try database.monthlyHistory.months(for: vin).first?.temperatureCount == 1)
    }
}
