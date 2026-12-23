import Foundation
@testable import HisingenDomain

/// What one calendar month added up to, kept after the rows it was counted from age out.
/// Holds sums only: no positions, no session times, no location names.
struct MonthlyVehicleTotals: Codable, Equatable, Sendable {
    var sessions = 0
    var energyKwh = 0.0
    /// Keyed by the currency the app shows, because kronor and euro cannot share a sum.
    var costs: [String: Double] = [:]
    var distanceKm = 0.0
    /// The first odometer reading behind `distanceKm`.
    var distanceSince: Date?
    /// Home sessions, and those whose charge could be compared with charging at plug-in. Absent in
    /// rows archived before this was kept.
    var homeSessions: Int?
    var savings: ChargingSavings.Sums?

    mutating func add(_ other: MonthlyVehicleTotals) {
        sessions += other.sessions
        energyKwh += other.energyKwh
        costs.merge(other.costs, uniquingKeysWith: +)
        distanceKm += other.distanceKm
        distanceSince = [distanceSince, other.distanceSince].compactMap { $0 }.min()
        if let more = other.homeSessions { homeSessions = (homeSessions ?? 0) + more }
        if let more = other.savings {
            var sums = savings ?? ChargingSavings.Sums()
            sums.add(more)
            savings = sums
        }
    }

    mutating func add(_ session: HistoricalChargingSession, policy: ElectricityRatePolicy) {
        sessions += 1
        energyKwh += session.energyDeliveredKwh
        if session.place == .home {
            homeSessions = (homeSessions ?? 0) + 1
            if !session.costManuallyEdited, let spot = session.spotEstimatedCost, let immediate = session.immediateSpotCost {
                var sums = savings ?? ChargingSavings.Sums()
                sums.add(.init(sessions: 1, energyKwh: session.energyDeliveredKwh, spotSek: spot, immediateSpotSek: immediate))
                savings = sums
            }
        }
        if let cost = session.recordedCostAndCurrency(policy: policy, fallbackCurrency: nil),
           let currency = cost.currency, cost.amount.isFinite {
            costs[currency, default: 0] += cost.amount
        }
    }

    /// `2026-03`. Gregorian whatever calendar the reader uses, so a stored key never changes meaning.
    static func monthKey(_ date: Date, timeZone: TimeZone = .current) -> String {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        let parts = calendar.dateComponents([.year, .month], from: date)
        return String(format: "%04d-%02d", parts.year ?? 0, parts.month ?? 0)
    }
}

/// Turns odometer readings into distance per month. Each increase belongs to the month it was seen in.
struct OdometerDistance {
    private(set) var months: [String: MonthlyVehicleTotals] = [:]
    private(set) var latestKm: Double?

    init(anchorKm: Double? = nil) { latestKm = anchorKm }

    mutating func observe(_ km: Double, at date: Date) {
        guard km.isFinite, km > 0 else { return }
        guard let latest = latestKm else {
            latestKm = km
            months[MonthlyVehicleTotals.monthKey(date), default: .init()].distanceSince = date
            return
        }
        // A reading that falls back, or leaps further than any car drives, is a provider glitch.
        guard km > latest, km - latest < 1_000_000 else { return }
        months[MonthlyVehicleTotals.monthKey(date), default: .init()].distanceKm += km - latest
        latestKm = km
    }
}

extension VehicleDatabase {
    // MARK: - Archiving, called by retention inside its own transaction

