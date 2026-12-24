import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The one seam between the panel's History surfaces and the history ledgers. Owns the
/// loading recipe — usable-capacity resolution, the off-main hop, the cancellation guard
/// shape — so a view states *what* to load and never holds `VehicleDatabase` itself.
/// The ledgers remain the deep half; this module is deep enough that a change to how
/// history loads (row caps, capacity policy, export scoping) touches one file.
@MainActor
final class HistoryWorkspace {
    let database: VehicleDatabase
    let preferences: PreferencesStore

    init(database: VehicleDatabase, preferences: PreferencesStore) {
        self.database = database
        self.preferences = preferences
    }

    /// Off-main hop that honours the caller's cancellation: the detached task is
    /// cancelled with the caller, and multi-stage loads check between stages so a
    /// stale load stops instead of queueing behind its replacement on the reader lock.
    private func detached<T: Sendable>(_ work: @Sendable @escaping () async -> T) async -> T {
        let task = Task.detached(priority: .userInitiated, operation: work)
        return await withTaskCancellationHandler { await task.value } onCancel: { task.cancel() }
    }

    // Records the views render, re-exported here so UI code never names the database.
    typealias FuelEntry = VehicleDatabase.FuelEntry
    typealias CabinClimateRecord = VehicleDatabase.CabinClimateRecord
    typealias ConnectivityRecord = VehicleDatabase.ConnectivityRecord

    // MARK: - Capacity

