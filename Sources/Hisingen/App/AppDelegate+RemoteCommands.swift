import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension AppDelegate {
    func performRemoteCommand(_ command: RemoteCommand) {
        // Interactive surfaces stay fire-and-forget: the banner/notification presentation
        // happens inside the coordinator; nothing here needs the outcome.
        Task { _ = await commandCoordinator.perform(command) }
    }

    /// The `URLCommandRouterContext` entry point: only a `hisingen://` URL reaches it, so the
    /// command is a deep link and always asks the person to confirm. A notification action is
    /// the person's own click and calls `performNotificationCommand` instead.
    func performRemoteCommand(_ command: RemoteCommand, targetVIN: String?) {
        Task { _ = await perform(command, targetVIN: targetVIN, origin: .deepLink) }
    }

    func performNotificationCommand(_ command: RemoteCommand, targetVIN: String) {
        Task { _ = await perform(command, targetVIN: targetVIN, origin: .userInitiated) }
    }
}

// MARK: - RemoteCommandDispatching

extension AppDelegate {
    // `selectVehicle(vin:)` is declared on the class above; the dispatch protocol shares it
    // so entry points select then send through one seam.
    func perform(_ command: RemoteCommand, origin: RemoteCommandOrigin) async -> RemoteCommandDispatchOutcome {
        await commandCoordinator.perform(command, origin: origin)
    }

    func perform(
        _ command: RemoteCommand,
        targetVIN: String?,
        origin: RemoteCommandOrigin
    ) async -> RemoteCommandDispatchOutcome {
        if let targetVIN, !targetVIN.isEmpty {
            guard await vehicleSession.prepareVehicle(vin: targetVIN) else {
                return .deferred(reason: L10n.text("The target vehicle could not be loaded."))
            }
        }
        return await commandCoordinator.perform(command, origin: origin, expectedVIN: targetVIN)
    }
}

// MARK: - CommandExecutionContext

extension AppDelegate: CommandExecutionContext {
    var vehicleState: VehicleState? { vehicleSession.latest }
    var sessionIsValid: Bool { vehicleSession.sessionValid }

    func currentCommandExecutor() -> any RemoteCommandExecuting { vehicleSession.currentProvider() }
    func commandInProgressDidChange() {
        render()
    }
    func presentResult(
        title: String,
        message: String,
        success: Bool,
        target: RemoteCommandTarget?,
        command: RemoteCommand,
        remedy: RemoteCommandRemedy?,
        followUp: RemoteCommandFollowUp?
    ) {
        let subtitle = target?.displayName ?? vehicleSession.latest.map { state -> String in
            let nick = preferences.vehicleNickname(for: state.identity.vin)
            return nick.isEmpty ? state.model.brand.displayName : nick
        }
        // The panel's own notice first, which needs no notification permission, then the system
        // notification for when the panel is closed.
        showCommandResult(RemoteCommandFeedback(
            title: title, message: message, success: success, remedy: remedy, followUp: followUp,
            commandIdentifier: command.identifier, targetVIN: target?.vin ?? vehicleSession.latest?.identity.vin))
        resultPresenter.present(title: title, message: message, success: success, subtitle: subtitle)
    }
    /// The notice in the panel closes by itself, so VoiceOver is told once here. With no panel open
    /// the system notification is what gets read.
    func showCommandResult(_ feedback: RemoteCommandFeedback) {
        lastRemoteCommandFeedback = feedback
        render()
        if statusController.isPanelOnScreen { AccessibilityNotification.Announcement(feedback.spoken).post() }
    }
    func beginCommandConfirmation(
        _ receipt: CommandReceipt,
        optimisticState: VehicleState?
    ) {
        // The refresh module's receipt ledger decides where the receipt is filed: the selected
        // vehicle's live collection, or the Remote Command target's VIN when that target is not
        // the visible vehicle. The shell holds no part of that rule.
        vehicleSession.beginCommandConfirmation(receipt, optimisticState: optimisticState)
    }
    func requestExpeditedRefresh() {
        vehicleSession.refreshNow()
    }
}