    /// Adds the distance in every telemetry row older than `cutoff` to its month, and remembers
    /// the last odometer reading so the next row that stays continues from it.
    func archiveDistance(before cutoff: Date) throws {
        let vins = try db.query(
            sql: "SELECT DISTINCT vin FROM telemetry_logs WHERE timestamp < ? AND odometer_km > 0;",
            bindings: { try $0.bindDate(cutoff, at: 1) },
            process: { try Self.texts($0) })
        for vin in vins {
            let anchor = try db.query(
                sql: "SELECT odometer_km FROM monthly_odometer_anchors WHERE vin = ?;",
                bindings: { try $0.bindText(vin, at: 1) },
                process: { try $0.stepOrThrow() ? $0.columnDouble(at: 0) : nil })
            let distance = try db.query(
                sql: """
                SELECT timestamp, odometer_km FROM telemetry_logs
                WHERE vin = ? AND timestamp < ? AND odometer_km > 0 ORDER BY timestamp ASC;
                """,
                bindings: { try $0.bindText(vin, at: 1); try $0.bindDate(cutoff, at: 2) },
                process: { try Self.distance($0, from: OdometerDistance(anchorKm: anchor)) })
            for (month, totals) in distance.months { try addMonthlyTotals(totals, vin: vin, month: month) }
            guard let latest = distance.latestKm else { continue }
            _ = try db.query(
                sql: "INSERT OR REPLACE INTO monthly_odometer_anchors (vin, archived_before, odometer_km) VALUES (?, ?, ?);",
                bindings: {
                    try $0.bindText(vin, at: 1)
                    try $0.bindDate(cutoff, at: 2)
                    try $0.bindDouble(latest, at: 3)
                    try $0.executeUpdate()
                }, process: { _ in })
        }
    }

    /// The charging totals of every session about to age out. Read before the prune transaction.
    func chargingTotals(before cutoff: Date, policy: ElectricityRatePolicy) throws -> [String: [String: MonthlyVehicleTotals]] {
        let vins = try db.query(
            sql: "SELECT DISTINCT vin FROM charging_sessions WHERE started_at < ?;",
            bindings: { try $0.bindDate(cutoff, at: 1) },
            process: { try Self.texts($0) })
        var totals: [String: [String: MonthlyVehicleTotals]] = [:]
        for vin in vins {
            for session in try charging.recentChargingSessionsOrThrow(for: vin, limit: .max, before: cutoff) {
                totals[vin, default: [:]][MonthlyVehicleTotals.monthKey(session.startedAt), default: .init()]
                    .add(session, policy: policy)
            }
        }
        return totals
    }

    func addMonthlyTotals(_ totals: MonthlyVehicleTotals, vin: String, month: String) throws {
        var merged = totals
        let stored = try db.query(
            sql: "SELECT payload FROM monthly_vehicle_rollups WHERE vin = ? AND month = ?;",
            bindings: { try $0.bindText(vin, at: 1); try $0.bindText(month, at: 2) },
            process: { try $0.stepOrThrow() ? $0.columnBlob(at: 0) : nil })
        // An unreadable payload stops the prune: overwriting it would lose the only copy.
        if let stored { merged.add(try JSONDecoder().decode(MonthlyVehicleTotals.self, from: stored)) }
        let payload = try JSONEncoder().encode(merged)
        _ = try db.query(
            sql: "INSERT OR REPLACE INTO monthly_vehicle_rollups (vin, month, payload) VALUES (?, ?, ?);",
            bindings: {
                try $0.bindText(vin, at: 1)
                try $0.bindText(month, at: 2)
                try $0.bindBlob(payload, at: 3)
                try $0.executeUpdate()
            }, process: { _ in })
    }

    struct ArchivedMonth: Encodable, Equatable, Sendable {
        let vin: String
        let month: String
        let totals: MonthlyVehicleTotals
    }

    func archivedMonthsAll() throws -> [ArchivedMonth] {
        try db.readQuery(sql: "SELECT vin, month, payload FROM monthly_vehicle_rollups ORDER BY vin, month;") { stmt in
            var rows: [ArchivedMonth] = []
            while try stmt.stepOrThrow() {
                guard let vin = stmt.columnText(at: 0), let month = stmt.columnText(at: 1),
                      let payload = stmt.columnBlob(at: 2) else { continue }
                rows.append(ArchivedMonth(vin: vin, month: month,
                                          totals: try JSONDecoder().decode(MonthlyVehicleTotals.self, from: payload)))
            }
            return rows
        }
    }

    private static func texts(_ stmt: SQLiteStatement) throws -> [String] {
        var values: [String] = []
        while try stmt.stepOrThrow() { if let text = stmt.columnText(at: 0) { values.append(text) } }
        return values
    }

