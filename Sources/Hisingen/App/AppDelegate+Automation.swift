import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension AppDelegate {
    var automationVehicleVINs: [String] {
        VehicleBrand.allCases.flatMap { fleetStore.knownVINs(for: $0) }
    }

    /// A rule without a car means the garage's only car, so that car's own pause applies to it.
    func automationIsPaused(_ targetVIN: String?, due: Date = Date(), now: Date = Date()) -> Bool {
        let vin = AutomationCommandPolicy.targetVIN(targetVIN, knownVINs: automationVehicleVINs) ?? targetVIN
        return preferences.automationPauses.skips(vin: vin, due: due, now: now)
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

    /// Sends a charging timer or charge limit the reader asked the planner to set and later restore.
    func writePlannerCarCommand(_ command: RemoteCommand, targetVIN: String) async -> RemoteCommandDispatchOutcome {
        let vin = targetVIN.normalizedVIN
        guard !vin.isEmpty, await vehicleSession.prepareVehicle(vin: vin) else {
            return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
        }
        return await commandCoordinator.perform(command, origin: .automation, expectedVIN: vin)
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

    /// A command from a schedule or trigger. A charge target or current needs the reader's
    /// permission and a value in range; the coordinator then reads it back as for any other command.
    func sendRuleCommand(_ command: RemoteCommand, to targetVIN: String?) async -> AutomationSendResult {
        guard AutomationCommandPolicy.allowsFromRule(command, chargeValues: preferences.automationAllowsChargeValues) else {
            return .failed(reason: RemoteCommandError.unsupported.localizedDescription)
        }
        return await sendAutomationCommand(command, to: targetVIN)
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
    func broadcastToFleet(_ command: RemoteCommand, approved: Set<String>? = nil) async -> FleetCommandReport {
        let previousVIN = preferences.vin
        let startedAt = Date()
        let report = await fleetBroadcaster.broadcast(command, approved: approved)
        if !report.results.isEmpty {
            preferences.fleetRuns = [report.run(startedAt: startedAt)] + preferences.fleetRuns
        }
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
    func runFleetBroadcast(_ command: RemoteCommand, approved: Set<String>? = nil) async {
        let report = await broadcastToFleet(command, approved: approved)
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
