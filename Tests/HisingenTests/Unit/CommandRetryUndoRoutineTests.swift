import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct CommandRetryUndoRoutineTests {

    private let automaticClimate = RemoteCommand.startClimate(
        temperatureCelsius: 0, frontLeftSeat: .unspecified, frontRightSeat: .unspecified,
        rearLeftSeat: .unspecified, rearRightSeat: .unspecified, steeringWheel: .unspecified)

    // MARK: - Undo mapping

    @Test func lockingAndUnlockingReverseEachOther() {
        #expect(RemoteCommand.lock.inverse(previousChargeTarget: nil) == .unlock)
        #expect(RemoteCommand.unlock.inverse(previousChargeTarget: nil) == .lock)
    }

    @Test func windowsAndTailgatePairReverseEachOther() {
        #expect(RemoteCommand.openWindows.inverse(previousChargeTarget: nil) == .closeWindows)
        #expect(RemoteCommand.closeWindows.inverse(previousChargeTarget: nil) == .openWindows)
        #expect(RemoteCommand.openTailgate.inverse(previousChargeTarget: nil) == .closeTailgate)
        #expect(RemoteCommand.closeTailgate.inverse(previousChargeTarget: nil) == .openTailgate)
    }

    @Test func climateAndPreCleaningPairsReverseEachOther() {
        #expect(RemoteCommand.startClimate(temperatureCelsius: 21, frontLeftSeat: .level2,
                                           frontRightSeat: .level2, rearLeftSeat: .off,
                                           rearRightSeat: .off, steeringWheel: .off)
            .inverse(previousChargeTarget: nil) == .stopClimate)
        #expect(RemoteCommand.startPreCleaning.inverse(previousChargeTarget: nil) == .stopPreCleaning)
        #expect(RemoteCommand.stopPreCleaning.inverse(previousChargeTarget: nil) == .startPreCleaning)
    }

    @Test func stoppingClimateRestartsItOnTheAutomaticSetpoint() {
        // The settings it was running at are not recorded, so undo does not guess at them.
        #expect(RemoteCommand.stopClimate.inverse(previousChargeTarget: nil) == automaticClimate)
    }

    @Test func chargeTargetUndoRestoresOnlyAKnownDifferentTarget() {
        #expect(RemoteCommand.setChargeTarget(80).inverse(previousChargeTarget: 60) == .setChargeTarget(60))
        #expect(RemoteCommand.setChargeTarget(80).inverse(previousChargeTarget: nil) == nil)
        #expect(RemoteCommand.setChargeTarget(80).inverse(previousChargeTarget: 80) == nil)
    }

    @Test func commandsWithoutASafeReversalNeverOfferUndo() {
        let irreversible: [RemoteCommand] = [
            .honkHorn, .honkAndFlash, .flashLights, .lockReducedGuard, .unlockTrunk,
            .startEngine(runtimeMinutes: 15), .stopEngine,
            .scheduleOTA(delayMinutes: 5), .installOTANow, .cancelOTA,
            .deleteClimateTimer(id: "timer"), .deleteChargeLocation(id: "location"),
            .setAmpLimit(16), .startChargingOverride, .stopChargingOverride,
        ]
        for command in irreversible {
            #expect(command.inverse(previousChargeTarget: 60) == nil, "\(command.identifier) has no undo")
        }
    }

    // MARK: - Retry eligibility

    @Test func onlyTheProvidersOwnAnswerPermitsRetry() {
        #expect(RemoteCommandFollowUp.permitsRetry(after: RemoteCommandError.busy))
        #expect(RemoteCommandFollowUp.permitsRetry(after: RemoteCommandError.authorizationRequired))
        #expect(RemoteCommandFollowUp.permitsRetry(after: RemoteCommandError.rejected("The vehicle is offline.")))
        // A dropped connection or timeout can land after the vehicle already acted.
        #expect(!RemoteCommandFollowUp.permitsRetry(after: URLError(.timedOut)))
        #expect(!RemoteCommandFollowUp.permitsRetry(after: URLError(.networkConnectionLost)))
        #expect(!RemoteCommandFollowUp.permitsRetry(after: CancellationError()))
    }

    @Test func aFeedbackCarriesItsFollowUpForTheBanner() {
        let retry = RemoteCommandFollowUp(kind: .retry, command: .lock, targetVIN: "YV1TEST")
        let feedback = RemoteCommandFeedback(title: "Command failed", message: "failed", success: false,
                                             followUp: retry)
        #expect(feedback.followUp == retry)
        #expect(RemoteCommandFeedback(title: "t", message: "m", success: true).followUp == nil)
    }

    // MARK: - Routine model

    @Test func onlyStepsAboveRoutineRiskAskForStartConfirmation() {
        let leaveWork = CommandRoutine(name: "Leave work", steps: [
            automaticClimate, .setChargeTarget(80), .lock,
        ])
        #expect(leaveWork.stepsNeedingConfirmation.isEmpty)

        let morning = CommandRoutine(name: "Morning", steps: [
            .unlock, .startClimate(temperatureCelsius: 21, frontLeftSeat: .off, frontRightSeat: .off,
                                   rearLeftSeat: .off, rearRightSeat: .off, steeringWheel: .off),
            .startEngine(runtimeMinutes: 10),
        ])
        #expect(morning.stepsNeedingConfirmation == [.unlock, .startEngine(runtimeMinutes: 10)])
    }

    @Test func routinesRoundTripThroughPreferences() {
        let scoped = ScopedPreferences(label: "routines")
        let routine = CommandRoutine(name: "Leave work", steps: [automaticClimate, .setChargeTarget(80), .lock])
        #expect(scoped.store.commandRoutines.isEmpty)
        scoped.store.commandRoutines = [routine]
        #expect(scoped.store.commandRoutines == [routine])
    }

    // MARK: - Routine executor

    @MainActor
    private final class DispatchRecorder {
        private var outcomes: [RemoteCommandDispatchOutcome]
        private(set) var calls: [RemoteCommand] = []

        init(outcomes: [RemoteCommandDispatchOutcome] = []) {
            self.outcomes = outcomes
        }

        func dispatch(_ command: RemoteCommand) -> RemoteCommandDispatchOutcome {
            calls.append(command)
            return outcomes.isEmpty ? .sent(.completed) : outcomes.removeFirst()
        }
    }

    private let leaveWork = CommandRoutine(name: "Leave work", steps: [
        RemoteCommand.startClimate(temperatureCelsius: 0, frontLeftSeat: .unspecified,
                                   frontRightSeat: .unspecified, rearLeftSeat: .unspecified,
                                   rearRightSeat: .unspecified, steeringWheel: .unspecified),
        .setChargeTarget(80),
        .lock,
    ])

    @Test func aCompletedRoutineSendsEveryStepInOrder() async {
        let recorder = DispatchRecorder()
        let executor = CommandRoutineExecutor { recorder.dispatch($0) }

        let report = await executor.run(leaveWork, confirm: { _ in
            Issue.record("A routine of routine-risk steps must not ask for confirmation")
            return false
        })

        #expect(report.outcome == .completed)
        #expect(report.sentSteps == leaveWork.steps)
        #expect(report.totalSteps == 3)
        #expect(recorder.calls == leaveWork.steps)
    }

    @Test func aFailedStepStopsTheRunAndKeepsThePartialResult() async {
        let recorder = DispatchRecorder(outcomes: [
            .sent(.accepted),
            .refused(reason: "The vehicle is offline."),
            .sent(.accepted),
        ])
        let executor = CommandRoutineExecutor { recorder.dispatch($0) }

        let report = await executor.run(leaveWork, confirm: { _ in true })

        #expect(report.outcome == .stopped(stepIndex: 1, reason: "The vehicle is offline."))
        #expect(report.sentSteps == [leaveWork.steps[0]])
        // The step after the failure was never attempted.
        #expect(recorder.calls == [leaveWork.steps[0], leaveWork.steps[1]])
    }

    @Test func aDeferredStepStopsTheRunToo() async {
        let recorder = DispatchRecorder(outcomes: [.deferred(reason: "Vehicle data is still loading.")])
        let executor = CommandRoutineExecutor { recorder.dispatch($0) }

        let report = await executor.run(leaveWork, confirm: { _ in true })

        #expect(report.outcome == .stopped(stepIndex: 0, reason: "Vehicle data is still loading."))
        #expect(report.sentSteps.isEmpty)
        #expect(recorder.calls.count == 1)
    }

    @Test func aGateRefusalStopsBeforeAnyStepIsSent() async {
        let refusal = "Another remote command is still running."
        let recorder = DispatchRecorder(outcomes: [.refused(reason: refusal)])
        let executor = CommandRoutineExecutor { recorder.dispatch($0) }

        let report = await executor.run(leaveWork, confirm: { _ in true })

        #expect(report.outcome == .stopped(stepIndex: 0, reason: refusal))
        #expect(report.sentSteps.isEmpty)
        #expect(recorder.calls == [leaveWork.steps[0]])
    }

    @Test func aDeclinedConfirmationSendsNothing() async {
        let unlockRoutine = CommandRoutine(name: "Morning", steps: [.unlock, .lock])
        let recorder = DispatchRecorder()
        let executor = CommandRoutineExecutor { recorder.dispatch($0) }
        var asked: [String] = []

        let report = await executor.run(unlockRoutine, confirm: { routine in
            asked.append(routine.name)
            return false
        })

        #expect(report.outcome == .declined)
        #expect(asked == ["Morning"])
        #expect(recorder.calls.isEmpty)
        #expect(report.sentSteps.isEmpty)
    }

    // MARK: - Whole-routine check, waits and step results

    @Test func aKnownBlockedLastStepSendsNothing() async {
        let recorder = DispatchRecorder()
        var executor = CommandRoutineExecutor { recorder.dispatch($0) }
        executor.blockReason = { $0 == .lock ? "Not supported" : nil }
        let report = await executor.run(leaveWork, confirm: { _ in true })
        #expect(report.outcome == .blocked(stepIndex: 2, reason: "Not supported"))
        #expect(recorder.calls.isEmpty)
        #expect(report.steps.allSatisfy { $0.result == .skipped })
    }

    @Test func aStepBlockedWhileTheAlertWasOpenSendsNothing() async {
        let recorder = DispatchRecorder()
        var blocked = false
        var executor = CommandRoutineExecutor { recorder.dispatch($0) }
        executor.blockReason = { $0 == .lock && blocked ? "Signed out" : nil }
        let report = await executor.run(CommandRoutine(name: "Air", steps: [.unlock, .lock]), confirm: { _ in
            blocked = true
            return true
        })
        #expect(report.outcome == .blocked(stepIndex: 1, reason: "Signed out"))
        #expect(recorder.calls.isEmpty)
    }

    private let lockThenTarget = CommandRoutine(name: "Night", steps: [.lock, .setChargeTarget(80)], confirmedSteps: [0])

    private func waiting(_ recorder: DispatchRecorder, _ statuses: [CommandConfirmationStatus?]) -> CommandRoutineExecutor {
        var remaining = statuses
        var executor = CommandRoutineExecutor { recorder.dispatch($0) }
        let receipt = UUID()
        executor.newestReceipt = { _ in receipt }
        executor.receiptStatus = { id in
            #expect(id == receipt)
            #expect(recorder.calls.count == 1, "the next step must not be sent during the wait")
            return remaining.count > 1 ? remaining.removeFirst() : remaining[0]
        }
        executor.pause = {}
        return executor
    }

    @Test func aWaitHoldsTheNextStepUntilTheCarConfirms() async {
        let recorder = DispatchRecorder()
        let report = await waiting(recorder, [.awaiting, .awaiting, .confirmed(at: Date())])
            .run(lockThenTarget, confirm: { _ in true })
        #expect(report.outcome == .completed)
        #expect(report.steps.map(\.result) == [.observed, .sent])
        #expect(recorder.calls == lockThenTarget.steps)
    }

    @Test(arguments: [CommandConfirmationStatus.timedOut(at: Date()), .awaiting, .acknowledged(at: Date()), nil])
    func aWaitThatIsNeverProvenStopsTheRun(status: CommandConfirmationStatus?) async {
        let recorder = DispatchRecorder()
        let report = await waiting(recorder, [status]).run(lockThenTarget, confirm: { _ in true })
        guard case .unconfirmed(stepIndex: 0, _) = report.outcome else { Issue.record("\(report.outcome)"); return }
        #expect(report.steps.map(\.result) == [.sent, .skipped])
        #expect(recorder.calls == [.lock])
    }

    @Test func anAccountSwitchDuringAWaitStopsTheRun() async {
        let recorder = DispatchRecorder()
        var executor = waiting(recorder, [.awaiting])
        executor.interruption = { recorder.calls.isEmpty ? nil : "Account changed" }
        let report = await executor.run(lockThenTarget, confirm: { _ in true })
        #expect(report.outcome == .unconfirmed(stepIndex: 0, reason: "Account changed"))
        #expect(recorder.calls == [.lock])
    }

    @Test func stoppingDuringAWaitSendsNothingMore() async {
        let recorder = DispatchRecorder()
        var executor = waiting(recorder, [.awaiting])
        executor.pause = { withUnsafeCurrentTask { $0?.cancel() } }
        let report = await Task { [executor, lockThenTarget] in
            await executor.run(lockThenTarget, confirm: { _ in true })
        }.value
        #expect(report.outcome == .cancelled(stepIndex: 1))
        #expect(recorder.calls == [.lock])
    }

    @Test func aWaitOnAnEffectTheCarNeverReportsIsRejected() async {
        let routine = CommandRoutine(name: "Warm", steps: [.stopClimate, .lock], confirmedSteps: [0])
        #expect(!RemoteCommand.stopClimate.isObservable(on: .volvo))
        #expect(RemoteCommand.stopClimate.isObservable(on: .polestar))
        let recorder = DispatchRecorder()
        var executor = CommandRoutineExecutor { recorder.dispatch($0) }
        executor.canObserve = { $0.isObservable(on: .volvo) }
        let report = await executor.run(routine, confirm: { _ in true })
        guard case .blocked(stepIndex: 0, _) = report.outcome else { Issue.record("\(report.outcome)"); return }
        #expect(recorder.calls.isEmpty)
    }

    @Test func onlyStepsThatNeverReachedTheCarCanRunAgain() async {
        let recorder = DispatchRecorder(outcomes: [.sent(.accepted), .uncertain(reason: "Timed out")])
        let executor = CommandRoutineExecutor { recorder.dispatch($0) }
        let report = await executor.run(leaveWork, confirm: { _ in true })
        #expect(report.steps.map(\.result) == [.sent, .uncertain(reason: "Timed out"), .skipped])
        #expect(report.steps.map(\.result.canRunAgain) == [false, false, true])
        #expect(report.mayHaveActed)
        #expect(report.routine.keeping([2]).steps == [.lock])
    }

    @Test func waitsFollowTheirStepsAndOldRoutinesStillLoad() throws {
        let routine = CommandRoutine(name: "A", steps: [.lock, .closeWindows, .stopClimate], confirmedSteps: [1, 2])
        #expect(routine.keeping([1, 2]).confirmedSteps == [0, 1])
        #expect(!routine.waits(after: 2))
        let data = try JSONEncoder().encode(routine)
        #expect(try JSONDecoder().decode(CommandRoutine.self, from: data) == routine)
        var object = try #require(JSONSerialization.jsonObject(with: data) as? [String: Any])
        object["confirmedSteps"] = nil
        let old = try JSONDecoder().decode(CommandRoutine.self, from: JSONSerialization.data(withJSONObject: object))
        #expect(old.confirmedSteps.isEmpty)
        #expect(old.steps == routine.steps)
    }

    @Test func oneRunAtATimeAndLateConfirmationsReachTheReport() async {
        let runner = CommandRoutineRunner()
        let recorder = DispatchRecorder()
        var confirmed = false
        var executor = CommandRoutineExecutor { recorder.dispatch($0) }
        let receipt = UUID()
        executor.newestReceipt = { _ in receipt }
        executor.receiptStatus = { _ in confirmed ? .confirmed(at: Date()) : .awaiting }
        executor.pause = { confirmed = true }
        let routine = CommandRoutine(name: "Lock", steps: [.lock])
        async let first = runner.run(routine, with: executor, confirm: { _ in true })
        async let second = runner.run(routine, with: executor, confirm: { _ in true })
        let reports = await [first, second]
        #expect(reports.compactMap { $0 }.count == 1)
        for _ in 0..<200 where runner.lastReport?.steps.first?.result != .observed { await Task.yield() }
        #expect(runner.lastReport?.steps.first?.result == .observed)
        #expect(recorder.calls == [.lock])
    }
}