    static func distance(_ stmt: SQLiteStatement, from start: OdometerDistance) throws -> OdometerDistance {
        var distance = start
        while try stmt.stepOrThrow() {
            if let date = stmt.columnDate(at: 0), let km = stmt.columnDouble(at: 1) { distance.observe(km, at: date) }
        }
        return distance
    }
}

// MARK: - Reading archived and current rows together

extension VehicleHistoryLedger {
    struct YearTotals: Identifiable, Equatable, Sendable {
        var id: Int { year }
        let year: Int
        var totals: MonthlyVehicleTotals
    }

    /// Every month on record: the archived sums plus the rows that have not aged out yet.
    func monthlyTotals(for vin: String, policy: ElectricityRatePolicy) -> [String: MonthlyVehicleTotals] {
        var months = (try? sql.readQuery(
            sql: "SELECT month, payload FROM monthly_vehicle_rollups WHERE vin = ?;",
            bindings: { try $0.bindText(vin, at: 1) },
            process: { stmt -> [String: MonthlyVehicleTotals] in
                var rows: [String: MonthlyVehicleTotals] = [:]
                while try stmt.stepOrThrow() {
                    guard let month = stmt.columnText(at: 0), let payload = stmt.columnBlob(at: 1),
                          let totals = try? JSONDecoder().decode(MonthlyVehicleTotals.self, from: payload) else { continue }
                    rows[month] = totals
                }
                return rows
            })) ?? [:]
        let anchor = (try? sql.readQuery(
            sql: "SELECT odometer_km FROM monthly_odometer_anchors WHERE vin = ?;",
            bindings: { try $0.bindText(vin, at: 1) },
            process: { try $0.stepOrThrow() ? $0.columnDouble(at: 0) : nil })) ?? nil
        let distance = try? sql.readQuery(
            sql: "SELECT timestamp, odometer_km FROM telemetry_logs WHERE vin = ? AND odometer_km > 0 ORDER BY timestamp ASC;",
            bindings: { try $0.bindText(vin, at: 1) },
            process: { try VehicleDatabase.distance($0, from: OdometerDistance(anchorKm: anchor)) })
        for (month, totals) in distance?.months ?? [:] { months[month, default: .init()].add(totals) }
        for session in charging.recentChargingSessions(for: vin, limit: .max) {
            months[MonthlyVehicleTotals.monthKey(session.startedAt), default: .init()].add(session, policy: policy)
        }
        return months
    }

    static func yearTotals(from months: [String: MonthlyVehicleTotals]) -> [YearTotals] {
        var years: [Int: MonthlyVehicleTotals] = [:]
        for (month, totals) in months {
            guard let year = Int(month.prefix(4)) else { continue }
            years[year, default: .init()].add(totals)
        }
        return years.map { YearTotals(year: $0.key, totals: $0.value) }.sorted { $0.year > $1.year }
    }

    /// Energy, fuel and distance over the same stretch of time. Charging sessions are kept far
    /// longer than odometer readings, so dividing all recorded energy by the recorded distance
    /// would overstate the cost per kilometre several times over.
    struct ComparableUse: Equatable, Sendable {
        var since: Date
        var distanceKm: Double
        var energyKwh: Double
        var fuelCost: Double
    }

    func comparableUse(for vin: String, months: [String: MonthlyVehicleTotals]) -> ComparableUse? {
        guard let since = months.values.compactMap(\.distanceSince).min() else { return nil }
        let sinceMonth = MonthlyVehicleTotals.monthKey(since)
        let partial = charging.recentChargingSessions(for: vin, limit: .max, since: since)
            .filter { MonthlyVehicleTotals.monthKey($0.startedAt) == sinceMonth }
        let later = months.filter { $0.key > sinceMonth }.values
        return ComparableUse(
            since: since,
            distanceKm: months.values.reduce(0) { $0 + $1.distanceKm },
            energyKwh: later.reduce(0) { $0 + $1.energyKwh } + partial.reduce(0) { $0 + $1.energyDeliveredKwh },
            fuelCost: lifetimeFuelCost(for: vin, since: since))
    }
}
