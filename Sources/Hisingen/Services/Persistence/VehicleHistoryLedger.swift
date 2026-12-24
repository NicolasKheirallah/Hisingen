import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// The Vehicle History ledger – one typed read interface over the local history tables.
///
/// Owns every *read* over `battery_health_history`, `air_quality_history`, `telemetry_logs`,
/// `vehicle_activity`, `trip_tags`, `remote_commands_log`, `connectivity_history`,
/// `cabin_climate_history`, and `fuel_entries`, including the CSV exporters and the
/// freshness-window / row-cap policy that used to be re-derived at every call site.
/// `VehicleDatabase` keeps the schema, the heartbeat-gated writers, and the cross-table
/// operations (wipe, prune, backup, counts); `ChargingSessionLedger` owns the charging
/// tables. Charging-session reads for the Info bundle delegate to that ledger.
final class VehicleHistoryLedger: Sendable {
    let sql: SQLiteDatabase
    var logger: Logger { AppLog.logger("database") }
    let charging: ChargingSessionLedger

    init(sql: SQLiteDatabase, charging: ChargingSessionLedger) {
        self.sql = sql
        self.charging = charging
    }

    // MARK: - Read models

    struct Comparison: Sendable {
        let distanceKm: Double
        let energyKwh: Double
        let averageConsumption: Double?
    }

    /// One dashboard refresh's worth of records, already filtered to the selected range with
    /// truncation and out-of-range bookkeeping applied.
    struct DashboardSnapshot: Sendable {
        var trips: [TripHistoryEntry] = []
        var reportTrips: [TripHistoryEntry] = []
        /// Every session read, in the period or before it, for comparisons and the year.
        var reportSessions: [HistoricalChargingSession] = []
        /// When this car's recording began, however little of it the period covers.
        var recordedSince: Date?
        /// Days the reader logged work on the tyres, for the markers on the consumption chart.
        var tyreWork: [Date] = []
        var tripPurposes: [String: TripPurpose] = [:]
        var chargingSessions: [HistoricalChargingSession] = []
        var commands: [RemoteCommandAuditRecord] = []
        var activities: [VehicleActivity] = []
        var airQualityRecords: [AirQualityRecord] = []
        var tyrePressureRecords: [TyrePressureRecord] = []
        var warningEvents: [VehicleDatabase.WarningEventRecord] = []
        var telemetryRecords: [HistoricalTelemetryRecord] = []
        var anomalousSessionIDs: Set<String> = []
        /// Charge level readings in the period, oldest first, for the battery-level chart and parked drain.
        var batteryLevels: [VehicleMetricRecord] = []
        /// Every software version the car has reported, oldest first (period-independent).
        var softwareVersions: [VehicleMetricRecord] = []
        /// Energy-used-since-charge readings in the period, oldest first.
        var energySamples: [VehicleMetricRecord] = []
        /// What the car used from one charge to the next, one point per charge cycle that ended in the period.
        var consumptionBetweenCharges: [HistoryInsights.EfficiencyPoint] = []
        var sessionNotes: [String: String] = [:]
        var tripDetails: [String: TripDetails] = [:]
        var tripMarks: [String: TripCorrection.Mark] = [:]
        var namedPlaces: [NamedPlace] = []
        var tripExtras: [TripExtra] = []
        /// Hourly "the app was running" marks in the period, for the recording-coverage strip.
        var coverageTimestamps: [Date] = []
        var thisMonth = Comparison(distanceKm: 0, energyKwh: 0, averageConsumption: nil)
        var lastMonth = Comparison(distanceKm: 0, energyKwh: 0, averageConsumption: nil)
        var thisYear = Comparison(distanceKm: 0, energyKwh: 0, averageConsumption: nil)
        var lastYear = Comparison(distanceKm: 0, energyKwh: 0, averageConsumption: nil)
        /// True when the database holds trips/sessions/commands/air-quality outside the
        /// selected range – lets the empty state say "nothing in this range" rather than
        /// "nothing recorded".
        var hasHistoryOutsideRange = false
        /// Set when a query hit its row cap inside the period: everything from this date on is
        /// complete, and older rows were not read.
        var completeSince: Date?
        /// True when the store could not be read at all.
        ///
        /// The readers below are `try?` so that one unreadable table cannot take the whole tab
        /// down, but swallowing the error entirely made a locked or corrupt database look
        /// exactly like an empty one, and the UI then told the user their history had never
        /// been recorded. This is the cheap distinction between "nothing here" and "nothing
        /// here could be read".
        var storeUnreadable = false
    }

