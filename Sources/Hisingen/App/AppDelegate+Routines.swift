import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension AppDelegate {
    /// Runs a routine the reader started. Returns nil when another routine is running.
    @discardableResult
    func runRoutine(_ routine: CommandRoutine, targetVIN: String,
                    confirm: @escaping (CommandRoutine) -> Bool) async -> CommandRoutineReport? {
        // A car that fails to load shows up as the first step's reason in the check that follows.
        _ = await vehicleSession.prepareVehicle(vin: targetVIN)
        let executor = routineExecutor(vin: targetVIN, resolving: { $0 }) { [weak self] command in
            guard let self else { return .deferred(reason: L10n.text("Hisingen is no longer running.")) }
            return await self.perform(command, targetVIN: targetVIN, origin: .userInitiated)
        }
        let report = await CommandRoutineRunner.shared.run(routine, with: executor, confirm: confirm)
        if case .blocked = report?.outcome { requestExpeditedRefresh() }
        return report
    }

    /// Runs a saved routine with nobody at the Mac. A routine with a step that needs approval is
    /// refused whole, before anything is sent. The first step that does not send ends the run, and
    /// once a step has been sent the run is never reported as safe to repeat.
    func runAutomationRoutine(_ id: UUID, to targetVIN: String?) async -> AutomationSendResult {
        guard let routine = preferences.commandRoutines.first(where: { $0.id == id }), !routine.steps.isEmpty else {
            return .failed(reason: L10n.text("The routine no longer exists."))
        }
        guard routine.runsUnattended else {
            return .failed(reason: L10n.text("This routine has a step that needs your approval, so it cannot run by itself."))
        }
        guard preferences.automationAllowsChargeValues || !routine.changesChargeValues else {
            return .failed(reason: L10n.text("This routine changes charging values. Turn on Allow Rules to Change Charging Values first."))
        }
        guard let vin = AutomationCommandPolicy.targetVIN(targetVIN, knownVINs: automationVehicleVINs),
              await vehicleSession.prepareVehicle(vin: vin) else {
            return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
        }
        let saved = AutomationCommandPolicy.SavedClimate(preferences: preferences)
        var lastResult = AutomationSendResult.sent
        let executor = routineExecutor(
            vin: vin, resolving: { AutomationCommandPolicy.resolved($0, saved: saved) }
        ) { [weak self] command in
            guard let self else { return .deferred(reason: L10n.text("Hisingen is no longer running.")) }
            lastResult = await self.sendAutomationCommand(command, to: vin)
            switch lastResult {
            case .sent: return .sent(.accepted)
            case .uncertain(let reason): return .uncertain(reason: reason)
            case .failed(let reason): return .refused(reason: reason)
            case .deferred(let reason), .alreadyQueued(let reason), .coolingDown(let reason, _):
                return .deferred(reason: reason)
            }
        }
        guard let report = await CommandRoutineRunner.shared.run(routine, with: executor, confirm: { _ in false }) else {
            return .deferred(reason: L10n.text("Another routine is still running."))
        }
        switch report.outcome {
        case .completed: return .sent
        case .stopped where !report.mayHaveActed && !lastResult.didSend: return lastResult
        case .blocked(_, let reason), .stopped(_, let reason), .unconfirmed(_, let reason):
            return .failed(reason: reason)
        case .cancelled, .declined: return .failed(reason: L10n.text("The routine was stopped."))
        }
    }

    private func routineExecutor(vin: String, resolving: @escaping (RemoteCommand) -> RemoteCommand,
                                 dispatch: @escaping CommandRoutineExecutor.Dispatch) -> CommandRoutineExecutor {
        let connection = vehicleSession.connectionID
        let brand = vehicleSession.currentProvider().brand
        var executor = CommandRoutineExecutor(dispatch: dispatch)
        executor.vin = vin
        executor.blockReason = { [weak self] in
            self?.commandCoordinator.refusalReason(for: resolving($0), expectedVIN: vin)
        }
        executor.canObserve = { $0.isObservable(on: brand) }
        executor.interruption = { [weak self] in
            guard let session = self?.vehicleSession, session.connectionID == connection, session.sessionValid else {
                return L10n.text("The account or connection changed while the routine was running.")
            }
            return nil
        }
        executor.newestReceipt = { [weak self] in self?.vehicleSession.newestCommandReceiptID(issuedSince: $0) }
        executor.receiptStatus = { [weak self] in self?.vehicleSession.commandReceiptStatus(id: $0) }
        return executor
    }
}
