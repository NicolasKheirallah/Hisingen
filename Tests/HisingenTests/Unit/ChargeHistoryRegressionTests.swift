import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Charge history regression tests")
struct ChargeHistoryRegressionTests {
    @Test("Unfinished sessions never appear as completed history")
    func unfinishedSessionIsExcluded() {
        let database = VehicleDatabase.inMemory()
        let vin = "ACTIVE-HISTORY-VIN"
        let startedAt = Date(timeIntervalSince1970: 1_780_000_000)

        let id = database.charging.startChargingSession(
            vin: vin, startSoc: 62, startedAt: startedAt
        )
        database.charging.recordChargingSample(
            sessionId: id, vin: vin, soc: 62, powerKw: 4,
            voltage: nil, current: nil, timestamp: startedAt
        )

        #expect(database.charging.activeChargingSession(for: vin)?.id == id)
        #expect(database.charging.recentChargingSessions(for: vin).isEmpty)

        database.charging.completeChargingSession(ChargingSessionCompletion(
            id: id, endSoc: 62, energyDeliveredKwh: 0,
            peakPowerKw: 4, averagePowerKw: 4,
            endedAt: startedAt.addingTimeInterval(60)
        ))
        #expect(database.charging.recentChargingSessions(for: vin).isEmpty)
    }

    @Test("Legacy summary is reconciled with its observed charging samples")
    func legacySummaryAndSamplesAreReconciled() throws {
        let database = VehicleDatabase.inMemory()
        let vin = "LEGACY-HISTORY-VIN"
        let startedAt = Date(timeIntervalSince1970: 1_780_000_000)
        let firstObservedAt = startedAt.addingTimeInterval(9 * 60 * 60 + 46 * 60)
        let endedAt = startedAt.addingTimeInterval(10 * 60 * 60 + 12 * 60)

        let id = database.charging.startChargingSession(
            vin: vin, startSoc: 42, startedAt: startedAt
        )
        database.charging.recordChargingSample(
            sessionId: id, vin: vin, soc: 70, powerKw: 4,
            voltage: nil, current: nil, timestamp: firstObservedAt
        )
        database.charging.recordChargingSample(
            sessionId: id, vin: vin, soc: 72, powerKw: 4,
            voltage: nil, current: nil, timestamp: endedAt
        )
        // Reproduce the old failure: the durable final values were all written as zero.
        database.charging.completeChargingSession(ChargingSessionCompletion(
            id: id, endSoc: 42, energyDeliveredKwh: 0,
            peakPowerKw: 4, averagePowerKw: 4, endedAt: endedAt
        ))

        let record = try #require(database.charging.recentChargingSessions(for: vin).first)
        let session = database.charging.domainSession(from: record, usableCapacityKwh: 79)

        #expect(session.startBatteryPercentage == 42)
        #expect(session.endBatteryPercentage == 72)
        #expect(session.percentageAdded == 30)
        #expect(abs(session.kwhDelivered - 23.7) < 0.001)
        #expect(session.durationMinutes == 612)
        #expect(session.samples.first?.batteryPercentage == session.startBatteryPercentage)
        #expect(session.samples.last?.batteryPercentage == session.endBatteryPercentage)
        #expect(session.samples.first?.timestamp == session.startDate)
        #expect(session.samples.last?.timestamp == session.endDate)

        let dashboardSession = database.charging.reconciled(record, usableCapacityKwh: 79)
        #expect(dashboardSession.endSoc == 72)
        #expect(abs(dashboardSession.energyDeliveredKwh - 23.7) < 0.001)

        database.charging.reconcileLegacySummaries(for: vin, usableCapacityKwh: 79)
        let repairedRecord = try #require(database.charging.recentChargingSessions(for: vin).first)
        #expect(repairedRecord.endSoc == 72)
        #expect(abs(repairedRecord.energyDeliveredKwh - 23.7) < 0.001)
    }

    @Test("Session end reconciliation clamps each timestamp beyond five minutes")
    func sessionEndDateClampsFutureTimestamps() {
        let now = Date(timeIntervalSince1970: 1_780_000_000)
        let boundary = now.addingTimeInterval(300)
        let beyondBoundary = now.addingTimeInterval(301)

        #expect(ChargingSessionLedger.resolvedEndDate(reported: beyondBoundary, observed: boundary, now: now) == boundary)
        #expect(ChargingSessionLedger.resolvedEndDate(reported: boundary, observed: beyondBoundary, now: now) == boundary)
        #expect(ChargingSessionLedger.resolvedEndDate(reported: beyondBoundary, observed: beyondBoundary, now: now) == now)
    }

    @Test("Finalization uses the last charging sample when the stop snapshot SoC is stale")
    @MainActor
    func staleStopSnapshotDoesNotEraseCharge() async throws {
        let database = VehicleDatabase.inMemory()
        let suite = TestDefaults.suite("ChargeHistoryRegressionTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)
        preferences.storeChargingHistory = true
        let store = VehicleStateStore(
            defaults: defaults, database: database, preferences: preferences
        )
        let vin = "STALE-STOP-VIN"
        // `loadSnapshot` expires rows older than 7 days on read, so the timeline must sit
        // near "now": a fixed 2026 epoch made every snapshot expire before the assertion.
        // Whole seconds only: the SQLite date roundtrip truncates sub-second precision.
        let startedAt = Date(timeIntervalSince1970: Double(Int(Date().timeIntervalSince1970) - 7_200))

        // `save` answers reads through the store at once, so the timeline order is guaranteed
        // without polling. The ledger ingest is one of the coalesced derived passes,
        // so drain once after the timeline before reading the sessions it produced.
        let timeline: [(soc: Double, charging: Bool, powerWatts: Int?, at: Date)] = [
            (40, true, nil, startedAt),
            (55, true, 4_000, startedAt.addingTimeInterval(3_600)),
            // The provider can return an older SoC in the first non-charging snapshot.
            (40, false, nil, startedAt.addingTimeInterval(3_660)),
            // A second idle observation confirms that this is a real stop rather than a
            // one-poll provider glitch.
            (40, false, nil, startedAt.addingTimeInterval(3_720))
        ]
        for observation in timeline {
            store.save(state(
                vin: vin, soc: observation.soc, charging: observation.charging,
                powerWatts: observation.powerWatts, at: observation.at
            ))
            #expect(
                store.snapshot(for: vin)?.freshness.fetchedAt == observation.at,
                "observation at \(observation.at) was not readable straight after save"
            )
        }
        await store.drainHistory()

        let session = try #require(database.charging.recentChargingSessions(for: vin).first)
        #expect(session.startSoc == 40)
        #expect(session.endSoc == 55)
        #expect(abs(session.energyDeliveredKwh - 11.85) < 0.001)
        #expect(session.peakPowerKw == 4)
        #expect(session.averagePowerKw == 4)
        #expect(session.startedAt == startedAt)
        #expect(session.endedAt == startedAt.addingTimeInterval(3_720))
    }

    @MainActor
    private func state(
        vin: String, soc: Double, charging: Bool, powerWatts: Int?, at date: Date
    ) -> VehicleState {
        // TESTS-12: thin wrapper over the shared TestSupport fixture builder.
        vehicle(
            vin: vin, battery: soc, rangeKm: nil,
            state: charging ? .charging : .idle,
            connection: charging ? .connected : .disconnected,
            chargingType: charging ? .ac : .none,
            powerWatts: powerWatts,
            modelYear: "2024",
            fetchedAt: date, reportedAt: date
        )
    }
}