    /// The pack capacity a query or chart should assume: the reader's specification
    /// override when one exists, otherwise what the vehicle reports.
    func usableCapacityKwh(vin: String, state: VehicleState) -> Double {
        state.configuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: vin)
        ).kwh
    }

    // MARK: - Dashboard

    struct DashboardQuery: Sendable {
        var vin: String
        var range: ClosedRange<Date>?
        var rowCap: Int
        var tripCap: Int
        var capacityKwh: Double
        var hasElectricRange: Bool
        var hasCombustionEngine: Bool
        var ratePolicy: ElectricityRatePolicy = .fixed
    }

    /// A period change can reuse the lifetime series supplied by the caller.
    func dashboard(matching query: DashboardQuery, loadLifetime: Bool,
                   keeping existing: VehicleHistoryLedger.LifetimeSnapshot) async -> HistoryDashboardLoadResult {
        let database = database
        let pricing = pricesNewSessionsUnderContracts
            ? (policy: query.ratePolicy, currency: preferences.currencySymbol) : nil
        return await detached {
            if let pricing {
                Self.priceNewSessions(database: database, vin: query.vin,
                                      policy: pricing.policy, currency: pricing.currency)
            }
            var dashboard = database.history.dashboard(
                vin: query.vin, range: query.range, rowCap: query.rowCap,
                tripLimit: query.tripCap, chargingCapacity: query.capacityKwh
            )
            dashboard.tripExtras = database.tripExtras(for: query.vin)
            dashboard.tyreWork = database.maintenanceEntries(for: query.vin).filter { $0.kind == .tyres }.map(\.date)
            let lifetime = loadLifetime && !Task.isCancelled
                ? database.history.lifetime(vin: query.vin, hasCombustionEngine: query.hasCombustionEngine,
                                            ratePolicy: query.ratePolicy)
                : existing
            return HistoryDashboardLoadResult(
                dashboard: dashboard,
                lifetime: lifetime,
                presentation: HistoryPresentationSnapshot.build(
                    dashboard: dashboard, lifetime: lifetime,
                    hasElectricRange: query.hasElectricRange,
                    hasCombustionEngine: query.hasCombustionEngine
                )
            )
        }
    }

    /// The Info tab's recent-records bundle.
    func recentRecords(vin: String) async -> VehicleHistoryLedger.RecentRecords {
        let database = database
        return await detached {
            database.history.recent(vin: vin)
        }
    }

    /// Completed, reconciled charging sessions for the vehicle-level charging history card.
    func persistentChargingSessions(vin: String, state: VehicleState) async -> [ChargingSession] {
        let database = database
        let capacity = usableCapacityKwh(vin: vin, state: state)
        return await detached {
            database.charging.recentChargingSessions(for: vin)
                .map { database.charging.domainSession(from: $0, usableCapacityKwh: capacity) }
                .filter { ($0.percentageAdded > 0 && $0.kwhDelivered > 0) || ($0.wallbox?.energyKwh ?? 0) > 0 }
        }
    }

    /// Recorded odometer/telemetry samples, newest first, for the since-charge estimate.
    func recentTelemetry(for vin: String) async -> [HistoricalTelemetryRecord] {
        let database = database
        return await detached {
            database.history.recentTelemetry(for: vin, limit: 500)
        }
    }

    /// Trips derived from recorded telemetry, for the handover pack. Entries carry coordinates;
    /// the caller decides what leaves the Mac.
    func tripHistory(vin: String) async -> [TripHistoryEntry] {
        let database = database
        return await detached {
            database.history.derivedTrips(for: vin, limit: 5_000)
        }
    }

    struct SessionCurves: Sendable {
        var samples: [HistoricalChargingSample]
        var current: [HistoryInsights.ChargingCurvePoint]
        var previous: [HistoryInsights.ChargingCurvePoint]
        /// What the home charger itself reported during the session, if it was paired and recording.
        var chargerPower: [VehicleMetricRecord] = []
    }

    /// The selected session's samples and curve, plus the prior session's curve when the
    /// reader asked to overlay it.
    func sessionCurves(for session: HistoricalChargingSession,
                       overlaying previous: HistoricalChargingSession?) async -> SessionCurves {
        let database = database
        return await detached {
            let samples = database.charging.reconciledSamples(for: session)
            let current = HistoryInsights.chargingCurve(from: samples)
            var previousCurve: [HistoryInsights.ChargingCurvePoint] = []
            if !Task.isCancelled, let previous {
                previousCurve = HistoryInsights.chargingCurve(from: database.charging.reconciledSamples(for: previous))
            }
            let end = (session.endedAt ?? Date()).addingTimeInterval(120)
            let chargerPower = database.history
                .metrics(for: session.vin, metric: .chargerPower, since: session.startedAt.addingTimeInterval(-120), until: end)
            return SessionCurves(samples: samples, current: current, previous: previousCurve, chargerPower: chargerPower)
        }
    }

    // MARK: - Edits

    @discardableResult
    func addFuelEntry(vin: String, date: Date, liters: Double,
                      pricePerLiter: Double, odometerKm: Double?) -> Bool {
        database.history.addFuelEntry(vin: vin, date: date, liters: liters,
                                      pricePerLiter: pricePerLiter, odometerKm: odometerKm)
    }

    /// Adds a session the reader typed in. The ledger owns the insert; the view only passes
    /// the figures through the workspace seam.
    @discardableResult
    func addManualChargingSession(
        vin: String, startedAt: Date, endedAt: Date, locationName: String?,
        place: ChargingSessionPlace, energyKwh: Double, totalCost: Double?,
        pricePerKwh: Double?
    ) -> String {
        database.charging.addManualChargingSession(
            vin: vin, startedAt: startedAt, endedAt: endedAt, locationName: locationName,
            place: place, energyKwh: energyKwh, totalCost: totalCost,
            pricePerKwh: pricePerKwh, currencySymbol: preferences.currencySymbol
        )
    }

    func deleteChargingSession(id: String, vin: String) {
        database.charging.deleteChargingSession(id: id, vin: vin)
    }

    func updateChargingSession(
        id: String, vin: String, startedAt: Date, endedAt: Date, locationName: String?,
        place: ChargingSessionPlace, energyKwh: Double, totalCost: Double?,
        pricePerKwh: Double?, priceChanged: Bool
    ) {
        database.charging.updateChargingSessionDetails(
            id: id, vin: vin, startedAt: startedAt, endedAt: endedAt,
            locationName: locationName, place: place, energyKwh: energyKwh,
            totalCost: totalCost, pricePerKwh: pricePerKwh, priceChanged: priceChanged
        )
    }

    @discardableResult
    func setSessionNote(_ note: String, sessionID: String, vin: String) -> Bool {
        guard database.storageAvailable else { return false }
        return database.history.setSessionNote(note, sessionID: sessionID, vin: vin)
    }

    func deleteFuelEntry(id: Int64) {
        removing(.fuel, [SQLiteDatabase.RowSelection(table: "fuel_entries", condition: "id = CAST(? AS INTEGER)", values: [String(id)])]) {
            database.history.deleteFuelEntry(id: id)
        }
    }

    @discardableResult
    func setTripPurpose(_ purpose: TripPurpose?, tripID: String, vin: String) -> Bool {
        let saved = database.history.setTripPurpose(purpose, tripID: tripID, vin: vin)
        // A trip that just became private must leave the search index now, not after a later reading.
        if saved { NotificationCenter.default.post(name: .historyRemovalChanged, object: nil) }
        return saved
    }

    // MARK: - Logged trips and the mileage log

    @discardableResult
    func saveLoggedTrip(_ trip: LoggedTrip, details: TripDetails, purpose: TripPurpose?) -> Bool {
        database.history.saveLoggedTrip(trip, details: details, purpose: purpose)
    }

    func loggedTrip(id: String, vin: String) -> LoggedTrip? {
        database.history.loggedTrips(for: vin).first { $0.id == id }
    }

    @discardableResult
    func deleteLoggedTrip(id: String, vin: String) -> Bool {
        removing(.trip, Self.tripRows("?", [id], vin: vin)) {
            database.history.deleteLoggedTrip(id: id, vin: vin)
        }
    }

    @discardableResult
    func setTripDetails(_ details: TripDetails, tripID: String, vin: String) -> Bool {
        database.history.setTripDetails(details, tripID: tripID, vin: vin)
    }

    /// How many journeys were new, or `nil` when nothing could be written.
    func importJourneys(_ journeys: [JourneyLogImport.Journey], fileName: String = "") async -> Int? {
        let database = database
        return await detached { database.history.importJourneys(journeys, fileName: fileName) }
    }

    func importBatches(for vin: String) -> [VehicleHistoryLedger.ImportBatch] {
        database.history.importBatches(for: vin)
    }

    @discardableResult
    func reverseImportBatch(id: String, vin: String) -> Bool {
        let members = "SELECT trip_id FROM trip_import_batches WHERE batch_id = ? AND vin = ?"
        // The membership rows are kept too, and read last so the other selections can use them.
        return removing(.importBatch, Self.tripRows(members, [id, vin.normalizedVIN], vin: vin)) {
            database.history.reverseImportBatch(id: id, vin: vin)
        }
    }

    /// What an import is compared with: the corrected inferred trips since `since`, and every
    /// trip already typed in or imported.
    func reconciliationBase(vin: String, since: Date) async -> (inferred: [TripHistoryEntry], logged: [LoggedTrip]) {
        let database = database
        return await detached {
            (database.history.inferredTrips(for: vin, limit: 3_000, since: since).corrected.trips,
             database.history.loggedTrips(for: vin))
        }
    }

    // MARK: - Trip corrections and mileage findings

    func inferredTrips(for vin: String, since: Date?) async -> VehicleHistoryLedger.InferredTrips {
        let database = database
        return await detached { database.history.inferredTrips(for: vin, limit: 3_000, since: since) }
    }

    // MARK: - Named places

    func namedPlaces() -> [NamedPlace] {
        database.history.namedPlaces()
    }

    func savePlace(_ place: NamedPlace) -> Bool {
        database.history.savePlace(place)
    }

    /// Removes the place and turns off the location rules that watch it.
    func deletePlace(_ place: NamedPlace) -> Bool {
        let row = SQLiteDatabase.RowSelection(table: "named_places", condition: "id = ?", values: [place.id])
        guard removing(.place, [row], { database.history.deletePlace(id: place.id) }) else { return false }
        if preferences.locationTriggers.contains(where: { $0.locationID == place.locationID && $0.isEnabled }) {
            preferences.locationTriggers = preferences.locationTriggers.map { trigger in
                var trigger = trigger
                if trigger.locationID == place.locationID { trigger.isEnabled = false }
                return trigger
            }
        }
        return true
    }

    func tripPurposes(for vin: String) -> [String: TripPurpose] {
        database.history.tripPurposes(for: vin)
    }

    func addTripCorrection(kind: TripCorrection.Kind, from: Date, to: Date, vin: String) -> Bool {
        database.history.addTripCorrection(kind: kind, from: from, to: to, vin: vin)
    }

    func removeTripCorrection(id: String, vin: String) -> Bool {
        database.history.removeTripCorrection(id: id, vin: vin)
    }

    func acknowledgedMileageIssues(for vin: String) -> Set<String> {
        database.history.acknowledgedMileageIssues(for: vin)
    }

    @discardableResult
    func setMileageIssue(_ issueID: String, acknowledged: Bool, vin: String) -> Bool {
        database.history.setMileageIssue(issueID, acknowledged: acknowledged, vin: vin)
    }

    func mileageLog(vin: String, trips: [TripHistoryEntry]) async -> MileageLogExport {
        let database = database
        let rate = preferences.mileageRatePerKm
        let currency = preferences.currencySymbol
        return await detached {
            MileageLogExport(lines: database.history.mileageLines(vin: vin, trips: trips),
                             ratePerKm: rate, currency: currency)
        }
    }

    // MARK: - Exports

    enum ExportScope: String, CaseIterable, Identifiable, Sendable {
        case fullHistory
        case selectedPeriod
        var id: String { rawValue }
    }

    enum ExportKind: String, CaseIterable, Sendable {
        case trips
        case chargingSessions
        case sessionSamples
        case batteryHealth
        case airQuality
        case telemetry
        case commandAudits
        case fuelEntries
        case cabinClimate
    }

    /// Builds the CSV for one export menu entry. The full-history variants assemble in the
    /// ledger off-main; the selected-period variants format the rows the view already has.
    /// The scope branch lives here so the nine menu entries cannot grow nine more ternaries.
    func exportCSV(_ kind: ExportKind, scope: ExportScope, vin: String, selectedSessionID: String?,
                   periodTrips: [TripHistoryEntry], periodSessions: [HistoricalChargingSession]) async -> String {
        let database = database
        switch scope {
        case .selectedPeriod:
            switch kind {
            case .trips: return HistoryExport.tripsCSV(periodTrips)
            case .chargingSessions: return HistoryExport.chargingSessionsCSV(periodSessions)
            case .sessionSamples, .batteryHealth, .airQuality, .telemetry,
                 .commandAudits, .fuelEntries, .cabinClimate:
                break // no period-scoped variant; falls through to the full-history build
            }
        case .fullHistory:
            break
        }
        return await detached {
            switch kind {
            case .trips: return database.history.exportTripsCSV(for: vin)
            case .chargingSessions: return database.charging.exportChargingSessionsCSV(for: vin)
            case .sessionSamples:
                guard let selectedSessionID else { return "" }
                return database.charging.exportChargingSamplesCSV(sessionID: selectedSessionID)
            case .batteryHealth: return database.history.exportBatteryHealthCSV(for: vin)
            case .airQuality: return database.history.exportAirQualityCSV(for: vin)
            case .telemetry: return database.history.exportTelemetryCSV(for: vin)
            case .commandAudits: return database.history.exportCommandAuditsCSV(for: vin)
            case .fuelEntries: return database.history.exportFuelEntriesCSV(for: vin)
            case .cabinClimate: return database.history.exportCabinClimateCSV(for: vin)
            }
        }
    }

    /// The CSV entry's workbook: the same rows, typed, plus a summary sheet. Built from the CSV
    /// string so the two files cannot disagree about a value, and so every entry in the export
    /// menu gains the format without a second row-building path.
    func exportXLSX(_ kind: ExportKind, scope: ExportScope, vin: String, selectedSessionID: String?,
                    periodTrips: [TripHistoryEntry], periodSessions: [HistoricalChargingSession],
                    title: String, vehicle: String) async -> Data? {
        let csv = await exportCSV(kind, scope: scope, vin: vin, selectedSessionID: selectedSessionID,
                                  periodTrips: periodTrips, periodSessions: periodSessions)
        guard !csv.isEmpty else { return nil }
        let scopeLabel: String
        switch scope {
        case .selectedPeriod:
            scopeLabel = L10n.text("Selected period")
        case .fullHistory:
            // The samples export is one session even though it is built by the full-history path.
            scopeLabel = kind == .sessionSamples ? L10n.text("Selected session") : L10n.text("Full history")
        }
        return await detached {
            HistoryWorkbook.workbook(csv: csv, title: title, vehicle: vehicle,
                                     scope: scopeLabel)?.data()
        }
    }

    /// GPX 1.1 for the trips in scope. A trip with no recorded position contributes no track.
    func exportTripsGPX(scope: ExportScope, vin: String, periodTrips: [TripHistoryEntry],
                        vehicleName: String) async -> Data {
        let trips: [TripHistoryEntry]
        switch scope {
        case .selectedPeriod:
            trips = periodTrips
        case .fullHistory:
            trips = await tripHistory(vin: vin)
        }
        return GPXExport.data(trips: trips, vehicleName: vehicleName)
    }

    /// Prices uncosted sessions once spot-price coverage reaches them. Historical day files
    /// are fetched lazily, bounded to the seven most recent uncovered days so a long history
    /// cannot turn one card appearance into an unbounded fetch storm. Returns how many
    /// sessions received a price.
    func backfillSpotEstimatedCosts(vin: String, zone: ElspotZone, contract: ElectricityPriceContract = .quarterHour) async -> Int {
        let database = database
        let calendar = ElectricityPriceService.stockholmCalendar
        return await detached { () -> Int in
            guard !Task.isCancelled else { return 0 }
            var prices = await ElectricityPriceService.shared.prices(for: zone)
            guard !Task.isCancelled else { return 0 }
            let uncovered = database.charging.sessionsMissingSpotCost(vin: vin, limit: 400)
            let covered = Set(prices.map { calendar.startOfDay(for: $0.startDate) })
            // The comparison with charging at plug-in also needs the day the cable went in.
            let plugDays = (uncovered + database.charging.sessionsMissingImmediateCost(vin: vin))
                .compactMap { $0.wallbox?.startedAt }
            let starts = uncovered.filter { $0.endedAt != nil }.map(\.startedAt) + plugDays
            let days = Set(starts.compactMap { start -> Date? in
                let day = calendar.startOfDay(for: start)
                return covered.contains(day) ? nil : day
            })
            for day in days.sorted(by: >).prefix(7)
            where Date().timeIntervalSince(day) < 8 * 86_400 {
                guard !Task.isCancelled else { return 0 }
                prices = await ElectricityPriceService.shared.historicalPrices(zone: zone, day: day)
            }
            guard !Task.isCancelled, !prices.isEmpty else { return 0 }
            return database.charging.backfillSpotEstimatedCosts(vin: vin, prices: contract.settle(prices))
        }
    }

    /// The full-database JSON backup. Returns nil when the backup could not be created.
    func exportBackupJSON(includeCoordinates: Bool) async -> Data? {
        let database = database
        return await detached {
            try? database.exportBackupJSON(includeCoordinates: includeCoordinates)
        }
    }
}

