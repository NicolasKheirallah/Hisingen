import Foundation
import OSLog
import UserNotifications
@testable import HisingenDomain
@testable import HisingenSupport

/// Who asked for a command. `.userInitiated` goes through the normal interactive
/// authorization (confirmation sheet / device-owner prompt). `.automation` is a
/// pre-authorized background trigger (e.g. calendar preconditioning) with nobody at the
/// Mac to answer a prompt – it runs routine commands silently and refuses anything riskier.
/// `.deepLink` is a `hisingen://` URL opened by another app or a web page. Nothing shows that
/// the person at the Mac asked for it, so it always gets the confirmation sheet, even for a
/// routine command.
/// `.widget` is a desktop-widget or Control Center control. A control surface the person may have
/// tapped by accident or left on a shared screen sends nothing without the confirmation sheet,
/// matching what the README promises.
/// `.commandLine` is `hisingen cli send` in a terminal. The person typed it, so the risk table
/// decides what needs confirming exactly as it does for a click in the app; the confirmation
/// itself is the `--confirm` flag, which the authorizer the terminal installs reads.
enum RemoteCommandOrigin: Sendable {
    case userInitiated
    case automation
    case deepLink
    case widget
    case commandLine
}

/// The vehicle and provider a command was approved for. This value stays fixed while
/// authorization and provider execution suspend, even if the visible selection changes.
struct RemoteCommandTarget: Equatable, Sendable {
    let vin: String
    let brand: VehicleBrand
    let displayName: String
}

/// Context the coordinator needs from the app shell. Kept narrow on purpose: everything else
/// (gating, authorization, execution, audit, optimistic patching, follow-up refresh) lives
/// here so command behaviour has exactly one home.
@MainActor
protocol CommandExecutionContext: AnyObject {
    /// Latest known snapshot; commands require it for gating and optimistic patching.
    var vehicleState: VehicleState? { get }
    /// Whether the active brand's session currently allows commands.
    var sessionIsValid: Bool { get }

    func currentCommandExecutor() -> any RemoteCommandExecuting
    /// Called when command-busyness changes so the shell can re-render controls.
    func commandInProgressDidChange()
    /// Presents a command outcome to the user.
    /// `remedy` carries the action that fixes a refusal, so the banner can offer it instead of
    /// naming a control the reader has to go looking for. `followUp` carries a retry or undo the
    /// banner may offer for the command just sent.
    func presentResult(
        title: String,
        message: String,
        success: Bool,
        target: RemoteCommandTarget?,
        command: RemoteCommand,
        remedy: RemoteCommandRemedy?,
        followUp: RemoteCommandFollowUp?
    )
    /// Atomically hands the optimistic display state and accepted command to the refresh
    /// module, which exclusively owns the receipt's confirmation lifecycle.
    func beginCommandConfirmation(
        _ receipt: CommandReceipt,
        optimisticState: VehicleState?
    )
    /// Requests an immediate vehicle state refresh, e.g. when a command was blocked due to stale telemetry.
    func requestExpeditedRefresh()
}

extension CommandExecutionContext {
    func requestExpeditedRefresh() {}
}

/// What a dispatch returned. The human presentation always flows through
/// `presentResult` regardless; the value exists so programmatic entry points
/// (Shortcuts intents) can surface the same answer the banner showed without
/// polling the command audit table.
enum RemoteCommandDispatchOutcome: Sendable {
    case sent(RemoteCommandOutcome)
    /// The command definitely did not reach the provider and may be retried safely.
    case deferred(reason: String)
    /// The send failed in a way that does not prove the car never got it, such as a dropped
    /// connection.
    case uncertain(reason: String)
    /// Not sent: busy, missing context, gate refusal, declined authorization, or a
    /// provider failure. `reason` is the same copy `presentResult` showed.
    case refused(reason: String)
}

/// The seam every Remote Command entry point crosses once the app shell is wired:
/// vehicle selection plus the awaited dispatch. Entrypoints (Controls tab, deep links,
/// Shortcuts intents) hold this, never the shell itself.
@MainActor
protocol RemoteCommandDispatching: AnyObject, Sendable {
    func selectVehicle(vin: String)
    func perform(_ command: RemoteCommand, origin: RemoteCommandOrigin) async -> RemoteCommandDispatchOutcome
    func perform(_ command: RemoteCommand, targetVIN: String?, origin: RemoteCommandOrigin) async -> RemoteCommandDispatchOutcome
    /// Runs a saved routine for a person at the Mac. Nil when it could not start here.
    @discardableResult
    func runRoutine(_ routine: CommandRoutine, targetVIN: String,
                    confirm: @escaping (CommandRoutine) -> Bool) async -> CommandRoutineReport?
}

