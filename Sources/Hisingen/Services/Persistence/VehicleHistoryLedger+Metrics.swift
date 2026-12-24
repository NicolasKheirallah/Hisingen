import Foundation
import OSLog
@testable import HisingenDomain

// MARK: - Metric log

/// The kinds of reading the metric log holds. Each is something Hisingen already receives on
/// every refresh but used to discard, so a question like "how much did the car lose while parked"
/// had no data behind it. Rows are written only when the reading changes, so the table stays small.
enum VehicleMetric: String, Sendable {
    /// Battery state of charge: `value` is the percentage, `text` is `plugged` or `parked`.
    case batteryLevel = "soc"
    /// The software version the car reported: `text` is the version string.
    case softwareVersion = "software_version"
    /// Energy used since the last charge: `value` is the total in Wh, `text` the JSON split
    /// (`EnergyBreakdownSample`).
    case energySinceCharge = "energy_since_charge"
    /// The reader's own note on one charging session: `ref` is the session id, `text` the note.
    case sessionNote = "session_note"
    /// The car's own average consumption since the last charge, in kWh per 100 km.
    case consumptionSinceCharge = "consumption_since_charge"
    /// Power the home charger itself reported while a session ran, in kW.
    case chargerPower = "charger_power"
    /// Seconds until a reading showed a command's effect: `ref` is the command audit id.
    case commandConfirmation = "command_confirmation_seconds"
}

extension VehicleHistoryLedger {
    /// Minimum change in charge level, and longest silence, between two stored battery readings.
    static let batteryLevelMinimumStep = 1.0
    static let batteryLevelHeartbeat: TimeInterval = 30 * 60
    static let energyBreakdownHeartbeat: TimeInterval = 60 * 60

    @discardableResult
    func recordMetric(vin: String, metric: VehicleMetric, value: Double? = nil, text: String? = nil,
                      ref: String? = nil, timestamp: Date = Date()) -> Bool {
        do {
            try sql.query(sql: """
                INSERT INTO vehicle_metric_log (vin, timestamp, metric, value, text, ref)
                VALUES (?, ?, ?, ?, ?, ?);
                """, bindings: { stmt in
                try stmt.bindText(vin, at: 1)
                try stmt.bindDate(timestamp, at: 2)
                try stmt.bindText(metric.rawValue, at: 3)
                try stmt.bindDouble(value, at: 4)
                try stmt.bindText(text, at: 5)
                try stmt.bindText(ref, at: 6)
                try stmt.executeUpdate()
            }) { _ in }
            return true
        } catch {
            logger.error("Metric insert failed: \(error, privacy: .public)")
            return false
        }
    }