// MARK: - Reports, maintenance log and ownership

/// S26's local data: the reader's own maintenance log and ownership assumption, and the report a
/// period produces from history the app already stores. Nothing here calls a provider or asks for
/// a price Hisingen does not have: the trip costs come from the car's reported consumption and the
/// reader's rate settings, and depreciation is arithmetic on their stated assumption.
extension HistoryWorkspace {
    // MARK: Maintenance log

    func maintenanceEntries(for vin: String) -> [MaintenanceEntry] {
        database.maintenanceEntries(for: vin)
    }

    @discardableResult
    func addMaintenanceEntry(_ entry: MaintenanceEntry) -> MaintenanceEntry? {
        database.addMaintenanceEntry(entry)
    }

    @discardableResult
    func deleteMaintenanceEntry(id: String, vin: String) -> Bool {
        let row = SQLiteDatabase.RowSelection(table: "maintenance_entries", condition: "id = ? AND vin = ?", values: [id, vin])
        return removing(.maintenance, [row]) { database.deleteMaintenanceEntry(id: id, vin: vin) }
    }

    // MARK: Ownership

    func ownership(for vin: String) -> VehicleOwnership? {
        database.ownership(for: vin)
    }

    @discardableResult
    func saveOwnership(_ ownership: VehicleOwnership) -> Bool {
        database.saveOwnership(ownership)
    }

