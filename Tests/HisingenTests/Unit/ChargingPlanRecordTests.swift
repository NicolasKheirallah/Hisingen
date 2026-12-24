import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let base = Date(timeIntervalSince1970: 1_790_000_000)
private func hours(_ value: Double) -> Date { base.addingTimeInterval(value * 3_600) }

private func plan(_ windows: [(Double, Double)] = [(2, 4)], target: Int = 80, readyBy: Double? = nil,
                  executor: String = "vehicle", vin: String = "CAR1") -> ChargingPlanRecord {
    ChargingPlanRecord(
        vin: vin, createdAt: base, revision: 1, targetPercentage: target,
        deadline: hours(readyBy ?? windows.last!.1), hasReadyBy: readyBy != nil, executor: executor,
        windows: windows.map { .init(start: hours($0.0), end: hours($0.1)) }, startPercentage: 40)
}

private func seen(_ now: Double, _ battery: Double? = nil, at: Double? = nil, sleep: [(Double, Double)] = []) -> ChargingPlanObservation {
    ChargingPlanObservation(now: hours(now), battery: battery, batteryAt: at.map(hours),
                            sleep: sleep.map { DateInterval(start: hours($0.0), end: hours($0.1)) })
}

@Suite("Charging plan records")
struct ChargingPlanRecordTests {
    @Test func aReadingAtTheTargetFinishesThePlan() {
        var record = plan()
        record.markStart(.started, now: hours(2))
        record.settle(seen(3.5, 80, at: 3.4))
        #expect(record.state == .finished)
        #expect(record.outcome == .reached)
    }

    @Test func aLevelReportedAfterTheChargeShowsTheShortfall() {
        var record = plan(readyBy: 7)
        record.markStart(.started, now: hours(2))
        record.settle(seen(5, 65, at: 4.5))
        #expect(record.state == .active)
        record.settle(seen(7, 65, at: 4.5))
        #expect(record.outcome == .short)
        #expect(record.observedPercentage == 65)
    }

    @Test func aStaleOrUndatedReadingLeavesTheResultUnknown() {
        for at in [1.0, nil] as [Double?] {
            var record = plan()
            record.markStart(.started, now: hours(2))
            record.settle(seen(4.1, 60, at: at))
            #expect(record.state == .active)
            record.settle(seen(4.6, 60, at: at))
            #expect(record.outcome == .unknown)
            #expect(record.observedPercentage == nil)
        }
    }

    @Test func missedWindowsAreMatchedAgainstRealSleep() {
        var asleep = plan()
        asleep.settle(seen(6, sleep: [(1, 5)]))
        #expect(asleep.windows[0].status == .macAsleep)

        var closed = plan()
        closed.settle(seen(6, sleep: [(0, 1), (4.5, 5)]))
        #expect(closed.windows[0].status == .appNotRunning)

        // Awake with no usable reading is not a missed action on the Mac.
        var noReading = plan()
        noReading.note(.noReading, now: hours(3))
        noReading.settle(seen(6, sleep: [(3.5, 5)]))
        #expect(noReading.windows[0].status == .noReading)
        #expect(!noReading.windows[0].status.missedOnMac)
    }

    @Test func splitWindowsKeepSeparateResults() {
        var record = plan([(1, 2), (4, 5)], readyBy: 7)
        record.markStart(.started, now: hours(1))
        record.settle(seen(5.5, sleep: [(3, 5.2)]))
        #expect(record.windows.map(\.status) == [.started, .macAsleep])
    }

    @Test func onlyAMaterialChangeReplacesAPlan() {
        let record = plan(readyBy: 7)
        #expect(!record.isReplaced(by: plan([(2.05, 4.05)], readyBy: 7), now: hours(1)))
        #expect(record.isReplaced(by: plan([(3, 5)], readyBy: 7), now: hours(1)))
        #expect(record.isReplaced(by: plan(target: 90, readyBy: 7), now: hours(3)))
        #expect(record.isReplaced(by: plan(readyBy: 7, executor: "charger:x"), now: hours(1)))
        // The running window is drawn shorter at every check. That is progress, not a new plan.
        #expect(!record.isReplaced(by: plan([(3, 4)], readyBy: 7), now: hours(3)))
        #expect(record.isReplaced(by: plan([(5, 6)], readyBy: 7), now: hours(4.5)))
    }
}

@Suite("Charging plan recorder", .serialized)
@MainActor
struct ChargingPlanRecorderTests {
    private func recorder(_ database: VehicleDatabase, stores: Bool = true) -> ChargingPlanRecorder {
        ChargingPlanRecorder(ledger: database.chargingPlans) { stores }
    }

    @Test func revisionsAndCancellationsStaySeparate() {
        let database = VehicleDatabase.inMemory()
        let recorder = recorder(database)
        recorder.observe(plan(readyBy: 7), now: base)
        recorder.observe(plan([(3, 5)], readyBy: 7), now: hours(1))
        recorder.cancelAll()
        let stored = database.chargingPlans.records(for: "CAR1").sorted { $0.revision < $1.revision }
        #expect(stored.map(\.revision) == [1, 2])
        #expect(stored.map(\.state) == [.superseded, .cancelled])
        #expect(stored.allSatisfy { $0.outcome == nil })
    }

    @Test func aPlanSurvivesARelaunchAndReportsItsMissOnce() {
        let database = VehicleDatabase.inMemory()
        recorder(database).observe(plan(), now: base)
        let relaunched = recorder(database)
        let sleep = [DateInterval(start: hours(1), end: hours(5))]
        #expect(relaunched.settle(sleep: sleep, now: hours(5), state: { _ in nil }).map(\.window.status) == [.macAsleep])
        #expect(relaunched.settle(sleep: sleep, now: hours(5.1), state: { _ in nil }).isEmpty)
        #expect(database.chargingPlans.records(for: "CAR1").first?.outcome == .unknown)
    }

    @Test func nothingIsStoredWithHistoryOffAndErasedRecordsStayErased() throws {
        let off = VehicleDatabase.inMemory()
        recorder(off, stores: false).observe(plan(), now: base)
        #expect(off.chargingPlans.records(for: "CAR1").isEmpty)

        let database = VehicleDatabase.inMemory()
        let recorder = recorder(database)
        recorder.observe(plan(), now: base)
        try database.wipeVehicleOrThrow(for: "CAR1")
        _ = recorder.settle(sleep: [], now: hours(5), state: { _ in nil })
        #expect(database.chargingPlans.records(for: "CAR1").isEmpty)
    }

    @Test func theSleepLogCountsTheSleepThatIsEnding() {
        let clock = LockedDate(base)
        let log = SystemSleepLog(now: { clock.value })
        log.willSleep()
        clock.value = hours(3)
        #expect(log.known == [DateInterval(start: base, end: hours(3))])
        log.didWake()
        log.didWake()
        #expect(log.intervals.count == 1)
    }
}

private final class LockedDate: @unchecked Sendable {
    private let lock = NSLock()
    private var stored: Date
    init(_ date: Date) { stored = date }
    var value: Date {
        get { lock.withLock { stored } }
        set { lock.withLock { stored = newValue } }
    }
}