    func lastMetric(vin: String, metric: VehicleMetric, ref: String? = nil) -> VehicleMetricRecord? {
        let refClause = ref == nil ? "" : " AND ref = ?"
        let query = """
        SELECT id, vin, timestamp, metric, value, text, ref FROM vehicle_metric_log
        WHERE vin = ? AND metric = ?\(refClause) ORDER BY timestamp DESC, id DESC LIMIT 1;
        """
        let rows: [VehicleMetricRecord]? = try? sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindText(metric.rawValue, at: 2)
            if let ref { try stmt.bindText(ref, at: 3) }
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: Self.metricRow)
        }
        return rows?.first
    }

    /// Oldest first, so a series can be walked in time order. A series longer than `limit` loses its
    /// oldest rows.
    func metrics(for vin: String, metric: VehicleMetric, since: Date? = nil, until: Date? = nil,
                 limit: Int = 20_000) -> [VehicleMetricRecord] {
        let dateClause = (since == nil ? "" : " AND timestamp >= ?") + (until == nil ? "" : " AND timestamp <= ?")
        let query = """
        SELECT id, vin, timestamp, metric, value, text, ref FROM vehicle_metric_log
        WHERE vin = ? AND metric = ?\(dateClause) ORDER BY timestamp DESC, id DESC LIMIT ?;
        """
        let newestFirst: [VehicleMetricRecord] = (try? sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindText(metric.rawValue, at: 2)
            var index: Int32 = 3
            for date in [since, until].compactMap({ $0 }) {
                try stmt.bindDate(date, at: index)
                index += 1
            }
            try stmt.bindInt64(Int64(max(1, limit)), at: index)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: Self.metricRow)
        }) ?? []
        return newestFirst.reversed()
    }

    private static func metricRow(_ stmt: SQLiteStatement) -> VehicleMetricRecord? {
        guard let id = stmt.columnInt64(at: 0), let vin = stmt.columnText(at: 1),
              let timestamp = stmt.columnDate(at: 2), let metric = stmt.columnText(at: 3) else { return nil }
        return VehicleMetricRecord(id: id, vin: vin, timestamp: timestamp, metric: metric,
                                   value: stmt.columnDouble(at: 4), text: stmt.columnText(at: 5),
                                   ref: stmt.columnText(at: 6))
    }

    // MARK: Gated writers

    /// Stores the charge level when it moved by a point or more, when the plugged state flipped,
    /// or after 30 quiet minutes, so a parked car still shows a slow slope.
    @discardableResult
    func recordBatteryLevel(vin: String, percentage: Double, plugged: Bool,
                            exporting: Bool = false, timestamp: Date = Date()) -> Bool {
        // "exporting" keeps power taken out of the battery apart from charging and parked drain.
        let text = exporting ? "exporting" : (plugged ? "plugged" : "parked")
        if let last = lastMetric(vin: vin, metric: .batteryLevel), let lastValue = last.value {
            let quiet = timestamp.timeIntervalSince(last.timestamp) < Self.batteryLevelHeartbeat
            if quiet, abs(percentage - lastValue) < Self.batteryLevelMinimumStep, last.text == text { return false }
        }
        return recordMetric(vin: vin, metric: .batteryLevel, value: percentage, text: text, timestamp: timestamp)
    }

    @discardableResult
    func recordSoftwareVersion(vin: String, version: String, timestamp: Date = Date()) -> Bool {
        let trimmed = version.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return false }
        if lastMetric(vin: vin, metric: .softwareVersion)?.text == trimmed { return false }
        return recordMetric(vin: vin, metric: .softwareVersion, text: trimmed, timestamp: timestamp)
    }

    /// Stores the energy split since the last charge at most hourly. The total only grows until the
    /// next charge, so the latest row of each cycle is that cycle's final tally.
    @discardableResult
    func recordEnergyBreakdown(vin: String, sample: EnergyBreakdownSample, timestamp: Date = Date()) -> Bool {
        guard sample.total > 0, let json = try? JSONEncoder().encode(sample),
              let text = String(data: json, encoding: .utf8) else { return false }
        if let last = lastMetric(vin: vin, metric: .energySinceCharge),
           timestamp.timeIntervalSince(last.timestamp) < Self.energyBreakdownHeartbeat,
           last.value == sample.total { return false }
        return recordMetric(vin: vin, metric: .energySinceCharge, value: sample.total, text: text, timestamp: timestamp)
    }

    /// Stores the car's since-charge average when it moves. The last value before the next charge is
    /// what that whole cycle used.
    @discardableResult
    func recordConsumptionSinceCharge(vin: String, kwhPer100Km: Double, timestamp: Date = Date()) -> Bool {
        guard HistoryInsights.efficiencyBounds.contains(kwhPer100Km) else { return false }
        if let last = lastMetric(vin: vin, metric: .consumptionSinceCharge)?.value,
           abs(last - kwhPer100Km) < 0.05 { return false }
        return recordMetric(vin: vin, metric: .consumptionSinceCharge, value: kwhPer100Km, timestamp: timestamp)
    }

    /// Stores charger-reported power once a minute at most, and only while the charger is delivering.
    @discardableResult
    func recordChargerPower(vin: String, kilowatts: Double, timestamp: Date = Date()) -> Bool {
        guard kilowatts >= 0 else { return false }
        if let last = lastMetric(vin: vin, metric: .chargerPower),
           timestamp.timeIntervalSince(last.timestamp) < 60, last.value == kilowatts { return false }
        return recordMetric(vin: vin, metric: .chargerPower, value: kilowatts, timestamp: timestamp)
    }

    // MARK: Session notes

    /// The newest note per session id. An empty note clears it (the newest row wins).
    func sessionNotes(for vin: String) -> [String: String] {
        var notes: [String: String] = [:]
        for record in metrics(for: vin, metric: .sessionNote) {
            guard let ref = record.ref else { continue }
            if let text = record.text, !text.isEmpty { notes[ref] = text } else { notes.removeValue(forKey: ref) }
        }
        return notes
    }

    @discardableResult
    func setSessionNote(_ note: String, sessionID: String, vin: String) -> Bool {
        let trimmed = note.trimmingCharacters(in: .whitespacesAndNewlines)
        let current = sessionNotes(for: vin)[sessionID] ?? ""
        guard trimmed != current else { return true }
        return recordMetric(vin: vin, metric: .sessionNote, text: String(trimmed.prefix(280)), ref: sessionID)
    }
}