    struct OwnershipLog: Equatable, Sendable {
        var maintenance: [MaintenanceEntry] = []
        var ownership: VehicleOwnership?
    }

    /// Both of the reader's own records for the report card, read off the main thread.
    func ownershipLog(for vin: String) async -> OwnershipLog {
        let database = database
        return await detached {
            OwnershipLog(maintenance: database.maintenanceEntries(for: vin), ownership: database.ownership(for: vin))
        }
    }

    // MARK: Period report

    /// Builds one window's report from local data only. Trips and charging sessions come from the
    /// history ledger, the rate policy from preferences, and the maintenance log from the reader's
    /// own entries; a window with no readings still produces a report, because "no trips" is an
    /// answer the reader asked for.
    func periodReport(
        vin: String,
        vehicleName: String,
        period: ReportPeriod,
        redacted: Bool,
        includesPrivateTrips: Bool = true,
        now: Date = Date()
    ) async -> PeriodReportInput {
        let policy = preferences.electricityRatePolicy
        let fallbackPricePerKwh = preferences.electricityPricePerKwh
        let market = preferences.marketCountry
        let currencySymbol = preferences.currencySymbol
        let distanceUnit = preferences.distanceUnit
        let zone = preferences.electricityPriceZone
        let hidden = preferences.hiddenTripIDs(for: vin)
        let database = database

        return await detached {
            let spotAverage = policy.isAutomatic
                ? ReportPricing.averageSpot(database.electricityPrices.prices(zone: zone), over: period)
                : nil
            // Include adjacent samples so a drive crossing midnight belongs to the day it ends.
            let records = database.history.recentTelemetry(
                for: vin, limit: 100_001, since: period.start.addingTimeInterval(-86_400),
                before: period.end.addingTimeInterval(86_400))
            // The Log's own list: logged trips merged in, and the ones the reader hid left out.
            let sessions = database.charging.recentChargingSessions(
                for: vin, limit: 10_001, since: period.start, before: period.end)
            let journeys = database.history.trips(
                from: Array(records.reversed()), vin: vin, limit: Int.max,
                since: period.start.addingTimeInterval(-86_400),
                capacityKwh: sessions.compactMap(\.usableCapacityKwh).first ?? 0
            ).filter { !hidden.contains($0.id) }
            let price = ReportPricing.retailPricePerKwh(
                policy: policy, fallbackPricePerKwh: fallbackPricePerKwh,
                averageSpotSekPerKwh: spotAverage)
            let paid: PaidEnergyPrices
            if let first = Calendar.current.dateInterval(of: .month, for: period.start),
               let last = Calendar.current.dateInterval(of: .month, for: period.end.addingTimeInterval(-1)) {
                paid = PaidEnergyPrices(database.charging.recentChargingSessions(
                    for: vin, limit: 10_001, since: first.start, before: last.end).map {
                        PeriodReportCharge.recorded($0, policy: policy, currency: currencySymbol, market: market)
                    })
            } else {
                paid = PaidEnergyPrices()
            }
            let purposes = includesPrivateTrips ? [:] : database.history.tripPurposes(for: vin)
            let trips = journeys.filter { period.contains($0.endedAt) && purposes[$0.id] != .privateTrip }.map { trip -> PeriodReportTrip in
                let paidPrice = paid.price(at: trip.endedAt)
                let energy = TripCost.energyKwh(
                    distanceKm: trip.distanceKm, consumptionKwhPer100Km: trip.averageConsumption)
                return PeriodReportTrip(
                    endedAt: trip.endedAt,
                    distanceKm: trip.distanceKm,
                    energyKwh: energy,
                    cost: TripCost.cost(energyKwh: energy, pricePerKwh: paidPrice ?? price.price),
                    priceUsedFallback: paidPrice == nil && price.usedFallback)
            }
            let charges = sessions.map {
                PeriodReportCharge.recorded($0, policy: policy, currency: currencySymbol, market: market)
            }
            let maintenance = database.maintenanceEntries(for: vin, limit: Int.max)
                .filter { period.contains($0.date) }
            let ownership = database.ownership(for: vin)
            let figure = ownership.flatMap {
                Depreciation.figure(
                    assumption: $0.assumption, periodStart: period.start, periodEnd: period.end)
            }
            let basis = ownership.map {
                Depreciation.basisText(assumption: $0.assumption, currencySymbol: currencySymbol)
            }
            return PeriodReportInput(
                vehicleName: vehicleName,
                vin: vin,
                period: period,
                trips: trips.sorted { $0.endedAt > $1.endedAt },
                charges: charges.sorted { $0.startedAt > $1.startedAt },
                maintenance: maintenance.sorted { $0.date > $1.date },
                depreciation: figure,
                depreciationBasis: basis,
                currencySymbol: currencySymbol,
                distanceUnit: distanceUnit,
                generatedAt: now,
                redacted: redacted,
                incompleteHistory: !database.storageAvailable || records.count > 100_000 || sessions.count > 10_000,
                extras: database.tripExtras(for: vin).filter { period.contains($0.tripDate) })
        }
    }
}
