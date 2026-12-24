import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Owns the complete persistence workflow for one fresh vehicle snapshot.
///
/// Callers provide a domain snapshot. This module decides which cache, activity, telemetry,
/// charging, air-quality, connectivity, climate, and battery-health records that observation
/// implies. Keeping those decisions together prevents a new history stream from being wired
/// into only some refresh paths or applied after the snapshot it must compare against.
///
/// The workflow has two halves, and `save(_:)` queues both on the one writer so the main actor
/// never takes a database lock:
///
/// - the authoritative half writes the snapshot and its activity rows. The activity rows compare
///   against the previous snapshot, so they are derived in the same job, before it is replaced.
///   `VehicleStateStore` answers reads from an in-memory overlay until the job lands.
/// - the derived half (`persistHistory(_:)`) follows in the same job, and only when the
///   authoritative half was admitted.
///
/// `saveAuthoritative(_:)` and `record(_:)` remain as the synchronous and queued-only entry points
/// for tests and tools that need exactly one half.
@MainActor
final class VehicleHistoryRecorder {
    private let database: VehicleDatabase
    private let preferences: PreferencesStore
    private let homeChargingStore: HomeChargingStore
    private let writer: Writer
    private var parkedChargeLossDetector = ParkedChargeLossDetector()

    init(
        database: VehicleDatabase,
        preferences: PreferencesStore,
        beforePersist: (@Sendable () -> Void)? = nil
    ) {
        self.database = database
        self.preferences = preferences
        self.homeChargingStore = HomeChargingStore(defaults: preferences.d, keychain: preferences.keychain)
        self.writer = Writer(beforePersist: beforePersist)
    }

    /// Main-actor-owned preference values resolved once per observation so the storage pass
    /// can run detached without capturing the non-Sendable `PreferencesStore`.
    private struct RecordingInputs: Sendable {
        var persistLocationHistory: Bool
        var storeChargingHistory: Bool
        var specification: VehicleSpecificationOverride?
        var tariffPricePerKwh: Double
        var nightTariffEnabled: Bool
        var nightTariffPricePerKwh: Double
        var nightTariffStartHour: Int
        var nightTariffEndHour: Int
        var currencySymbol: String
        var chargingPlace: ChargingSessionPlace
    }

    private struct RecordingRequest: Sendable {
        let state: VehicleState
        let inputs: RecordingInputs
        let database: VehicleDatabase
        let generation: VehicleDatabase.HistoryToken
        /// Present when the job also owns the authoritative snapshot write.
        var authoritative: AuthoritativeWrite?
    }

    private struct AuthoritativeWrite: Sendable {
        let parkedChargeLossActivity: VehicleActivity?
        /// Called on the writer queue once the write was admitted (`true`) or refused because an
        /// erase invalidated its token (`false`).
        let completion: @Sendable (Bool) -> Void
    }

    /// The derived history passes, delivered in order on one long-lived utility queue.
    ///
    /// This queue used to coalesce pending observations by VIN, which was safe only because the
    /// authoritative snapshot write sat *inside* the queued pass: a caller that saved twice
    /// raced its own first pass, so the queue could never hold two entries for one vehicle.
    /// Splitting the snapshot out (see `saveAuthoritative`) removed that accidental
    /// serialization, and coalescing would then drop observations the charging ledger needs —
    /// it confirms a stop from *two* consecutive observations (`requiredStopObservations`), so
    /// a dropped one is a lost session boundary. Every observation is therefore delivered, in
    /// the order it was enqueued, and `drain()` waits for all of them.
    private final class Writer: @unchecked Sendable {
        /// Backlog size that gets logged. Nothing is dropped at this point; the warning only
        /// flags a writer that is falling behind the observations queued behind it.
        private static let pendingHighWaterMark = 1000
        /// Hard backlog cap for derived-only observations (see `enqueue`); far above the
        /// logged high-water mark, so it fires only when the writer is wedged for days.
        private static let pendingHardLimit = 10_000

        private let lock = NSLock()
        private let queue = DispatchQueue(label: "com.hisingen.history-writer", qos: .utility)
        private let logger = AppLog.logger("history-writer")
        private var pending: [RecordingRequest] = []
        private var backlogReported = false
        private var draining = false
        private var idleWaiters: [CheckedContinuation<Void, Never>] = []
        private let beforePersist: (@Sendable () -> Void)?

        init(beforePersist: (@Sendable () -> Void)?) {
            self.beforePersist = beforePersist
        }