    /// Period-independent series (state of health, all-time odometer, fuel, cabin climate)
    /// loaded on their own cadence so changing the period selector doesn't re-run them.
    struct LifetimeSnapshot: Sendable {
        var batteryHealthRecords: [BatteryHealthRecord] = []
        var allTimeTelemetryRecords: [HistoricalTelemetryRecord] = []
        var fuelEntries: [VehicleDatabase.FuelEntry] = []
        var cabinClimateRecords: [VehicleDatabase.CabinClimateRecord] = []
        /// Newest year first, including years whose detailed rows have aged out.
        var years: [YearTotals] = []
        var comparableUse: ComparableUse?
        var months: [String: MonthlyVehicleTotals] = [:]
    }

    /// Everything the Info tab derives from the local store. Loaded once per VIN on a
    /// detached task so no card touches the database from inside `body`.
    struct RecentRecords: Sendable {
        var recentTelemetry: [HistoricalTelemetryRecord] = []
        /// Odometer samples from the service-forecast window only, so the Info tab never loads
        /// the whole telemetry table to estimate a service date.
        var serviceOdometerPoints: [HistoryInsights.OdometerPoint] = []
        var recentCommands: [RemoteCommandAuditRecord] = []
        var recentActivities: [VehicleActivity] = []
        var airQualityHistory: [AirQualityRecord] = []
        var connectivityHistory: [VehicleDatabase.ConnectivityRecord] = []
        var batteryHealthHistory: [BatteryHealthRecord] = []
        var storeUnreadable = false
    }

    // MARK: - Curated bundles

    /// Assembles the History dashboard's snapshot: trips, charging sessions, command audits,
    /// activities, and ambient histories, filtered to `range`, with derived month/year
    /// comparisons, anomaly classification, and truncation flags applied. The per-domain row
    /// caps (the `min(...)` derivations) are policy here, not per-view state.
    /// Whether the local store answers a trivial read. A schema that cannot be queried means
    /// the reads below are not evidence of an empty history.
    private func storeIsReadable() -> Bool {
        (try? self.sql.readQuery(sql: "SELECT count(*) FROM sqlite_master;") { _ in 0 }) != nil
    }