extension RemoteCommandDispatching {
    /// Only the app shell runs routines; the terminal sends single commands.
    @discardableResult
    func runRoutine(_ routine: CommandRoutine, targetVIN: String,
                    confirm: @escaping (CommandRoutine) -> Bool) async -> CommandRoutineReport? { nil }
}

/// Owns the full remote-command pipeline: capability gating, biometric authorization,
/// provider execution, audit logging, display-only optimistic state patching, user-visible
/// outcomes, and handoff to state-driven command confirmation.
///
/// Extracted from `AppDelegate`, which had become the de-facto command service while also
/// being the lifecycle owner, URL router, and garage scanner.
@MainActor
final class CommandCoordinator {
    private let logger = AppLog.logger("commands")
    private let preferences: PreferencesStore
    private let database: VehicleDatabase
    private let authorizer: any RemoteActionAuthorizing
    private let now: () -> Date
    private weak var context: (any CommandExecutionContext)?

    private(set) var isInProgress = false
    /// Interactive authorization can suspend while a biometric sheet is open. Reserve the
    /// dispatch lane before that suspension so notification actions cannot race the approval.
    private var isAuthorizing = false
    /// `RemoteCommand.identifier` of the command currently executing, so the Controls tab can
    /// show a "Sending…" state on the specific control that was tapped rather than dimming the
    /// whole page. `nil` whenever `isInProgress` is false.
    private(set) var inProgressCommandIdentifier: String?
    /// The reversal the last success banner offered. When that exact command comes back it is the
    /// undo itself, and offering an undo of the undo would let the banner toggle the car forever.
    private var lastOfferedUndo: RemoteCommandFollowUp?

    init(context: any CommandExecutionContext,
         preferences: PreferencesStore,
         database: VehicleDatabase,
         authorizer: any RemoteActionAuthorizing,
         now: @escaping () -> Date = Date.init) {
        self.context = context
        self.preferences = preferences
        self.database = database
        self.authorizer = authorizer
        self.now = now
    }