        func enqueue(_ request: RecordingRequest) {
            lock.lock()
            // Last-resort circuit breaker: a derived-only observation beyond the hard
            // limit is shed (and logged) instead of retained without bound. Requests
            // carrying the authoritative snapshot are never shed: their completion
            // must fire, and the snapshot is the correctness half of the write.
            if pending.count >= Self.pendingHardLimit, request.authoritative == nil {
                lock.unlock()
                logger.error("History writer shed one derived observation at the hard backlog limit")
                return
            }
            pending.append(request)
            if pending.count > Self.pendingHighWaterMark && !backlogReported {
                backlogReported = true
                logger.warning("History writer backlog exceeded \(Self.pendingHighWaterMark, privacy: .public) pending observations")
            }
            let shouldStart = !draining
            if shouldStart { draining = true }
            lock.unlock()
            if shouldStart {
                // The queued drainLoop owns the writer until every accepted observation lands.
                // A short-lived VehicleStateStore may be released immediately after `save`.
                queue.async { self.drainLoop() }
            }
        }

        func drain() async {
            await withCheckedContinuation { continuation in
                lock.lock()
                if !draining && pending.isEmpty {
                    lock.unlock()
                    continuation.resume()
                } else {
                    idleWaiters.append(continuation)
                    lock.unlock()
                }
            }
        }

        private func drainLoop() {
            while true {
                lock.lock()
                guard !pending.isEmpty else {
                    draining = false
                    let waiters = idleWaiters
                    idleWaiters.removeAll()
                    lock.unlock()
                    waiters.forEach { $0.resume() }
                    return
                }
                // Take the whole backlog in one swap instead of `removeFirst()` per request, which
                // shifted the rest of the array every time. `draining` stays true while the batch
                // is written, so `drain()` still waits for it.
                let batch = pending
                pending = []
                backlogReported = false
                lock.unlock()
                for request in batch {
                    beforePersist?()
                    if let authoritative = request.authoritative {
                        let saved = request.database.recordHistory(ifCurrent: request.generation) {
                            VehicleHistoryRecorder.recordActivitiesAndSnapshot(
                                request.state,
                                parkedChargeLossActivity: authoritative.parkedChargeLossActivity,
                                into: request.database)
                        }
                        authoritative.completion(saved)
                        guard saved else { continue }
                    }
                    request.database.recordHistory(ifCurrent: request.generation) {
                        VehicleHistoryRecorder.persistHistory(request)
                    }
                }
            }
        }
    }

    /// Queue one observation: the authoritative snapshot, its activity rows and the derived
    /// history, in that order on the writer queue. Nothing here touches SQLite or the history
    /// barrier, so a background writer or a `VACUUM` holding those locks cannot stall the main
    /// actor. Returns the history token the job runs under, or `nil` when an erase is in progress
    /// and nothing was queued. An erase that begins later invalidates the token, which is how the
    /// writer refuses the job and how a reader can tell the queued copy is no longer wanted.
    ///
    /// `snapshotPersisted` runs on the writer queue after the snapshot write finished or was
    /// refused; the store uses it to retire its in-memory overlay.
    @discardableResult
    func save(
        _ state: VehicleState, snapshotPersisted: @escaping @Sendable (Bool) -> Void = { _ in }
    ) -> VehicleDatabase.HistoryToken? {
        guard let token = database.historyToken(for: state.identity.vin) else { return nil }
        record(
            state, token: token,
            authoritative: AuthoritativeWrite(
                parkedChargeLossActivity: parkedChargeLoss(for: state), completion: snapshotPersisted))
        return token
    }

    /// Write the authoritative snapshot for one observation synchronously, deriving the activity
    /// rows in the same step. It blocks on the database locks, so production saves use
    /// `save(_:snapshotPersisted:)`; this is for callers that must read the row straight back.
    func saveAuthoritative(_ state: VehicleState) {
        guard let token = database.historyToken(for: state.identity.vin) else { return }
        _ = saveAuthoritative(state, token: token)
    }

    private func saveAuthoritative(_ state: VehicleState, token: VehicleDatabase.HistoryToken) -> Bool {
        database.recordHistory(ifCurrent: token) {
            Self.recordActivitiesAndSnapshot(
                state, parkedChargeLossActivity: parkedChargeLoss(for: state), into: database)
        }
    }

    func record(_ state: VehicleState) {
        guard let token = database.historyToken(for: state.identity.vin) else { return }
        record(state, token: token)
    }

