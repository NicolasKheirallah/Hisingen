import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

@Suite("Fleet and quota")
struct FleetAndQuotaTests {
    private let start = Date(timeIntervalSince1970: 1_800_000_000)

    @Test func usageIsGroupedByCarAndCauseAndResetsEachDay() {
        var usage = DataPortalUsage(day: "2027-01-01")
        usage.record(vin: "YSMTESTVIN0000001", cause: .scheduled, day: "2027-01-01")
        usage.record(vin: "YSMTESTVIN0000001", cause: .scheduled, day: "2027-01-01")
        usage.record(vin: nil, cause: .manual, day: "2027-01-01")
        #expect(usage.rows.map(\.calls) == [2, 1])
        #expect(!usage.counts.keys.joined().contains("YSMTESTVIN"))
        usage.record(vin: nil, cause: .manual, day: "2027-01-02")
        #expect(usage.rows.map(\.calls) == [1])
    }

    @Test func cadencePreviewCountsDisplacedReads() {
        let preview = DataPortalUsage.preview(cadence: 600, used: 8_900, secondsUntilReset: 6_000,
                                              callsPerRefresh: 14, dailyLimit: 10_000)
        #expect(preview.wantedReads == 140)
        #expect(preview.fittingReads == 98)
        #expect(preview.displacedReads == 42)
    }

    @Test func timingKeepsResponseAndEffectApartAndExcludesUnobservable() {
        func audit(_ id: String, _ status: String, _ ms: Int) -> RemoteCommandAuditRecord {
            RemoteCommandAuditRecord(id: id, vin: "V", command: "lock", status: status,
                                     executedAt: start, durationMs: ms, errorMessage: nil)
        }
        let timing = CommandTiming.summarize(
            [audit("a", "confirmed", 1_000), audit("b", "confirmation_timed_out", 3_000),
             audit("c", "acknowledged", 2_000)],
            confirmationSeconds: ["a": 12])
        #expect(timing.response?.samples == 3)
        #expect(timing.response?.median == 2)
        #expect(timing.observed?.median == 12)
        #expect(timing.confirmationRatePct == 50)
        #expect(timing.unobservable == 1)
    }

    @Test func aCarAddedAfterReviewIsNotIncluded() {
        let cars = [FleetActionPlan.Car(vin: "A", name: "A"), FleetActionPlan.Car(vin: "B", name: "B")]
        let plan = FleetActionPlan.make(command: .lock, cars: cars, members: ["a"]) { _ in nil }
        #expect(plan.approvedVINs == ["A"])
        let refused = FleetActionPlan.make(command: .lock, cars: cars, members: nil) {
            $0.vin == "B" ? "no" : nil
        }
        #expect(refused.approvedVINs == ["A"])
        #expect(refused.excluded.map(\.reason) == ["no"])
    }

    @MainActor
    @Test func approvedSendSkipsOtherCars() async {
        var sent: [String] = []
        let broadcaster = FleetCommandBroadcaster(
            vehicles: { [.init(vin: "A", displayName: "A"), .init(vin: "B", displayName: "B")] },
            send: { _, vin in sent.append(vin); return .uncertain(reason: "lost") })
        let report = await broadcaster.broadcast(.lock, approved: ["B"])
        #expect(sent == ["B"])
        #expect(report.run(startedAt: start).entries.map(\.outcome) == [.unknown])
    }

    @Test func eachCarsResultIsReadFromItsOwnAudit() {
        let entry = FleetRun.Entry(vin: "A", name: "A", outcome: .sent, reason: nil)
        let run = FleetRun(startedAt: start, commandIdentifier: "lock", title: "Lock", entries: [entry])
        func audit(_ vin: String, _ status: String) -> RemoteCommandAuditRecord {
            RemoteCommandAuditRecord(id: vin, vin: vin, command: "lock", status: status,
                                     executedAt: start, durationMs: nil, errorMessage: nil)
        }
        let soon = start.addingTimeInterval(5)
        let late = start.addingTimeInterval(3_600)
        #expect(run.status(of: entry, audits: [audit("B", "confirmed")], now: soon) == .waiting)
        #expect(run.status(of: entry, audits: [audit("A", "confirmed")], now: late) == .confirmed)
        #expect(run.status(of: entry, audits: [audit("A", "accepted")], now: late) == .expired)
        let lost = FleetRun.Entry(vin: "A", name: "A", outcome: .unknown, reason: "x")
        #expect(run.status(of: lost, audits: [audit("A", "failed")], now: late) == .unknown)
    }

    @MainActor
    @Test func erasingACarRemovesItFromGroupsAndRuns() {
        let defaults = UserDefaults(suiteName: "fleet-\(UUID().uuidString)")!
        let preferences = PreferencesStore(defaults: defaults)
        preferences.vehicleGroups = [VehicleGroup(name: "Home", vins: ["AAA", "BBB"])]
        preferences.fleetRuns = [FleetRun(startedAt: start, commandIdentifier: "lock", title: "Lock",
                                          entries: [.init(vin: "AAA", name: "A", outcome: .sent, reason: nil)])]
        preferences.clearLocalVehicleDefaults(for: "AAA")
        #expect(preferences.vehicleGroups.first?.vins == ["BBB"])
        #expect(preferences.fleetRuns.isEmpty)
    }
}