    func dashboard(vin: String, range: ClosedRange<Date>?, rowCap: Int,
                   tripLimit: Int, chargingCapacity: Double) -> DashboardSnapshot {
        var snap = DashboardSnapshot()
        snap.storeUnreadable = !storeIsReadable()
        func inRange(_ date: Date) -> Bool { range.map { $0.contains(date) } ?? true }
        let queryStart = Self.dashboardQueryStart(for: range)

        let telemetryLimit = Self.telemetryRowLimit(forTripLimit: tripLimit)
        let rawTelemetry = recentTelemetry(for: vin, limit: telemetryLimit, since: queryStart)
        let rawTrips = trips(from: rawTelemetry.reversed(), vin: vin, limit: tripLimit, since: queryStart,
                             capacityKwh: chargingCapacity)
        snap.trips = rawTrips.filter { inRange($0.endedAt) }
        snap.reportTrips = rawTrips
        snap.tripPurposes = tripPurposes(for: vin)

        let rawSessions = charging.recentChargingSessions(for: vin, limit: rowCap, since: queryStart)
        let reconciledSessions = rawSessions.map {
            charging.reconciled($0, usableCapacityKwh: chargingCapacity)
        }
        // Month/YTD comparisons must cover their full calendar windows, so they run over the
        // unfiltered trips/sessions below; the range selector only scopes the card lists.
        // Comparing energy against the range-filtered sessions made a 7-day period report
        // 7 days as "month to date" and could never surface a year-over-year chip.
        snap.chargingSessions = reconciledSessions.filter { inRange($0.startedAt) }
        snap.reportSessions = reconciledSessions
        snap.recordedSince = (try? sql.readQuery(sql: "SELECT MIN(timestamp) FROM telemetry_logs WHERE vin = ?;") { stmt in
            try stmt.bindText(vin, at: 1)
        } process: { stmt in
            try stmt.stepOrThrow() ? stmt.columnDate(at: 0) : nil
        }) ?? nil
        snap.anomalousSessionIDs = HistoryInsights.sessionPeakAnomalies(in: snap.chargingSessions)

        let rawCommands = recentCommandAudits(for: vin, limit: min(rowCap, 2_000), since: queryStart)
        snap.commands = rawCommands.filter { inRange($0.executedAt) }
        let rawActivities = recentActivities(for: vin, limit: 1000, since: queryStart)
        snap.activities = rawActivities.filter { inRange($0.timestamp) }

        let rawAir = recentAirQuality(for: vin, limit: min(rowCap, 5_000), since: queryStart)
        snap.airQualityRecords = rawAir.filter { inRange($0.timestamp) }

        // Four tyres sampled about hourly is the densest stream here, so the cap scales with it.
        let rawTyres = recentTyrePressure(for: vin, limit: min(rowCap * 4, 20_000), since: queryStart)
        snap.tyrePressureRecords = rawTyres.filter { inRange($0.timestamp) }
        // An event that is still open belongs to every period it overlaps, however long ago it began.
        let rawWarnings = recentWarningEvents(for: vin, limit: min(rowCap, 2_000), since: queryStart)
        snap.warningEvents = rawWarnings.filter { event in
            guard let range else { return true }
            return event.firstSeen <= range.upperBound && (event.clearedAt ?? .distantFuture) >= range.lowerBound
        }

        snap.telemetryRecords = Self.thinned(rawTelemetry.filter { inRange($0.timestamp) }, to: rowCap)

        snap.batteryLevels = metrics(for: vin, metric: .batteryLevel, since: range?.lowerBound).filter { inRange($0.timestamp) }
        snap.softwareVersions = metrics(for: vin, metric: .softwareVersion)
        snap.energySamples = metrics(for: vin, metric: .energySinceCharge, since: range?.lowerBound).filter { inRange($0.timestamp) }
        snap.consumptionBetweenCharges = ConsumptionEstimate.betweenCharges(
            sessions: reconciledSessions,
            reported: metrics(for: vin, metric: .consumptionSinceCharge, since: queryStart),
            energy: metrics(for: vin, metric: .energySinceCharge, since: queryStart),
            odometer: rawTelemetry.compactMap { row in
                row.odometerKm.map { .init(id: row.id, timestamp: row.timestamp, odometerKm: $0) }
            }).filter { inRange($0.timestamp) }
        snap.sessionNotes = sessionNotes(for: vin)
        snap.tripDetails = tripDetails(for: vin)
        snap.namedPlaces = namedPlaces()
        snap.tripMarks = inferredTrips(for: vin, limit: tripLimit, since: queryStart).corrected.marks
        snap.coverageTimestamps = recentConnectivity(for: vin, limit: 6_000).map(\.timestamp).filter { inRange($0) }

        let oldestRead = [
            rawTelemetry.count >= telemetryLimit ? rawTelemetry.last?.timestamp : nil,
            rawTrips.count >= tripLimit ? rawTrips.last?.endedAt : nil,
            rawSessions.count >= rowCap ? rawSessions.last?.startedAt : nil,
            rawActivities.count >= 1000 ? rawActivities.last?.timestamp : nil
        ].compactMap { $0 }.max()
        snap.completeSince = oldestRead.flatMap { $0 > range?.lowerBound ?? .distantPast ? $0 : nil }

        snap.hasHistoryOutsideRange = rawTrips.count > snap.trips.count
            || rawSessions.count > snap.chargingSessions.count
            || rawCommands.count > snap.commands.count
            || rawAir.count > snap.airQualityRecords.count
            || rawTyres.count > snap.tyrePressureRecords.count
            || rawWarnings.count > snap.warningEvents.count
            || rawActivities.count > snap.activities.count

        let calendar = Calendar.current
        if let month = HistoryInsights.monthToDateWindows(calendar: calendar) {
            snap.thisMonth = Self.comparison(trips: rawTrips, sessions: reconciledSessions, in: month.current)
            snap.lastMonth = Self.comparison(trips: rawTrips, sessions: reconciledSessions, in: month.previous)
        }
        if let year = HistoryInsights.yearToDateWindows(calendar: calendar) {
            snap.thisYear = Self.comparison(trips: rawTrips, sessions: reconciledSessions, in: year.current)
            snap.lastYear = Self.comparison(trips: rawTrips, sessions: reconciledSessions, in: year.previous)
        }
        return snap
    }

