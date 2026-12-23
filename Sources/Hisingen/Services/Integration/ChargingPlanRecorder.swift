import AppKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// When this Mac slept while Hisingen was open. A sleep that ended with the app gone is dropped,
/// because the Mac may have been shut down.
@MainActor
final class SystemSleepLog {
    private(set) var intervals: [DateInterval] = []
    private var asleepSince: Date?
    private var observers: [any NSObjectProtocol] = []
    private let now: @Sendable () -> Date
    private static let limit = 40

    init(now: @escaping @Sendable () -> Date = { Date() }) { self.now = now }

    func start() {
        guard observers.isEmpty else { return }
        let center = NSWorkspace.shared.notificationCenter
        observers = [
            center.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.willSleep() }
            },
            center.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.didWake() }
            }
        ]
    }

    /// Finished sleeps, and the one that is ending while the Mac's wake notice is still on its way.
    var known: [DateInterval] {
        intervals + (asleepSince.map { [DateInterval(start: $0, end: max($0, now()))] } ?? [])
    }

    func willSleep() { asleepSince = now() }

    func didWake() {
        guard let since = asleepSince else { return }
        asleepSince = nil
        intervals.append(DateInterval(start: since, end: max(since, now())))
        intervals = Array(intervals.suffix(Self.limit))
    }
}

/// Follows the planner's own plans from the moment they are made until their result is known.
@MainActor
final class ChargingPlanRecorder {
    private let ledger: ChargingPlanLedger
    private let storesHistory: () -> Bool
    private var active: [ChargingPlanRecord]

    init(ledger: ChargingPlanLedger, storesHistory: @escaping () -> Bool) {
        self.ledger = ledger
        self.storesHistory = storesHistory
        active = ledger.active()
    }

    func current(for vin: String, now: Date) -> ChargingPlanRecord? {
        active.last { $0.vin == vin.normalizedVIN && now < $0.deadline }
    }

    /// Takes the plan just computed: keeps the running one, or replaces it with a new revision.
    func observe(_ plan: ChargingPlanRecord, now: Date) {
        guard let old = current(for: plan.vin, now: now) else {
            active.append(plan)
            insert(plan)
            return
        }
        guard old.isReplaced(by: plan, now: now) else { return }
        var next = plan
        next.revision = old.revision + 1
        close(old, as: .superseded)
        active.append(next)
        insert(next)
    }

    func note(_ obstacle: ChargingPlanRecord.WindowStatus?, vin: String, now: Date) {
        update(vin: vin, now: now) { $0.note(obstacle, now: now) }
    }

    func markStart(_ status: ChargingPlanRecord.WindowStatus, vin: String, now: Date) {
        update(vin: vin, now: now) { $0.markStart(status, now: now) }
    }

    /// Settles what can be settled and returns the windows found to have been missed since the last call.
    func settle(sleep: [DateInterval], now: Date, state: (String) -> VehicleState?)
        -> [(vin: String, window: ChargingPlanRecord.Window)] {
        var missed: [(vin: String, window: ChargingPlanRecord.Window)] = []
        for record in active {
            let car = state(record.vin)
            var updated = record
            let connection = car?.energy.connection
            let recognised = car?.energy.chargingState.isRecognised == true
            updated.settle(ChargingPlanObservation(
                now: now, battery: car?.energy.batteryPercentage,
                batteryAt: car?.reportedDate(for: .battery), sleep: sleep,
                isCharging: recognised ? car?.energy.chargingState.isActivelyCharging : nil,
                isPluggedIn: connection == .connected ? true : (connection == .disconnected ? false : nil),
                chargingAt: car?.reportedDate(for: .charging),
                chargeLimit: car?.energy.targetPercentage))
            guard updated != record else { continue }
            for (before, after) in zip(record.windows, updated.windows) where before.status == .waiting && after.status.missed {
                missed.append((record.vin, after))
            }
            replace(updated)
        }
        return missed
    }

    /// The strict household cap cut the plan short.
    func noteCapped(vin: String, now: Date) {
        update(vin: vin, now: now) { $0.addEvent(.cappedByHousehold, at: now) }
    }

    func cancelAll() {
        for record in active { close(record, as: .cancelled) }
    }

    /// Another planner took the car over.
    func handOver(vin: String) {
        for record in active where record.vin == vin.normalizedVIN { close(record, as: .superseded) }
    }

    private func update(vin: String, now: Date, _ change: (inout ChargingPlanRecord) -> Void) {
        guard var record = current(for: vin, now: now) else { return }
        let before = record
        change(&record)
        if record != before { replace(record) }
    }

    private func close(_ record: ChargingPlanRecord, as state: ChargingPlanRecord.State) {
        var closed = record
        closed.state = state
        replace(closed)
    }

    private func replace(_ record: ChargingPlanRecord) {
        active.removeAll { $0.id == record.id }
        if record.state == .active { active.append(record) }
        ledger.update(record)
    }

    private func insert(_ record: ChargingPlanRecord) {
        if storesHistory() { ledger.insert(record) }
    }
}