    /// Dispatches one Remote Command end to end: gating, authorization, provider execution,
    /// audit, optimistic patching, user-visible outcome, and confirmation handoff.
    /// The full human presentation still flows through `presentResult`; the return value is
    /// for programmatic callers that await the answer.
    ///
    /// `expectedVIN` is the vehicle the caller meant, when it named one (a deep link or Shortcut
    /// with a VIN). The command is held back if the loaded vehicle is a different one, so a
    /// selection change between "prepare that vehicle" and "send" cannot redirect it.
    @discardableResult
    func perform(
        _ command: RemoteCommand,
        origin: RemoteCommandOrigin = .userInitiated,
        expectedVIN: String? = nil
    ) async -> RemoteCommandDispatchOutcome {
        guard let context else { return .refused(reason: RemoteCommandError.missingContext.localizedDescription) }
        if preferences.isDemoMode {
            let message = L10n.text("Demo mode: commands are not sent to a vehicle.")
            context.presentResult(
                title: L10n.text("Command not sent"), message: message, success: false,
                target: nil, command: command, remedy: nil, followUp: nil)
            return .deferred(reason: message)
        }
        guard !isInProgress && !isAuthorizing else {
            context.presentResult(
                title: L10n.text("Command not sent"),
                message: RemoteCommandError.busy.localizedDescription, success: false, target: nil, command: command, remedy: nil,
                followUp: nil)
            return .deferred(reason: RemoteCommandError.busy.localizedDescription)
        }
        guard context.sessionIsValid, let state = context.vehicleState,
              (preferences.vin.isEmpty || state.identity.vin.caseInsensitiveCompare(preferences.vin) == .orderedSame) else {
            // Distinguish "still loading" (session fine, first telemetry fetch not back yet
            // right after launch) from "you need to refresh" – the command is hard-gated on a
            // snapshot for capability checks and the optimistic patch.
            let stillLoading = context.sessionIsValid && context.vehicleState == nil
            let message = stillLoading
                ? L10n.text("Vehicle data is still loading. Try again in a moment.")
                : RemoteCommandError.missingContext.localizedDescription
            context.presentResult(
                title: L10n.text("Command not sent"),
                message: message,
                success: false,
                target: nil,
                command: command,
                remedy: nil,
                followUp: nil)
            return stillLoading ? .deferred(reason: message) : .refused(reason: message)
        }
        if let expectedVIN = expectedVIN?.normalizedVIN, !expectedVIN.isEmpty,
           state.identity.vin.normalizedVIN != expectedVIN {
            let message = L10n.text("The target vehicle could not be loaded.")
            context.presentResult(
                title: L10n.text("Command not sent"),
                message: message,
                success: false,
                target: nil,
                command: command,
                remedy: nil,
                followUp: nil)
            return .deferred(reason: message)
        }
        let executor = context.currentCommandExecutor()
        let availability = availability(
            of: command, state: state, brand: executor.brand, busy: isInProgress || isAuthorizing)
        guard availability == .available else {
            if availability == .unavailableUntilRefresh, origin != .automation {
                context.requestExpeditedRefresh()
            }
            let message = Self.refusalMessage(for: availability)
            context.presentResult(
                title: L10n.text("Command not sent"),
                message: message,
                success: false,
                target: nil,
                command: command,
                remedy: nil,
                followUp: nil)
            return .refused(reason: message)
        }
        let adapted = command.adapted(to: state.capabilityProfile, settings: state.otaCapabilities?.controlSettings)
        let vehicle = [state.identity.modelName, state.identity.registrationNo].compactMap { value in
            value?.isEmpty == false ? value : nil
        }.joined(separator: " - ")
        let target = RemoteCommandTarget(
            vin: state.identity.vin,
            brand: executor.brand,
            displayName: preferences.formattedVehicleTitle(
                vin: state.identity.vin,
                modelName: state.identity.modelName,
                modelYear: state.identity.modelYear,
                registrationNo: state.identity.registrationNo,
                fallbackBrand: executor.brand)
        )

        // Captured before authorization and the optimistic patch, so an undo can restore the target
        // the car held when the reader asked for the change.
        let previousChargeTarget = state.energy.targetPercentage
        let approved: Bool
        isAuthorizing = true
        defer { isAuthorizing = false }
        switch origin {
        case .userInitiated, .deepLink, .widget, .commandLine:
            approved = await self.authorizer.authorize(
                adapted,
                vehicle: vehicle.isEmpty ? L10n.text("the selected vehicle") : vehicle,
                origin: origin
            )
        case .automation:
            // A user-configured automation pre-authorizes routine commands; there is no
            // one present to answer a confirmation sheet or a device-owner prompt when it
            // fires. Anything non-routine still requires an explicit person.
            approved = adapted.risk == .routine
        }
        guard approved else { return .refused(reason: L10n.text("Authorization was not granted.")) }
        guard !isInProgress else {
            return .deferred(reason: RemoteCommandError.busy.localizedDescription)
        }
        // Authorization can show a modal sheet or biometric prompt. The active account,
        // provider, or vehicle may change while it is visible; never send the command
        // that was approved for the old snapshot through the newly selected provider.
        guard isCurrentExecutionContext(target) else {
            return .deferred(reason: L10n.text("The selected vehicle changed while authorization was pending."))
        }
        return await execute(adapted, target: target, executor: executor,
                             origin: origin, previousChargeTarget: previousChargeTarget)
    }

    private func availability(of command: RemoteCommand, state: VehicleState, brand: VehicleBrand,
                              busy: Bool) -> CommandAvailability {
        CapabilityGate.availability(
            for: command,
            state: state,
            brand: brand,
            polestarConnectionMode: preferences.polestarConnectionMode,
            enabledFeatures: preferences.features.enabled,
            commandInProgress: busy,
            volvoRestrictedScopesEnabled: preferences.volvoRestrictedScopesEnabled,
            volvoGrantedScopes: Set(preferences.volvoGrantedScopes)
        )
    }

    /// Why `perform` would refuse this command now, or nil when it would go on to ask for
    /// approval. Another command being under way does not count: it ends by itself.
    func refusalReason(for command: RemoteCommand, expectedVIN: String) -> String? {
        guard let context else { return RemoteCommandError.missingContext.localizedDescription }
        if preferences.isDemoMode { return L10n.text("Demo mode: commands are not sent to a vehicle.") }
        guard context.sessionIsValid, let state = context.vehicleState else {
            return RemoteCommandError.missingContext.localizedDescription
        }
        guard state.identity.vin.normalizedVIN == expectedVIN.normalizedVIN else {
            return L10n.text("The target vehicle could not be loaded.")
        }
        let availability = availability(
            of: command, state: state, brand: context.currentCommandExecutor().brand, busy: false)
        return availability == .available ? nil : Self.refusalMessage(for: availability)
    }

