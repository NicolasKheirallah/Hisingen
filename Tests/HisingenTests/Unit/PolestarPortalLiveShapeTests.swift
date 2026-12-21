import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The shapes the live portal sent on 2026-12-21, with identifiers removed. The recorded
/// fixtures carry complete timers and RFC 3339 dates; the live service leaves zeros out, writes
/// `updatedAt` as epoch milliseconds, and marks offset timers `utc0`.
struct PolestarPortalLiveShapeTests {
    private let stockholm = TimeZone(identifier: "Europe/Stockholm")!
    private let winter = Date(timeIntervalSince1970: 1_797_800_000)

    private func decode<T: Decodable>(_ json: String) throws -> T {
        try JSONDecoder().decode(T.self, from: Data(json.utf8))
    }

    private func state(
        targetSoc: PolestarTargetSocDTO? = nil, ampLimit: PolestarAmpLimitDTO? = nil,
        globalChargeTimer: PolestarGlobalChargeTimerDTO? = nil,
        parkingClimateTimer: PolestarParkingClimateTimerDTO? = nil
    ) -> VehicleState {
        PolestarPortalSnapshotAssembler.assembleVehicleState(
            vin: "VIN",
            bundle: PolestarPortalTelemetryBundle(
                battery: nil, exterior: nil, health: nil, availability: nil, odometer: nil, location: nil,
                parkingClimatization: nil, preCleaning: nil, targetSoc: targetSoc, ampLimit: ampLimit,
                chargeLocations: nil, globalChargeTimer: globalChargeTimer,
                parkingClimateTimer: parkingClimateTimer, chargeNow: nil
            ),
            weather: nil, now: winter, timeZone: stockholm
        )
    }

    @Test func climateTimersKeepTheTimeTheCarShows() throws {
        let timers: PolestarParkingClimateTimerDTO = try decode("""
        {"vin": "VIN", "utc0": true, "parkingClimateTimers": [
          {"readyAt": {"hour": 5, "minute": 30, "timeZone": {"offsetMinutes": 60}}, "activated": true, "repeat": true},
          {"readyAt": {"hour": 7, "timeZone": {"offsetMinutes": 60}}},
          {"readyAt": {"timeZone": {"offsetMinutes": 60}}},
          {"readyAt": {}}]}
        """)
        let schedules = timers.toClimateSchedules(timeZone: stockholm, now: winter)
        #expect(schedules.map(\.startHour) == [5, 7, 0, nil])
        #expect(schedules.map(\.startMinute) == [30, 0, 0, nil])
    }

    @Test func utcFlagStillConvertsATimeWithoutAnOffset() throws {
        let time: PolestarDailyTimeDTO = try decode(#"{"hour": 23, "minute": 15}"#)
        #expect(time.localHour(isUtc0: true, timeZone: stockholm, now: winter) == 0)
        #expect(time.localMinute(isUtc0: true, timeZone: stockholm, now: winter) == 15)
        #expect(time.localHour(isUtc0: false, timeZone: stockholm, now: winter) == 23)
    }

    @Test func anEmptyPendingTimerIsNotQueued() throws {
        let idle: PolestarGlobalChargeTimerDTO = try decode("""
        {"vin": "VIN", "globalChargeTimer": {"start": {"hour": 5}, "stop": {"hour": 7}, "activated": false},
         "pendingGlobalChargeTimer": {"metadata": {}}}
        """)
        #expect(state(globalChargeTimer: idle).energy.pendingGlobalChargeTimer != true)
        let queued: PolestarGlobalChargeTimerDTO = try decode("""
        {"vin": "VIN", "pendingGlobalChargeTimer": {"start": {"hour": 5}, "metadata": {}}}
        """)
        #expect(state(globalChargeTimer: queued).energy.pendingGlobalChargeTimer == true)
        let settings: PolestarParkingClimateTimerDTO = try decode(#"{"vin": "VIN", "pendingTimerSettings": {}}"#)
        #expect(state(parkingClimateTimer: settings).energy.pendingTimerSettings != true)
    }

    @Test func settingTimesReadEpochMilliseconds() throws {
        let target: PolestarTargetSocDTO = try decode("""
        {"vin": "VIN", "targetSoc": {"batteryChargeTargetLevel": 90, "updatedAt": "1797706525496"}}
        """)
        let limit: PolestarAmpLimitDTO = try decode("""
        {"vin": "VIN", "ampLimit": {"ampLimit": 20, "updatedAtTimestamp": {"seconds": "1794863645"}}}
        """)
        let energy = state(targetSoc: target, ampLimit: limit).energy
        #expect(energy.targetPercentageReportedAt == Date(timeIntervalSince1970: 1_797_706_525.496))
        #expect(energy.currentLimitReportedAt == Date(timeIntervalSince1970: 1_794_863_645))
    }

    @Test func aFailedCleaningCycleReportsNoAirQuality() throws {
        let failed: PolestarPreCleaningDTO = try decode("""
        {"vin": "VIN", "lastCycleValid": false, "measuredAirQualityIndex": 0, "measuredParticulateMatter25": 0}
        """)
        #expect(failed.toVehicleAirQuality().airQualityIndex == nil)
        #expect(failed.toVehicleAirQuality().particulateMatter25 == nil)
        let clean: PolestarPreCleaningDTO = try decode("""
        {"vin": "VIN", "lastCycleValid": true, "measuredAirQualityIndex": 12, "measuredParticulateMatter25": 0}
        """)
        #expect(clean.toVehicleAirQuality().airQualityIndex == 12)
        #expect(clean.toVehicleAirQuality().particulateMatter25 == 0)
    }

    @Test @MainActor func aMissingAccountIDIsNamedBeforeAnyRequest() async throws {
        let scoped = ScopedPreferences(label: "portal-account")
        let api = PolestarDataPortalAPI(keychain: scoped.keychain, preferences: scoped.store,
                                        credentialReader: { ("client", "secret", nil) })
        guard BuiltinPolestarSecrets.dataPortalAccountID.isEmpty else { return }
        await #expect { try await api.prepareSession() } throws: { error in
            if case PolestarDataPortalError.accountIDMissing = error { return true }
            return false
        }
    }

    @Test func powerFromAnEndedChargeIsDropped() {
        var unplugged = EnergyAndChargingSnapshot(
            batteryPercentage: 79, chargingState: .idle, powerWatts: 10_272, currentAmps: 16,
            voltageVolts: 230, connection: .disconnected)
        unplugged.dropStalePowerFlow()
        #expect(unplugged.powerWatts == nil)
        #expect(unplugged.currentAmps == nil)
        #expect(unplugged.voltageVolts == nil)

        // The merge would otherwise carry the previous figures into a snapshot without any.
        let charging = EnergyAndChargingSnapshot(
            batteryPercentage: 79, chargingState: .charging, powerWatts: 10_272, connection: .connected)
        let policy = SnapshotMergePolicy(
            features: FeatureSelection(enabled: [.chargingDetails]), refreshedFeatures: nil,
            failedFeatures: [], isCommandLocked: false, fetchedAt: winter)
        #expect(EnergyAndChargingSnapshot(chargingState: .idle, connection: .disconnected)
            .merging(previous: charging, policy: policy).powerWatts == nil)
        #expect(EnergyAndChargingSnapshot(chargingState: .charging, connection: .connected)
            .merging(previous: charging, policy: policy).powerWatts == 10_272)
    }
}