    /// The dashboard needs enough history for its previous-month and previous-YTD chips, but
    /// not records older than every visible/comparison window. Keeping that lower bound in SQL
    /// avoids decoding the vehicle's entire recent history and filtering it afterward.
    nonisolated static func dashboardQueryStart(
        for range: ClosedRange<Date>?, now: Date = Date(), calendar: Calendar = .current
    ) -> Date? {
        guard let range else { return nil }
        // The stretch before the period is what the period is compared with.
        var starts = [LogPeriodTotals.previousWindow(of: range).lowerBound]
        if let month = HistoryInsights.monthToDateWindows(now: now, calendar: calendar) {
            starts.append(month.previous.start)
        }
        if let year = HistoryInsights.yearToDateWindows(now: now, calendar: calendar) {
            starts.append(year.previous.start)
        }
        return starts.min()
    }

    func lifetime(vin: String, hasCombustionEngine: Bool, ratePolicy: ElectricityRatePolicy = .fixed) -> LifetimeSnapshot {
        var snap = LifetimeSnapshot()
        snap.batteryHealthRecords = batteryHealthHistory(for: vin, limit: 500)
        snap.allTimeTelemetryRecords = recentTelemetry(for: vin, limit: 10_000)
        snap.fuelEntries = hasCombustionEngine ? recentFuelEntries(for: vin, limit: 500) : []
        snap.cabinClimateRecords = recentCabinClimate(for: vin, limit: 2_000)
        let months = monthlyTotals(for: vin, policy: ratePolicy)
        snap.months = months
        snap.years = Self.yearTotals(from: months)
        snap.comparableUse = comparableUse(for: vin, months: months)
        return snap
    }

    /// Everything the Info tab derives from the local SQLite store.
    func recent(vin: String) -> RecentRecords {
        var records = RecentRecords()
        records.storeUnreadable = !storeIsReadable()
        records.recentTelemetry = recentTelemetry(for: vin, limit: 40)
        let forecastSince = Date().addingTimeInterval(-ServiceForecast.window)
        records.serviceOdometerPoints = HistoryInsights.odometerTrend(
            from: recentTelemetry(for: vin, limit: 10_000, since: forecastSince))
        records.recentCommands = recentCommandAudits(for: vin, limit: 5)
        records.recentActivities = recentActivities(for: vin, limit: 10)
        records.airQualityHistory = recentAirQuality(for: vin, limit: 500)
        records.connectivityHistory = recentConnectivity(for: vin, limit: 60)
        records.batteryHealthHistory = batteryHealthHistory(for: vin)
        return records
    }

    nonisolated static func comparison(trips: [TripHistoryEntry],
                                       sessions: [HistoricalChargingSession],
                                       in interval: DateInterval) -> Comparison {
        let windowTrips = trips.filter { interval.contains($0.endedAt) }
        let windowSessions = sessions.filter { interval.contains($0.startedAt) }
        let consumption = windowTrips.compactMap { trip -> Double? in
            guard let value = trip.averageConsumption, HistoryInsights.efficiencyBounds.contains(value) else { return nil }
            return value
        }
        return Comparison(
            distanceKm: windowTrips.reduce(0) { $0 + $1.distanceKm },
            energyKwh: windowSessions.reduce(0) { $0 + $1.energyDeliveredKwh },
            averageConsumption: consumption.isEmpty ? nil : consumption.reduce(0, +) / Double(consumption.count)
        )
    }

