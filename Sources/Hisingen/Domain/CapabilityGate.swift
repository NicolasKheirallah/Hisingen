import Foundation
@testable import HisingenSupport

enum CommandAvailability: Equatable, Sendable {
    case available
    case disabledBySettings
    case unsupportedByVehicle
    /// Provider does not offer the command at all. `reason` carries a provider-specific
    /// explanation when one exists (Developer Portal mode says which control families it
    /// covers); `nil` falls back to the generic service-level wording.
    case unimplementedByProvider(reason: String? = nil)
    case unavailableWhileBusy
    case unavailableUntilRefresh
    /// The backend explicitly reports the signed-in account is not the vehicle's owner
    /// (`GetMyCars.userIsOwner == false`). Distinct from "unknown" – an absent flag never
    /// blocks a command.
    case notVehicleOwner
    /// The Volvo account token lacks the "Approved" (restricted) scopes a write needs –
    /// the user must re-grant them in Settings before lock/unlock/locate can run.
    case requiresAccountApproval
    case invalidSettings(String)

    var isAvailable: Bool { self == .available }

    /// Short, human explanation for why a control is inert, shown under a dimmed card so
    /// "shown but disabled" reads as a specific state rather than a glitch. `nil` when the
    /// command is available.
    var shortReason: String? {
        switch self {
        case .available:
            return nil
        case .disabledBySettings:
            return L10n.text("Turn this on in Settings → Telemetry & Features.")
        case .unsupportedByVehicle:
            return L10n.text("This vehicle does not support the command.")
        case .unimplementedByProvider(let customReason):
            if let customReason { return customReason }
            return L10n.text("Not available through this account's vehicle service.")
        case .unavailableWhileBusy:
            return L10n.text("Another remote command is still running.")
        case .unavailableUntilRefresh:
            return L10n.text("Refresh vehicle data before sending a command.")
        case .notVehicleOwner:
            return L10n.text("The vehicle reports this account as not being its owner. Owner commands are disabled.")
        case .requiresAccountApproval:
            return L10n.text("Enable Approved Volvo permissions in Settings and sign in again first.")
        case .invalidSettings(let reason): return reason
        }
    }
}

/// The single application-level decision point for whether a remote command may be shown or sent.
/// Provider probing remains provider-specific; this combines those facts with app policy.
struct CapabilityGate: Sendable {
    /// The one wiring for every availability question – UI dimming and dispatch refusal
    /// both come through here, so they can never consult different catalogs. The brand is
    /// the caller's authority for the vehicle the question is about: the executor's brand
    /// when dispatching, the current session's brand when rendering controls.
    static func availability(
        for command: RemoteCommand,
        state: VehicleState,
        brand: VehicleBrand,
        polestarConnectionMode: PolestarConnectionMode,
        enabledFeatures: Set<AppFeature>,
        commandInProgress: Bool,
        volvoRestrictedScopesEnabled: Bool = true,
        volvoGrantedScopes: Set<String> = []
    ) -> CommandAvailability {
        evaluate(
            command: command,
            state: state,
            commandCatalog: ProviderCommandCatalog(brand: brand, polestarConnectionMode: polestarConnectionMode),
            enabledFeatures: enabledFeatures,
            commandInProgress: commandInProgress,
            volvoRestrictedScopesEnabled: volvoRestrictedScopesEnabled,
            volvoGrantedScopes: volvoGrantedScopes
        )
    }

    func availability(
        for command: RemoteCommand,
        state: VehicleState,
        commandCatalog: ProviderCommandCatalog,
        enabledFeatures: Set<AppFeature>,
        commandInProgress: Bool,
        volvoRestrictedScopesEnabled: Bool = true,
        volvoGrantedScopes: Set<String> = []
    ) -> CommandAvailability {
        Self.evaluate(
            command: command,
            state: state,
            commandCatalog: commandCatalog,
            enabledFeatures: enabledFeatures,
            commandInProgress: commandInProgress,
            volvoRestrictedScopesEnabled: volvoRestrictedScopesEnabled,
            volvoGrantedScopes: volvoGrantedScopes
        )
    }

    private static func evaluate(
        command: RemoteCommand,
        state: VehicleState,
        commandCatalog: ProviderCommandCatalog,
        enabledFeatures: Set<AppFeature>,
        commandInProgress: Bool,
        volvoRestrictedScopesEnabled: Bool,
        volvoGrantedScopes: Set<String>
    ) -> CommandAvailability {
        guard enabledFeatures.contains(command.feature) else { return .disabledBySettings }
        guard commandCatalog.implements(command) else {
            if commandCatalog.brand == .polestar, commandCatalog.polestarConnectionMode == .dataPortal {
                return .unimplementedByProvider(reason: L10n.text(
                    "The Developer Portal is currently read-only. Remote controls require Polestar ID or Augmented mode (C3 Cloud gRPC)."))
            }
            return .unimplementedByProvider()
        }
        // Volvo's lock/unlock/locate, honk/flash and engine writes need the restricted
        // ("Approved") scopes on the signed-in token; without them the provider would
        // reject the command after the fact. Engine start is easy to miss because it shares
        // `.remoteClimate` with the unrestricted cabin climate command, so this asks the
        // command itself rather than its feature. One shared precondition keeps every entry
        // point's answer identical.
        //
        // Grants are per scope since the token echo started being recorded: a car whose
        // application lacks `location:read` approval may still carry `conve:lock`. A
        // recorded set answers per scope; an empty set (a session from before the echo was
        // recorded) falls back to the whole opt-in flag, which is what those sessions had.
        let requiresVolvoApproval: Bool = {
            switch command {
            case .lock, .lockReducedGuard, .unlock,
                 .honkAndFlash, .flashLights, .honkHorn,
                 .startEngine, .stopEngine:
                return true
            default:
                return false
            }
        }()
        if commandCatalog.brand == .volvo, requiresVolvoApproval {
            // A command the mapping does not know yet has no scope to ask about, so it
            // takes the flag answer rather than slipping past the approval check.
            let granted = VolvoScopeGrants.requiredScope(for: command).flatMap {
                VolvoScopeGrants.hasGranted($0, in: volvoGrantedScopes)
            } ?? volvoRestrictedScopesEnabled
            if !granted { return .requiresAccountApproval }
        }
        if commandCatalog.brand == .polestar, state.otaCapabilities?.honkFlashMode?.permits(command) == false {
            return .unsupportedByVehicle
        }
        guard state.capabilityProfile.permits(command.requiredCapability) else { return .unsupportedByVehicle }
        guard state.accountOwnsVehicle != false else { return .notVehicleOwner }
        let settings = state.otaCapabilities?.controlSettings ?? VehicleControlSettings()
        let adaptedCommand = command.adapted(to: state.capabilityProfile, settings: settings)
        if let reason = settings.rejection(for: adaptedCommand, state: state) {
            return .invalidSettings(reason)
        }
        guard Date().timeIntervalSince(state.freshness.fetchedAt) < 10 * 60 else { return .unavailableUntilRefresh }
        guard !commandInProgress else { return .unavailableWhileBusy }
        return .available
    }
}
