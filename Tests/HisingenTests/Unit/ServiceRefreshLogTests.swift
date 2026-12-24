import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Service refresh log")
struct ServiceRefreshLogTests {
    private let start = Date(timeIntervalSince1970: 1_790_000_000)
    private let features = FeatureSelection(enabled: [.chargingDetails, .vehicleHealth, .exteriorStatus])

    private func snapshot(_ minute: Double, battery: Double? = nil, odometer: Int? = nil,
                          failed: [AppFeature] = [], causes: [ProviderServiceFailure]? = nil) -> VehicleState {
        var state = vehicle(vin: "SERVICELOGVIN0001", battery: battery, rangeKm: nil, odometerKm: odometer,
                            unavailableFeatures: failed, fetchedAt: start.addingTimeInterval(minute * 60), reportedAt: nil)
        if let causes {
            var report = ProviderCapabilityReport(providerName: "Volvo", channel: .volvo)
            report.serviceFailures = causes
            state.providerReport = report
        }
        return state
    }

    @Test func repeatedFailuresKeepTheLastGoodTimeAndTheFirstFailure() throws {
        let missing = [ProviderServiceFailure(feature: .chargingDetails, service: "energy-state", label: "Energy", cause: .missingPermission)]
        var state = snapshot(0, battery: 60, odometer: 1_000).mergingLastKnown(from: nil, features: features)
        for minute in [5.0, 10, 15] {
            state = snapshot(minute, odometer: 1_000 + Int(minute), causes: missing).mergingLastKnown(from: state, features: features)
        }
        let energy = try #require(state.freshness.serviceLog?.records[.chargingDetails])
        #expect(energy.lastSuccess == start)
        #expect(energy.failingSince == start.addingTimeInterval(300))
        #expect(energy.cause == .missingPermission)
        #expect(state.energy.batteryPercentage == 60)
        let health = try #require(state.freshness.serviceLog?.records[.vehicleHealth])
        #expect(health.lastSuccess == start.addingTimeInterval(900))
        #expect(health.failingSince == nil)
    }

    @Test func recoveryComparesWithTheLastGoodValuesPerService() throws {
        var state = snapshot(0, battery: 60, odometer: 1_000).mergingLastKnown(from: nil, features: features)
        state = snapshot(5, odometer: 1_010).mergingLastKnown(from: state, features: features)
        state = snapshot(10, battery: 48, odometer: 1_010).mergingLastKnown(from: state, features: features)
        let changes = try #require(state.freshness.serviceLog).changes(to: state, unit: .kilometers)
        // The odometer did not move between its own last two answers, so only the battery changed.
        #expect(changes.map(\.id) == ["battery"])
        #expect(changes.first?.since == start)
    }

    @Test func aNarrowRefreshLeavesOtherServicesAlone() throws {
        let first = snapshot(0, battery: 60, odometer: 1_000).mergingLastKnown(from: nil, features: features)
        let second = snapshot(5, battery: 61).mergingLastKnown(from: first, features: features, refreshedFeatures: [.chargingDetails])
        let record = try #require(second.freshness.serviceLog?.records[.vehicleHealth])
        #expect(record.lastSuccess == start)
        #expect(record.failingSince == nil)
    }

    @Test func theLogSurvivesStorageAndOlderSnapshotsStillDecode() throws {
        let state = snapshot(0, battery: 60).mergingLastKnown(from: nil, features: features)
        let data = try JSONEncoder().encode(state.freshness)
        #expect(try JSONDecoder().decode(SnapshotFreshness.self, from: data).serviceLog == state.freshness.serviceLog)
        var object = try #require(JSONSerialization.jsonObject(with: data) as? [String: Any])
        object["serviceLog"] = nil
        let old = try JSONDecoder().decode(SnapshotFreshness.self, from: JSONSerialization.data(withJSONObject: object))
        #expect(old.serviceLog == nil)
    }
}