    // MARK: - Trips

    /// Derives trips from telemetry rows. `since` pushes the lower time bound into SQL so a
    /// Shortcuts query for "last 7 days" no longer decodes the entire table first. The
    /// segmentation rules themselves live in `TripSegmentation`.
    func derivedTrips(for vin: String, limit: Int = 100, since: Date? = nil) -> [TripHistoryEntry] {
        // Four samples per requested trip is ample for the segmentation algorithm and keeps
        // the unbounded "All" view from turning 3,000 trips into a 60,000-row decode.
        let telemetryLimit = Self.telemetryRowLimit(forTripLimit: limit)
        let records = recentTelemetry(for: vin, limit: telemetryLimit, since: since).reversed()
        return trips(from: Array(records), vin: vin, limit: limit, since: since)
    }

    /// The one list of trips every surface reads: detected from `records` (oldest first) with the
    /// reader's splits and joins, logged trips merged in, and consumption estimated where the
    /// readings allow it.
    ///
    /// Without a battery capacity only the car's own energy counter is used. A car that also reports
    /// litres drove part of the distance on fuel, so its charge level says nothing about a whole trip.
    func trips(from records: [HistoricalTelemetryRecord], vin: String, limit: Int, since: Date?,
               capacityKwh: Double = 0) -> [TripHistoryEntry] {
        let detected = TripCorrection.apply(
            tripCorrections(for: vin),
            to: TripSegmentation.trips(from: records, vin: vin, limit: limit, includeReconciledGaps: true),
            records: records).trips
        let logged = loggedTrips(for: vin, since: since)
        guard !detected.isEmpty || !logged.isEmpty else { return [] }
        let energy = metrics(for: vin, metric: .energySinceCharge, since: since)
        let burnsFuel = records.contains { $0.averageConsumptionUnit == "l" }
        let levels = capacityKwh > 0 && !burnsFuel ? metrics(for: vin, metric: .batteryLevel, since: since) : []
        func filled(_ trips: [TripHistoryEntry]) -> [TripHistoryEntry] {
            ConsumptionEstimate.fill(trips, energy: energy, levels: levels, capacityKwh: capacityKwh)
        }
        // Before the merge for detected trips: a logged trip takes distance off one, not energy.
        let merged = LoggedTrip.merge(logged, into: filled(detected))
        return Array(merged.map { $0.isLogged ? filled([$0])[0] : $0 }.prefix(limit))
    }

    nonisolated static func telemetryRowLimit(forTripLimit limit: Int) -> Int {
        min(40_000, max(2_000, limit * 4))
    }

    /// At most `count` rows, evenly spaced with both ends kept: a chart cannot show more, and the
    /// totals are taken from the full set.
    nonisolated static func thinned<Row>(_ rows: [Row], to count: Int) -> [Row] {
        guard count > 1, rows.count > count else { return rows }
        let step = Double(rows.count - 1) / Double(count - 1)
        return (0..<count).map { rows[Int((Double($0) * step).rounded())] }
    }