    private func record(
        _ state: VehicleState, token: VehicleDatabase.HistoryToken, authoritative: AuthoritativeWrite? = nil
    ) {
        // Main-actor-owned preference values resolved once so the storage pass can run on the
        // utility queue without capturing the non-Sendable `PreferencesStore`.
        let storeChargingHistory = preferences.storeChargingHistory
        let inputs = RecordingInputs(
            persistLocationHistory: preferences.persistLocationHistory,
            storeChargingHistory: storeChargingHistory,
            specification: preferences.vehicleSpecificationOverride(for: state.identity.vin),
            tariffPricePerKwh: preferences.electricityPricePerKwh,
            nightTariffEnabled: preferences.nightTariffEnabled,
            nightTariffPricePerKwh: preferences.nightElectricityPricePerKwh,
            nightTariffStartHour: preferences.nightTariffStartHour,
            nightTariffEndHour: preferences.nightTariffEndHour,
            currencySymbol: preferences.currencySymbol,
            chargingPlace: storeChargingHistory && state.energy.chargingState.isActivelyCharging
                ? chargingPlace(for: state) : .home
        )
        writer.enqueue(RecordingRequest(
            state: state, inputs: inputs, database: database, generation: token,
            authoritative: authoritative
        ))
    }

    /// The parked-charge-loss activity this observation implies, advancing the detector's own
    /// per-VIN state. Main-actor owned, so it is resolved before either write path runs.
    private func parkedChargeLoss(for state: VehicleState) -> VehicleActivity? {
        guard preferences.storeChargingHistory else {
            parkedChargeLossDetector.reset(vin: state.identity.vin)
            return nil
        }
        return parkedChargeLossDetector.ingest(state)
    }

    func drain() async { await writer.drain() }

    func resetTransientState(vin: String? = nil) {
        parkedChargeLossDetector.reset(vin: vin)
    }

    /// The derived history tiers for one observation: everything that is appended after the
    /// authoritative snapshot, and that nothing reads back through `VehicleStateStore`.
    private nonisolated static func persistHistory(_ request: RecordingRequest) {
        recordAirQuality(request.state, into: request.database)
        recordTyrePressureAndWarnings(request.state, into: request.database)
        recordTelemetry(
            request.state,
            persistLocationHistory: request.inputs.persistLocationHistory,
            into: request.database
        )
        recordReportedVehicleHistory(request.state, into: request.database)
        recordBatteryHistory(request.state, inputs: request.inputs, into: request.database)
    }

    private nonisolated static func recordActivitiesAndSnapshot(
        _ state: VehicleState, parkedChargeLossActivity: VehicleActivity?, into database: VehicleDatabase
    ) {
        let previous = database.snapshots.loadSnapshot(for: state.identity.vin)
        if let parkedChargeLossActivity {
            database.history.recordActivities([parkedChargeLossActivity])
        }
        database.history.recordActivities(VehicleActivity.changes(from: previous, to: state))
        database.snapshots.saveSnapshot(state)
    }

    private nonisolated static func recordAirQuality(_ state: VehicleState, into database: VehicleDatabase) {
        // Cabin AQI comes from Polestar's GetPreCleaning service. Do not persist a value on
        // Volvo snapshots even if a stale or imported payload happens to carry that field.
        guard !state.isVolvo, let airQuality = state.airQuality else { return }
        database.history.recordAirQuality(
            vin: state.identity.vin,
            airQualityIndex: airQuality.airQualityIndex.map(Double.init),
            particulateMatter25: airQuality.particulateMatter25.map(Double.init),
            particulateMatter10: airQuality.particulateMatter10.map(Double.init),
            filterRemainingPercent: airQuality.filterRemainingPercent.map(Double.init),
            timestamp: state.freshness.fetchedAt
        )
    }

    /// Tyre pressures and the warning timeline both come from the health report. A stale or
    /// cached report says nothing about the present, so neither opens nor closes anything then.
    /// Warning levels without kilopascals (indirect TPMS) are not stored as pressures.
    private nonisolated static func recordTyrePressureAndWarnings(_ state: VehicleState, into database: VehicleDatabase) {
        guard state.hasFreshReading(.health, now: state.freshness.fetchedAt),
              let details = state.maintenance.details else { return }
        let readings = details.tyres.compactMap { tyre -> VehicleDatabase.TyrePressureReading? in
            guard let kilopascals = tyre.kilopascals else { return nil }
            return VehicleDatabase.TyrePressureReading(
                position: tyre.position, kilopascals: kilopascals,
                referenceKilopascals: tyre.referenceKilopascals)
        }
        if !readings.isEmpty {
            database.history.recordTyrePressure(
                vin: state.identity.vin, readings: readings, timestamp: state.freshness.fetchedAt)
        }
        database.history.syncWarningEvents(
            vin: state.identity.vin,
            active: Set(details.warnings),
            reported: Set(details.reportedWarnings),
            timestamp: state.freshness.fetchedAt)
    }

