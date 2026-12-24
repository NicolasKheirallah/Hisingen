import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Runs a routine's steps one at a time through the dispatch every other entry point uses. Each
/// dispatch returns only once the provider has answered, which releases the in-flight lane, so
/// the next step is never refused as busy. Every step is checked before the first is sent, and
/// dispatch checks each one again on its turn. A refusal, a deferral or a failure stops the run,
/// and the steps already sent stay sent.
@MainActor
struct CommandRoutineExecutor {
    typealias Dispatch = (RemoteCommand) async -> RemoteCommandDispatchOutcome

    /// One poll a second. A receipt times out by itself after five minutes, so this ends a wait
    /// only when the receipt can no longer do so.
    static let maximumPolls = Int(CommandReceipt.maximumConfirmationDuration) + 60

    var vin = ""
    /// Why this step cannot run now, or nil when it can.
    var blockReason: (RemoteCommand) -> String? = { _ in nil }
    /// Why the whole run must end, such as another account taking over.
    var interruption: () -> String? = { nil }
    var canObserve: (RemoteCommand) -> Bool = { _ in true }
    /// The receipt filed by the dispatch that just returned.
    var newestReceipt: (_ since: Date) -> UUID? = { _ in nil }
    var receiptStatus: (UUID) -> CommandConfirmationStatus? = { _ in nil }
    var pause: () async -> Void = { try? await Task.sleep(for: .seconds(1)) }
    var progress: (_ stepIndex: Int, _ isWaiting: Bool) -> Void = { _, _ in }
    var now: () -> Date = Date.init
    let dispatch: Dispatch

    init(dispatch: @escaping Dispatch) { self.dispatch = dispatch }

    /// `confirm` is asked once, before anything is sent, and only when a step needs approval.
    func run(_ routine: CommandRoutine, confirm: (CommandRoutine) -> Bool) async -> CommandRoutineReport {
        var report = CommandRoutineReport(
            routine: routine, vin: vin, outcome: .completed,
            steps: routine.steps.map { CommandRoutineStepReport(command: $0) })
        func ending(_ outcome: CommandRoutineReport.Outcome) -> CommandRoutineReport {
            report.outcome = outcome
            return report
        }

        if let blocked = firstBlockedStep(routine) { return ending(blocked) }
        if !routine.stepsNeedingConfirmation.isEmpty {
            guard confirm(routine) else { return ending(.declined) }
            // The alert can stay open while the car or the sign-in changes.
            if let blocked = firstBlockedStep(routine) { return ending(blocked) }
        }

        for (index, step) in routine.steps.enumerated() {
            if Task.isCancelled { return ending(.cancelled(stepIndex: index)) }
            if let reason = interruption() { return ending(.stopped(stepIndex: index, reason: reason)) }
            progress(index, false)
            let started = now()
            switch await dispatch(step) {
            case .sent:
                report.steps[index].result = .sent
                report.steps[index].receiptID = newestReceipt(started)
            case .uncertain(let reason):
                report.steps[index].result = .uncertain(reason: reason)
                return ending(.stopped(stepIndex: index, reason: reason))
            case .deferred(let reason), .refused(let reason):
                report.steps[index].result = .notSent(reason: reason)
                return ending(.stopped(stepIndex: index, reason: reason))
            }
            guard routine.waits(after: index) else { continue }
            progress(index, true)
            switch await waitForEffect(report.steps[index].receiptID) {
            case .confirmed: report.steps[index].result = .observed
            case .cancelled: return ending(.cancelled(stepIndex: index + 1))
            case .ended(let reason): return ending(.unconfirmed(stepIndex: index, reason: reason))
            }
        }
        return ending(.completed)
    }

    private func firstBlockedStep(_ routine: CommandRoutine) -> CommandRoutineReport.Outcome? {
        for (index, step) in routine.steps.enumerated() {
            if let reason = blockReason(step) { return .blocked(stepIndex: index, reason: reason) }
            if routine.waits(after: index), !canObserve(step) {
                return .blocked(stepIndex: index, reason: L10n.text(
                    "This car does not report the result of this step, so the routine cannot wait for it."))
            }
        }
        return nil
    }

    private enum Effect { case confirmed, cancelled, ended(String) }

    private func waitForEffect(_ id: UUID?) async -> Effect {
        for _ in 0..<Self.maximumPolls {
            if Task.isCancelled { return .cancelled }
            if let reason = interruption() { return .ended(reason) }
            switch id.flatMap(receiptStatus) {
            case .confirmed: return .confirmed
            case .timedOut: return .ended(L10n.text("The car did not confirm this step in time."))
            case .acknowledged:
                return .ended(L10n.text("This car does not report the result of this step, so the routine cannot wait for it."))
            case nil:
                return .ended(L10n.text("Another command or another car took over before this step was confirmed."))
            case .awaiting: await pause()
            }
        }
        return .ended(L10n.text("The car did not confirm this step in time."))
    }
}