    func tripPurposes(for vin: String) -> [String: TripPurpose] {
        let query = "SELECT trip_id, purpose FROM trip_tags WHERE vin = ?;"
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin.normalizedVIN, at: 1)
        } process: { stmt -> [String: TripPurpose] in
            var result: [String: TripPurpose] = [:]
            while try stmt.stepOrThrow() {
                guard let id = stmt.columnText(at: 0),
                      let raw = stmt.columnText(at: 1),
                      let purpose = TripPurpose(rawValue: raw) else { continue }
                result[id] = purpose
            }
            return result
        }) ?? [:]
    }

    // MARK: - Ambient and vehicle histories

    func batteryHealthHistory(for vin: String, limit: Int = 50) -> [BatteryHealthRecord] {
        let query = """
        SELECT \(HistoryRowDecoder.Columns.batteryHealth)
        FROM battery_health_history
        WHERE vin = ? AND \(BatteryHealthRecord.measurementSourceFilter)
        ORDER BY timestamp DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindInt64(Int64(limit), at: 2)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.batteryHealth)
        }) ?? []
    }

    func recentTyrePressure(for vin: String, limit: Int = 500, since: Date? = nil) -> [TyrePressureRecord] {
        let dateClause = since == nil ? "" : " AND timestamp >= ?"
        let query = """
        SELECT \(HistoryRowDecoder.Columns.tyrePressure)
        FROM tyre_pressure_history WHERE vin = ?\(dateClause) ORDER BY timestamp DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            if let since { try stmt.bindDate(since, at: 2) }
            try stmt.bindInt64(Int64(limit), at: since == nil ? 2 : 3)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.tyrePressure)
        }) ?? []
    }

    /// Open warnings plus any episode that closed inside the window, newest first.
    func recentWarningEvents(for vin: String, limit: Int = 500, since: Date? = nil) -> [VehicleDatabase.WarningEventRecord] {
        let dateClause = since == nil ? "" : " AND (cleared_at IS NULL OR cleared_at >= ?)"
        let query = """
        SELECT \(HistoryRowDecoder.Columns.warningEvent)
        FROM vehicle_warning_events WHERE vin = ?\(dateClause) ORDER BY first_seen DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            if let since { try stmt.bindDate(since, at: 2) }
            try stmt.bindInt64(Int64(limit), at: since == nil ? 2 : 3)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.warningEvent)
        }) ?? []
    }

    func recentAirQuality(for vin: String, limit: Int = 200, since: Date? = nil) -> [AirQualityRecord] {
        let dateClause = since == nil ? "" : " AND timestamp >= ?"
        let query = """
        SELECT \(HistoryRowDecoder.Columns.airQuality)
        FROM air_quality_history WHERE vin = ?\(dateClause) ORDER BY timestamp DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            if let since { try stmt.bindDate(since, at: 2) }
            try stmt.bindInt64(Int64(limit), at: since == nil ? 2 : 3)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.airQuality)
        }) ?? []
    }

    func recentTelemetry(for vin: String, limit: Int = 50, since: Date? = nil, before: Date? = nil) -> [HistoricalTelemetryRecord] {
        let dateClause = (since == nil ? "" : " AND timestamp >= ?")
            + (before == nil ? "" : " AND timestamp < ?")
        let query = """
        SELECT \(HistoryRowDecoder.Columns.telemetry)
        FROM telemetry_logs WHERE vin = ?\(dateClause) ORDER BY timestamp DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            var index: Int32 = 2
            if let since {
                try stmt.bindDate(since, at: index)
                index += 1
            }
            if let before {
                try stmt.bindDate(before, at: index)
                index += 1
            }
            try stmt.bindInt64(Int64(max(1, limit)), at: index)
        } process: { stmt in
            // The largest table on the interactive path: a cancelled scan is discarded anyway.
            try HistoryRowDecoder.rowsUnlessCancelled(stmt, decode: HistoryRowDecoder.telemetry)
        }) ?? []
    }

    func recentCommandAudits(for vin: String?, limit: Int = 20, since: Date? = nil) -> [RemoteCommandAuditRecord] {
        let filters = [vin == nil ? nil : "vin = ?", since == nil ? nil : "executed_at >= ?"].compactMap { $0 }
        let filterClause = filters.isEmpty ? "" : "WHERE \(filters.joined(separator: " AND ")) "
        let query = """
        SELECT \(HistoryRowDecoder.Columns.commandAudit)
        FROM remote_commands_log \(filterClause)ORDER BY executed_at DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            var bindIndex: Int32 = 1
            if let vin { try stmt.bindText(vin, at: bindIndex); bindIndex += 1 }
            if let since { try stmt.bindDate(since, at: bindIndex); bindIndex += 1 }
            try stmt.bindInt64(Int64(max(1, limit)), at: bindIndex)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.commandAudit)
        }) ?? []
    }

    func recentActivities(for vin: String, limit: Int = 100, since: Date? = nil) -> [VehicleActivity] {
        let dateClause = since == nil ? "" : " AND timestamp >= ?"
        let payloads: [Data] = (try? self.sql.readQuery(sql: "SELECT payload FROM vehicle_activity WHERE vin = ?\(dateClause) ORDER BY timestamp DESC, id DESC LIMIT ?;") { statement in
            try statement.bindText(vin, at: 1)
            if let since { try statement.bindDate(since, at: 2) }
            try statement.bindInt64(Int64(min(max(limit, 1), 1000)), at: since == nil ? 2 : 3)
        } process: { statement in
            var result: [Data] = []
            while !Task.isCancelled, try statement.stepOrThrow() {
                if let data = statement.columnBlob(at: 0) { result.append(data) }
            }
            return result
        }) ?? []
        guard !Task.isCancelled else { return [] }
        let decoder = JSONDecoder()
        return payloads.compactMap { try? decoder.decode(VehicleActivity.self, from: $0) }
    }

    func recentConnectivity(for vin: String, limit: Int = 200) -> [VehicleDatabase.ConnectivityRecord] {
        let query = """
        SELECT \(HistoryRowDecoder.Columns.connectivity)
        FROM connectivity_history WHERE vin = ? ORDER BY timestamp DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindInt64(Int64(limit), at: 2)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.connectivity)
        }) ?? []
    }

    func recentCabinClimate(for vin: String, limit: Int = 200) -> [VehicleDatabase.CabinClimateRecord] {
        let query = """
        SELECT \(HistoryRowDecoder.Columns.cabinClimate)
        FROM cabin_climate_history WHERE vin = ? ORDER BY timestamp DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindInt64(Int64(limit), at: 2)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.cabinClimate)
        }) ?? []
    }

    func recentFuelEntries(for vin: String, limit: Int = 100) -> [VehicleDatabase.FuelEntry] {
        let query = """
        SELECT \(HistoryRowDecoder.Columns.fuelEntry)
        FROM fuel_entries WHERE vin = ? ORDER BY date DESC LIMIT ?;
        """
        return (try? self.sql.readQuery(sql: query) { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindInt64(Int64(limit), at: 2)
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.fuelEntry)
        }) ?? []
    }

    /// Total spend on fuel across stored entries – the combustion half of lifetime cost.
    func lifetimeFuelCost(for vin: String, since: Date = .distantPast) -> Double {
        var total = 0.0
        try? self.sql.readQuery(sql: "SELECT COALESCE(SUM(liters * price_per_liter),0) FROM fuel_entries WHERE vin = ? AND date >= ?;", bindings: { stmt in
            try stmt.bindText(vin, at: 1)
            try stmt.bindDate(since, at: 2)
        }, process: { stmt in
            if try stmt.stepOrThrow() { total = stmt.columnDouble(at: 0) ?? 0 }
        })
        return total
    }

    // MARK: - CSV exporters

    func exportTripsCSV(for vin: String, limit: Int = 5_000) -> String {
        let trips = derivedTrips(for: vin, limit: limit)
        var csv = CSV.tripHistoryHeader + "\n"
        for trip in trips {
            csv += HistoryCSVRows.trip(trip, number: HistoryCSVRows.posix).joined(separator: ",") + "\n"
        }
        return csv
    }

    func exportBatteryHealthCSV(for vin: String? = nil) -> String {
        let vinClause = vin == nil ? "" : "vin = ? AND "
        let query = """
        SELECT \(HistoryRowDecoder.Columns.batteryHealth)
        FROM battery_health_history
        WHERE \(vinClause)\(BatteryHealthRecord.measurementSourceFilter)
        ORDER BY timestamp DESC;
        """

        let records = (try? self.sql.query(sql: query) { stmt in
            if let vin { try stmt.bindText(vin, at: 1) }
        } process: { stmt in
            try HistoryRowDecoder.rows(stmt, decode: HistoryRowDecoder.batteryHealth)
        }) ?? []

        var csv = "Record ID,VIN,Date,Odometer (km),Calculated State of Health (%),Calculated Degradation (%),Estimated Usable (kWh),Method\n"
        let df = Format.iso8601
        for r in records {
            let date = df.string(from: r.timestamp)
            csv += "\(r.id),\(r.vin),\(date),\(String(format: "%.1f", r.odometerKm)),\(String(format: "%.2f", r.stateOfHealthPct)),\(String(format: "%.2f", r.degradationPct)),\(String(format: "%.2f", r.effectiveUsableKwh)),\(r.measurementSource)\n"
        }
        return csv
    }

    func exportAirQualityCSV(for vin: String) -> String {
        let records = recentAirQuality(for: vin, limit: 10_000)
        let formatter = Format.iso8601
        var csv = "Record ID,VIN,Date,Air Quality Index,PM2.5,PM10,Filter Remaining (%)\n"
        for r in records {
            func number(_ value: Double?) -> String { value.map { String(format: "%.1f", $0) } ?? "" }
            csv += "\(r.id),\(r.vin),\(formatter.string(from: r.timestamp)),\(number(r.airQualityIndex)),\(number(r.particulateMatter25)),\(number(r.particulateMatter10)),\(number(r.filterRemainingPercent))\n"
        }
        return csv
    }

    func exportTelemetryCSV(for vin: String) -> String {
        let records = recentTelemetry(for: vin, limit: 10_000)
        let formatter = Format.iso8601
        var csv = "Record ID,VIN,Date,Odometer (km),Trip Manual (km),Trip Automatic (km),Average Consumption,Ambient Temperature (C)\n"
        for record in records {
            func number(_ value: Double?) -> String { value.map { String(format: "%.2f", $0) } ?? "" }
            csv += "\(record.id),\(record.vin),\(formatter.string(from: record.timestamp)),\(number(record.odometerKm)),\(number(record.tripManualKm)),\(number(record.tripAutomaticKm)),\(number(record.averageConsumption)),\(number(record.ambientTemperatureCelsius))\n"
        }
        return csv
    }

    func exportCommandAuditsCSV(for vin: String) -> String {
        let records = recentCommandAudits(for: vin, limit: 10_000)
        let formatter = Format.iso8601
        func cell(_ value: String) -> String {
            "\"\(value.replacingOccurrences(of: "\"", with: "\"\"").replacingOccurrences(of: "\n", with: " "))\""
        }
        var csv = "Command ID,VIN,Command,Status,Executed At,Duration (ms),Error\n"
        for record in records {
            csv += "\(cell(record.id)),\(record.vin),\(record.command),\(record.status),\(formatter.string(from: record.executedAt)),\(record.durationMs.map(String.init) ?? ""),\(cell(record.errorMessage ?? ""))\n"
        }
        return csv
    }

    func exportFuelEntriesCSV(for vin: String) -> String {
        let entries = recentFuelEntries(for: vin, limit: 10_000)
        let formatter = Format.iso8601
        var csv = "Entry ID,VIN,Date,Litres,Price per Litre,Total,Odometer (km)\n"
        for entry in entries {
            csv += "\(entry.id),\(entry.vin),\(formatter.string(from: entry.date)),\(String(format: "%.2f", entry.liters)),\(String(format: "%.3f", entry.pricePerLiter)),\(String(format: "%.2f", entry.liters * entry.pricePerLiter)),\(entry.odometerKm.map { String(format: "%.1f", $0) } ?? "")\n"
        }
        return csv
    }

    func exportCabinClimateCSV(for vin: String) -> String {
        let records = recentCabinClimate(for: vin, limit: 10_000)
        let formatter = Format.iso8601
        var csv = "Record ID,VIN,Date,Interior (C),Requested Setpoint (C)\n"
        for record in records {
            csv += "\(record.id),\(record.vin),\(formatter.string(from: record.timestamp)),\(record.interiorCelsius.map { String(format: "%.1f", $0) } ?? ""),\(record.requestedCelsius.map { String(format: "%.1f", $0) } ?? "")\n"
        }
        return csv
    }

}
