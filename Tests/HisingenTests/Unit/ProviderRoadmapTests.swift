import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct ProviderRoadmapTests {
    private let now = Date(timeIntervalSince1970: 2_000_000_000)

    private func state(_ charging: ChargingState, fetchedAt: Date, battery: Double = 50,
                       cached: Bool = false) -> VehicleState {
        VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: battery, chargingState: charging),
            identity: VehicleIdentitySnapshot(availability: .unknown, vin: "TESTVIN"),
            freshness: SnapshotFreshness(isCached: cached, fetchedAt: fetchedAt, vehicleReportedAt: fetchedAt))
    }

    private func overridden(_ state: VehicleState, command: RemoteCommand) -> VehicleState {
        var state = state
        state.commandState.receipts = [CommandReceipt(
            commandIdentifier: command.identifier, issuedAt: now.addingTimeInterval(-600), command: command)]
        return state
    }

    @Test func overrideOutcomeNeedsAReadingFetchedAfterTheCommand() {
        let fresh = overridden(state(.charging, fetchedAt: now), command: .startChargingOverride)
        #expect(ChargeOverrideEvidence.outcome(for: fresh, now: now)
            == .init(startedOverride: true, charging: true))
        let resumed = overridden(state(.scheduled, fetchedAt: now), command: .stopChargingOverride)
        #expect(ChargeOverrideEvidence.outcome(for: resumed, now: now)
            == .init(startedOverride: false, charging: false))
        let old = overridden(state(.charging, fetchedAt: now.addingTimeInterval(-900)), command: .startChargingOverride)
        #expect(ChargeOverrideEvidence.outcome(for: old, now: now)?.charging == .some(nil))
        let offline = overridden(state(.charging, fetchedAt: now, cached: true), command: .startChargingOverride)
        #expect(ChargeOverrideEvidence.outcome(for: offline, now: now)?.charging == .some(nil))
        #expect(ChargeOverrideEvidence.outcome(for: state(.charging, fetchedAt: now), now: now) == nil)
    }

    @Test func plugAndChargeKeepsOnlyPresenceOfTheCertificate() throws {
        var capabilities = try JSONSerialization.jsonObject(
            with: JSONEncoder().encode(VehicleOTACapabilities(hasPlugAndChargeCertificate: false))) as? [String: Any] ?? [:]
        capabilities["hasPlugAndChargeCertificate"] = nil
        capabilities["plugAndChargeIdentifier"] = "PCID-OLD"
        let decoded = try JSONDecoder().decode(
            VehicleOTACapabilities.self, from: JSONSerialization.data(withJSONObject: capabilities))
        #expect(decoded.hasPlugAndChargeCertificate)
        let written = String(decoding: try JSONEncoder().encode(decoded), as: UTF8.self)
        #expect(!written.contains("PCID-OLD"))
    }

    @Test func pollenAndItsHourAreReadAndAbsentTypesStayUnknown() throws {
        let reading = try #require(OutdoorAirQualityClient.reading(from: ["current": [
            "time": 2_000_000_000, "european_aqi": 20, "birch_pollen": 12.5, "grass_pollen": NSNull()
        ] as [String: Any]]))
        #expect(reading.pollen == [.birch: 12.5])
        #expect(reading.observedAt == now)
        let url = try #require(OutdoorAirQualityClient.url(latitude: 57.7, longitude: 11.9))
        #expect(url.absoluteString.contains("birch_pollen"))
    }

    private func level(_ id: Int64, minutes: Double, _ value: Double, _ text: String) -> VehicleMetricRecord {
        VehicleMetricRecord(id: id, vin: "V", timestamp: now.addingTimeInterval(minutes * 60),
                            metric: "batteryLevel", value: value, text: text, ref: nil)
    }

    @Test func powerExportIsItsOwnSessionAndAGapSplitsIt() {
        let sessions = PowerExportSession.sessions(from: [
            level(1, minutes: 0, 80, "plugged"),
            level(2, minutes: 10, 80, "exporting"),
            level(3, minutes: 40, 70, "exporting"),
            level(4, minutes: 50, 68, "parked"),
            level(5, minutes: 600, 60, "exporting"),
            level(6, minutes: 800, 55, "exporting"),
            level(7, minutes: 830, 52, "exporting")
        ])
        #expect(sessions.map(\.usedPercent) == [12, 3])
        #expect(sessions.first?.end == now.addingTimeInterval(50 * 60))
    }

    @Test func theLowBatteryFloorWarnsDuringExportOnlyOnAFreshReading() {
        let detector = ChargingTransitionDetector()
        let start = detector.evaluate(previous: nil, current: state(.discharging, fetchedAt: now.addingTimeInterval(-60), battery: 30),
                                      lowBatteryThreshold: 20, now: now)
        let fresh = detector.evaluate(previous: start.baseline, current: state(.discharging, fetchedAt: now, battery: 19),
                                      lowBatteryThreshold: 20, now: now)
        #expect(fresh.events == [.lowBattery(threshold: 20)])
        let stale = detector.evaluate(previous: start.baseline, current: state(.discharging, fetchedAt: now, battery: 19),
                                      lowBatteryThreshold: 20, now: now.addingTimeInterval(3_600))
        #expect(stale.events.isEmpty)
    }

    @Test func aRefreshKeepsItsQueuedWritesThroughTheMerge() {
        var current = EnergyAndChargingSnapshot()
        current.pendingTimerSettings = true
        current.climateTimerSettings = ClimateTimerSettings(driverSeat: 1)
        let merged = current.merging(previous: EnergyAndChargingSnapshot(),
                                     policy: SnapshotMergePolicy(features: FeatureSelection(enabled: Set(AppFeature.allCases)),
                                                                 refreshedFeatures: nil,
                                                                 failedFeatures: [], isCommandLocked: false, fetchedAt: now))
        #expect(merged.pendingTimerSettings == true)
        #expect(merged.climateTimerSettings?.driverSeat == 1)
    }
}