    private nonisolated static func recordTelemetry(
        _ state: VehicleState, persistLocationHistory: Bool, into database: VehicleDatabase
    ) {
        guard state.maintenance.odometerKm != nil || state.tripComputer.manualTripKm != nil
                || state.tripComputer.automaticTripKm != nil else { return }
        database.history.recordTelemetry(
            vin: state.identity.vin,
            odometerKm: state.maintenance.odometerKm.map(Double.init),
            tripManualKm: state.tripComputer.manualTripKm,
            tripAutoKm: state.tripComputer.automaticTripKm,
            avgConsumption: state.energy.diagnostics?.averageConsumption
                ?? state.fuelSystem.averageConsumptionLPer100Km,
            consumptionUnit: state.energy.diagnostics?.averageConsumption != nil
                ? "kwh"
                : (state.fuelSystem.averageConsumptionLPer100Km != nil ? "l" : nil),
            ambientTempC: state.weather?.temperatureCelsius,
            latitude: persistLocationHistory ? state.location?.latitude : nil,
            longitude: persistLocationHistory ? state.location?.longitude : nil,
            timestamp: state.freshness.fetchedAt
        )
    }

    private nonisolated static func recordReportedVehicleHistory(
        _ state: VehicleState, into database: VehicleDatabase
    ) {
        let vin = state.identity.vin
        let timestamp = state.freshness.fetchedAt
        if let connectivity = state.connectivity {
            database.history.recordConnectivity(
                vin: vin, networkType: connectivity.networkType, signalBars: connectivity.signalBars,
                wakeReason: connectivity.wakeReason, timestamp: timestamp
            )
        }
        database.history.recordCabinClimate(
            vin: vin, interiorCelsius: state.climateStatus?.interiorTemperatureCelsius,
            requestedCelsius: state.climateStatus?.requestedTemperatureCelsius,
            climateRunning: state.isClimateActive, timestamp: timestamp
        )
        if let version = state.softwareInfo?.installedVersion ?? state.softwareInfo?.version {
            database.history.recordSoftwareVersion(vin: vin, version: version, timestamp: timestamp)
        }
    }

    private nonisolated static func recordBatteryHistory(
        _ state: VehicleState, inputs: RecordingInputs, into database: VehicleDatabase
    ) {
        guard let batteryPercentage = state.energy.batteryPercentage else { return }
        let capacity = state.configuredCapacityReference(specification: inputs.specification).kwh
        database.charging.ingest(
            ChargingSessionObservation(
                vin: state.identity.vin,
                timestamp: state.freshness.fetchedAt,
                soc: batteryPercentage,
                chargingState: state.energy.chargingState,
                chargerConnection: state.energy.connection,
                powerKw: state.energy.powerWatts.map { Double($0) / 1_000 },
                voltageVolts: state.energy.voltageVolts.map(Double.init),
                currentAmps: state.energy.currentAmps.map(Double.init),
                chargingType: state.energy.type,
                targetSoc: state.energy.targetPercentage.map(Double.init)
            ),
            configuration: ChargingSessionLedgerConfiguration(
                usableCapacityKwh: capacity,
                tariffPricePerKwh: inputs.tariffPricePerKwh,
                nightTariffEnabled: inputs.nightTariffEnabled,
                nightTariffPricePerKwh: inputs.nightTariffPricePerKwh,
                nightTariffStartHour: inputs.nightTariffStartHour,
                nightTariffEndHour: inputs.nightTariffEndHour,
                currencySymbol: inputs.currencySymbol,
                locationName: chargingLocationName(for: state, persistLocationHistory: inputs.persistLocationHistory),
                place: inputs.chargingPlace
            ),
            recordingEnabled: inputs.storeChargingHistory
        )
        recordBatteryHealth(state, specification: inputs.specification, database: database)
        recordMetrics(state, storeChargingHistory: inputs.storeChargingHistory, into: database)
    }