    private static func refusalMessage(for availability: CommandAvailability) -> String {
        switch availability {
        case .disabledBySettings: return RemoteCommandError.disabled.localizedDescription
        case .unavailableUntilRefresh: return RemoteCommandError.missingContext.localizedDescription
        case .unavailableWhileBusy: return RemoteCommandError.busy.localizedDescription
        case .notVehicleOwner, .requiresAccountApproval:
            return availability.shortReason ?? RemoteCommandError.unsupported.localizedDescription
        case .invalidSettings(let reason): return reason
        default: return RemoteCommandError.unsupported.localizedDescription
        }
    }

    private func isCurrentExecutionContext(_ target: RemoteCommandTarget) -> Bool {
        guard let context, context.sessionIsValid,
              context.currentCommandExecutor().brand == target.brand,
              let currentState = context.vehicleState else { return false }
        return currentState.identity.vin.caseInsensitiveCompare(target.vin) == .orderedSame
    }

    private func execute(
        _ command: RemoteCommand,
        target: RemoteCommandTarget,
        executor: any RemoteCommandExecuting,
        origin: RemoteCommandOrigin,
        previousChargeTarget: Int?
    ) async -> RemoteCommandDispatchOutcome {
        guard let context else { return .refused(reason: RemoteCommandError.missingContext.localizedDescription) }
        isInProgress = true
        inProgressCommandIdentifier = command.identifier
        context.commandInProgressDidChange()
        let startedAt = now()
        defer {
            isInProgress = false
            inProgressCommandIdentifier = nil
            context.commandInProgressDidChange()
        }
        do {
            logger.info("Remote command \(command.identifier, privacy: .public) sent for \(target.vin, privacy: .private)")
            let result = try await executor.executeRemoteCommand(command, vin: target.vin)
            let receiptID = UUID()
            if mayWriteAudit(for: target) {
                let recorded = database.history.recordCommandAudit(
                    id: receiptID.uuidString,
                    vin: target.vin,
                    command: command.identifier,
                    status: result.outcome.rawValue,
                    durationMs: Int(max(0, now().timeIntervalSince(startedAt)) * 1_000),
                    timestamp: startedAt
                )
                if !recorded {
                    logger.error("Remote command audit row was not written for \(command.identifier, privacy: .public)")
                }
            }
            logger.info("Remote command \(command.identifier, privacy: .public) outcome \(result.outcome.rawValue, privacy: .public)")
            let targetIsCurrent = isCurrentExecutionContext(target)
            let optimisticState = targetIsCurrent
                ? makeOptimisticState(
                    for: command,
                    outcome: result.outcome,
                    providerBrand: target.brand)
                : nil
            // The banner must say *what* ran, not just that something did – a bare
            // "Command sent" while two cars are in range reads as noise.
            let detail: String
            if let backendMessage = result.message, !backendMessage.isEmpty {
                detail = backendMessage
            } else {
                switch result.outcome {
                case .accepted: detail = L10n.text("The vehicle service accepted the command.")
                case .delivered: detail = L10n.text("The command was delivered to the vehicle.")
                case .completed: detail = L10n.text("The vehicle completed the command.")
                }
            }
            let commandTitle = targetIsCurrent
                ? command.title
                : L10n.format("%@ (%@)", command.title, target.displayName)
            // Undo is offered only for a command a person approved. An automation's command was
            // not theirs to take back from a banner.
            let isUndoOfLastCommand = lastOfferedUndo?.command == command
                && lastOfferedUndo?.targetVIN == target.vin
            let undo = origin != .automation && !isUndoOfLastCommand
                ? command.inverse(previousChargeTarget: previousChargeTarget).map {
                    RemoteCommandFollowUp(kind: .undo, command: $0, targetVIN: target.vin)
                }
                : nil
            lastOfferedUndo = undo
            context.presentResult(
                title: L10n.text("Command sent"),
                message: L10n.format("%@ – %@", commandTitle, detail),
                success: true,
                target: target,
                command: command,
                remedy: nil,
                followUp: undo
            )
            // A sign-out that landed while the command was in flight already cleared the receipts.
            // The banner above still tells the reader what was sent; filing a receipt now would
            // write the signed-out vehicle's command back to disk.
            guard !accountWasSignedOut(for: target) else { return .sent(result.outcome) }
            var receipt = CommandReceipt(
                id: receiptID,
                commandIdentifier: command.identifier,
                issuedAt: startedAt,
                command: command,
                targetVIN: target.vin,
                providerBrand: target.brand,
                auditID: receiptID.uuidString
            )
            if !receipt.supportsTelemetryConfirmation {
                receipt.status = .acknowledged(at: now())
                if !database.history.updateCommandAudit(id: receiptID.uuidString, status: "acknowledged") {
                    logger.error("Remote command audit update was not written for \(command.identifier, privacy: .public)")
                }
            }
            context.beginCommandConfirmation(
                receipt,
                optimisticState: receipt.supportsTelemetryConfirmation ? optimisticState : nil
            )
            return .sent(result.outcome)
        } catch {
            let mapped = error as? LocalizedError
            logger.error("Remote command \(command.identifier, privacy: .public) failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
            let message = mapped?.errorDescription ?? error.localizedDescription
            if mayWriteAudit(for: target) {
                let recorded = database.history.recordCommandAudit(
                    vin: target.vin,
                    command: command.identifier,
                    status: "failed",
                    durationMs: Int(max(0, now().timeIntervalSince(startedAt)) * 1_000),
                    error: message,
                    timestamp: startedAt
                )
                if !recorded {
                    logger.error("Failed-command audit row was not written for \(command.identifier, privacy: .public)")
                }
            }
            context.presentResult(
                title: L10n.text("Command failed"),
                message: L10n.format(
                    "%@ failed. %@",
                    isCurrentExecutionContext(target)
                        ? command.title
                        : L10n.format("%@ (%@)", command.title, target.displayName),
                    message),
                success: false,
                target: target,
                command: command,
                remedy: remedy(for: error),
                followUp: RemoteCommandFollowUp.permitsRetry(after: error)
                    ? RemoteCommandFollowUp(kind: .retry, command: command, targetVIN: target.vin)
                    : nil
            )
            return RemoteCommandFollowUp.permitsRetry(after: error)
                ? .refused(reason: message) : .uncertain(reason: message)
        }
    }

    /// Whether the account this command ran against has been signed out since. Sign-out sets the
    /// explicit flag before it clears local data and removes it only on the next sign-in, which
    /// separates it from a vehicle switch or a brand switch (neither sets it).
    private func accountWasSignedOut(for target: RemoteCommandTarget) -> Bool {
        preferences.hasExplicitSignOut(for: target.brand)
    }

    /// The audit row is durable history, which a sign-out keeps unless the reader chose to erase
    /// it. A command that finishes after an erasing sign-out must not write a row back.
    private func mayWriteAudit(for target: RemoteCommandTarget) -> Bool {
        !(accountWasSignedOut(for: target) && preferences.eraseHistoryOnSignOut)
    }

    /// The action a failure offers the reader, when one exists. Only the missing command
    /// authorization is fixable from the refusal banner itself.
    private func remedy(for error: any Error) -> RemoteCommandRemedy? {
        guard case RemoteCommandError.authorizationRequired = error else { return nil }
        return .authorizeRemoteCommands
    }

    /// Patches the visible state to what a successful command should have produced, so the
    /// fan animation, lock icon, or charge-target slider flip immediately instead of waiting
    /// for telemetry. `mergingLastKnown` honors `optimisticCommandLockUntil` for 90 s, so a
    /// stale read cannot revert the patch before the car confirms it.
    ///
    /// The patch is partly synthesized (an assumed 30-minute climate window), so it is
    /// display-only and must never be persisted.
    private func makeOptimisticState(
        for command: RemoteCommand,
        outcome: RemoteCommandOutcome,
        providerBrand: VehicleBrand
    ) -> VehicleState? {
        guard outcome == .accepted || outcome == .delivered || outcome == .completed else { return nil }
        guard let context, var current = context.vehicleState else { return nil }
        let optimisticAt = now()
        command.descriptor.optimisticPatch(&current, optimisticAt, providerBrand)
        current.freshness.fetchedAt = optimisticAt
        current.claimOptimisticLock(until: optimisticAt.addingTimeInterval(90))
        return current
    }
}
