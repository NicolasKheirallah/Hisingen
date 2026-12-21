import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension AppDelegate {
    var automationVehicleVINs: [String] {
        VehicleBrand.allCases.flatMap { fleetStore.knownVINs(for: $0) }
    }

    func startCalendarClimate(targetVIN: String?) async -> RemoteCommandDispatchOutcome {
        // Don't attempt (and don't spend a "Command not sent" banner) when the user has
        // turned the remote-climate feature off. Capability/session gating still happens
        // inside `CommandCoordinator`.
        guard preferences.features.contains(.remoteClimate) else {
            return .refused(reason: RemoteCommandError.disabled.localizedDescription)
        }
        guard let vin = AutomationCommandPolicy.targetVIN(targetVIN, knownVINs: automationVehicleVINs),
              await vehicleSession.prepareVehicle(vin: vin) else {
            return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
        }
        return await commandCoordinator.perform(
            AutomationCommandPolicy.SavedClimate(preferences: preferences).startCommand,
            origin: .automation,
            expectedVIN: vin)
    }

    /// The planner's unattended start-charging path. Guarded on the remote-charging
    /// feature so turning that off also disarms auto-start; `.automation` origin means
    /// the coordinator runs the routine-risk `startChargingOverride` silently (no sheet,
    /// no biometrics) – auto-start is its own explicit consent in the planner settings.
    func startPlannerCharging(targetVIN: String) async -> RemoteCommandDispatchOutcome {
        guard preferences.features.contains(.remoteCharging) else {
            return .refused(reason: RemoteCommandError.disabled.localizedDescription)
        }
        let vin = targetVIN.normalizedVIN
        guard !vin.isEmpty, await vehicleSession.prepareVehicle(vin: vin) else {
            return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
        }
        return await commandCoordinator.perform(
            .startChargingOverride,
            origin: .automation,
            expectedVIN: vin)
    }

    /// The planner's unattended stop at the end of the window it started. Same consent and same
    /// `.automation` origin as the start: ending the override is what makes the cheap window a
    /// window rather than a permanent charge-now.
    func stopPlannerCharging(targetVIN: String) async -> RemoteCommandDispatchOutcome {
        guard preferences.features.contains(.remoteCharging) else {
            return .refused(reason: RemoteCommandError.disabled.localizedDescription)
        }
        let vin = targetVIN.normalizedVIN
        guard !vin.isEmpty, await vehicleSession.prepareVehicle(vin: vin) else {
            return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
        }
        return await commandCoordinator.perform(
            .stopChargingOverride,
            origin: .automation,
            expectedVIN: vin)
    }
}

// MARK: - Scheduled actions, triggers and the fleet broadcast

extension AppDelegate {
    /// The one unattended send path: queue, cooldown, then the coordinator's own gating,
    /// authorization and provider execution.
    ///
    /// A legacy schedule can use the garage's only vehicle. A trigger passes the VIN that moved.
    func sendAutomationCommand(_ template: RemoteCommand, to targetVIN: String?) async -> AutomationSendResult {
        let command = AutomationCommandPolicy.resolved(
            template, saved: AutomationCommandPolicy.SavedClimate(preferences: preferences))
        // The schedule and trigger editors only offer routine actions, but the check belongs on
        // the path itself: a decoded schedule or a Shortcut could still carry anything.
        guard AutomationCommandPolicy.allows(command) else {
            return .failed(reason: RemoteCommandError.unsupported.localizedDescription)
        }
        guard let vin = AutomationCommandPolicy.targetVIN(targetVIN, knownVINs: automationVehicleVINs),
              await vehicleSession.prepareVehicle(vin: vin) else {
            return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
        }
        return await automationDispatcher.send(command, to: vin)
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
        for (index, step) in routine.steps.enumerated() {
            let result = await sendAutomationCommand(step, to: targetVIN)
            guard !result.didSend else { continue }
            let reason = result.reason ?? ""
            if index > 0 { return .failed(reason: reason) }
            return result
        }
        return .sent
    }

    /// The price the reader pays now, with its currency, from the source the planner uses.
    func currentReaderPrice(at date: Date = Date()) async -> ConditionTriggerController.Price? {
        let resolved = await PlannerPriceProvider.shared.resolve(zone: preferences.electricityPriceZone)
        return resolved.readerPrice(policy: preferences.electricityRatePolicy, at: date)
            .map { .init(perKwh: $0, currency: resolved.readerCurrency) }
    }

    /// Sends one command to every vehicle the connected account has, then puts the reader back
    /// on the car they were looking at.
    ///
    /// The coordinator can only reach the vehicle it has loaded, so a broadcast necessarily
    /// selects each car in turn; leaving the selection on the last one would quietly change what
    /// every other surface is showing.
    func broadcastToFleet(_ command: RemoteCommand) async -> FleetCommandReport {
        let previousVIN = preferences.vin
        let report = await fleetBroadcaster.broadcast(command)
        if !previousVIN.isEmpty, previousVIN.normalizedVIN != preferences.vin.normalizedVIN {
            vehicleSession.selectVehicle(vin: previousVIN)
        }
        return report
    }

    /// Every vehicle the connected account knows about, named the way the rest of the app names
    /// it. Detached vehicles are already excluded by `FleetStore`.
    func configuredFleetVehicles() -> [FleetCommandVehicle] {
        let brand = preferences.activeBrand
        return fleetStore.knownVINs(for: brand).compactMap { vin in
            let key = vin.normalizedVIN
            guard !key.isEmpty else { return nil }
            let state = fleetStore.snapshot(for: key)
            return FleetCommandVehicle(
                vin: key,
                displayName: preferences.formattedVehicleTitle(
                    vin: key,
                    modelName: state?.identity.modelName,
                    modelYear: state?.identity.modelYear,
                    registrationNo: state?.identity.registrationNo,
                    fallbackBrand: brand))
        }
    }

    /// The Automations card's broadcast button: send, then say what happened. A partial result is
    /// shown as a failure on purpose – the reader asked for every car and one of them did not
    /// answer, so "sent" alone would be a lie.
    func runFleetBroadcast(_ command: RemoteCommand) async {
        let report = await broadcastToFleet(command)
        let message = report.summary()
        let succeeded = report.vehiclesConsidered > 0 && report.failed.isEmpty
        let title: String = report.vehiclesConsidered == 0
            ? L10n.text("Command not sent")
            : (succeeded ? L10n.text("Command sent") : L10n.text("Command failed"))
        lastRemoteCommandFeedback = RemoteCommandFeedback(
            title: title, message: message, success: succeeded, remedy: nil, followUp: nil,
            commandIdentifier: command.identifier,
            targetVIN: vehicleSession.latest?.identity.vin)
        render()
        resultPresenter.present(title: title, message: message, success: succeeded, subtitle: nil)
    }
}