    private nonisolated static func recordMetrics(
        _ state: VehicleState, storeChargingHistory: Bool, into database: VehicleDatabase
    ) {
        let vin = state.identity.vin
        let at = state.freshness.fetchedAt
        guard storeChargingHistory else { return }
        if let percentage = state.energy.batteryPercentage {
            database.history.recordBatteryLevel(
                vin: vin, percentage: percentage,
                plugged: state.energy.connection == .connected,
                exporting: state.energy.chargingState == .discharging, timestamp: at)
        }
        if let split = state.energy.diagnostics?.energyBreakdownByPeriod?.sinceCharge, split.hasData {
            let sample = EnergyBreakdownSample(
                driving: split.driving?.wattHours ?? 0, climate: split.climate?.wattHours ?? 0,
                battery: split.battery?.wattHours ?? 0, other: split.other?.wattHours ?? 0)
            database.history.recordEnergyBreakdown(vin: vin, sample: sample, timestamp: at)
        }
        if let consumption = state.energy.diagnostics?.averageConsumptionSinceCharge {
            database.history.recordConsumptionSinceCharge(vin: vin, kwhPer100Km: consumption, timestamp: at)
        }
    }

    private nonisolated static func chargingLocationName(for state: VehicleState, persistLocationHistory: Bool) -> String? {
        guard persistLocationHistory else { return nil }
        if let alias = state.chargeLocationPresence?.alias.trimmingCharacters(in: .whitespacesAndNewlines),
           !alias.isEmpty { return alias }
        guard let latitude = state.location?.latitude, let longitude = state.location?.longitude,
              (-90...90).contains(latitude), (-180...180).contains(longitude) else { return nil }
        return String(format: "%.4f°, %.4f°", latitude, longitude)
    }

    private func chargingPlace(for state: VehicleState) -> ChargingSessionPlace {
        if state.energy.type == .dc { return .publicCharging }
        guard let latitude = state.location?.latitude, let longitude = state.location?.longitude,
              latitude.isFinite, longitude.isFinite else { return .home }

        let pairedLocationIDs = Set(homeChargingStore.pairings
            .filter { $0.isPaired(toVehicle: state.identity.vin) }.compactMap(\.locationID))
        let homeLocations = state.energy.locations.filter {
            guard let latitude = $0.latitude, let longitude = $0.longitude else { return false }
            return $0.isSavedLocation && pairedLocationIDs.contains($0.id) && latitude.isFinite && longitude.isFinite
        }
        guard !homeLocations.isEmpty else { return .home }
        return ChargeLocationPresence.resolve(location: state.location, locations: homeLocations, previous: nil) == nil
            ? .publicCharging : .home
    }

    private nonisolated static func recordBatteryHealth(
        _ state: VehicleState,
        specification: VehicleSpecificationOverride?,
        database: VehicleDatabase
    ) {
        guard let odometer = state.maintenance.odometerKm else { return }
        if let estimate = BatteryHealthEstimator.estimate(
            state: state,
            specification: specification
        ) {
            database.history.recordBatteryHealthMilestone(
                vin: state.identity.vin,
                odometerKm: Double(odometer),
                sohPct: estimate.stateOfHealthPercent,
                degPct: estimate.degradationPercent,
                usableKwh: estimate.estimatedUsableCapacityKwh,
                measurementSource: BatteryHealthRecord.fullChargeRangeSource,
                timestamp: state.freshness.fetchedAt
            )
        }
        recordSessionBatteryHealth(
            state, odometerKm: Double(odometer),
            specification: specification, database: database
        )
    }

    private nonisolated static func recordSessionBatteryHealth(
        _ state: VehicleState,
        odometerKm: Double,
        specification: VehicleSpecificationOverride?,
        database: VehicleDatabase
    ) {
        guard state.powertrain.isElectricOnly,
              let reference = state.measuredCapacityReference(specification: specification)?.kwh,
              reference >= 5 else { return }
        let sessions = database.charging.recentChargingSessions(for: state.identity.vin, limit: 5)
        for session in sessions {
            guard let estimate = BatteryHealthEstimator.estimateFromChargingSession(
                session: session,
                referenceCapacityKwh: reference
            ) else { continue }
            database.history.recordBatteryHealthMilestone(
                vin: state.identity.vin,
                odometerKm: odometerKm,
                sohPct: estimate.stateOfHealthPercent,
                degPct: estimate.degradationPercent,
                usableKwh: estimate.estimatedUsableCapacityKwh,
                measurementSource: BatteryHealthRecord.sessionEnergySource,
                timestamp: estimate.recordedAt
            )
            break
        }
    }
}
