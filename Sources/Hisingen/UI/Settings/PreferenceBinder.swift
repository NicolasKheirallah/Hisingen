import SwiftUI
@testable import HisingenDomain

/// What the reader asked the sign-out button to do when an account has more than one car.
/// The automatic path prefers a sibling; this only matters when they deliberately choose the
/// whole account.
enum SignOutSelection {
    case vehicle
    case account
}

enum SettingsChange {
    case credentials
    case accountAdded
    case accountSwitched
    case features
    case notifications
    case presentation
    case timeFormat
    case panelLayout
    case launchAtLogin
    case dockIcon
    case updater
    case checkForUpdates
    case automation
    /// One command sent to the cars the reader reviewed on the Automations card.
    case broadcastCommand(RemoteCommand, approved: Set<String>)
    /// The recurring report cadence or on/off switch changed.
    case reporting
    case volvoSignIn(clientID: String, clientSecret: String, vccApiKey: String, nickname: String)
    case polestarCommandAuthorization
    case polestarCommandAuthorizationForceLogin
    case polestarWebSignIn
    /// Renew an existing brand's session without re-entering credentials: Polestar through
    /// its interactive browser window, Volvo by re-running its browser OAuth with the
    /// developer keys already on file.
    case reauthenticate(VehicleBrand)
    case switchToBrand(VehicleBrand)
    case selectVehicle(String)
    /// Bring back a vehicle signed out of a still-connected account.
    case reconnectVehicle(String)
    case closeSettings
    /// Starts or leaves the sample car. Both restart the app so no live loop sees the other mode.
    case demoMode(Bool)
    /// Builds the redacted diagnostic report and offers a save panel – reachable directly
    /// from sign-in failure surfaces so a broken login can be attached to a bug report.
    case exportDiagnosticLogs
}

/// Shared plumbing so a card extracted into its own `View` keeps the `binder(\.key, .change)`
/// ergonomics without carrying a local `@State` mirror. Writes go straight through
/// `PreferencesStore`'s own setter (where side effects like `applyAppearance()` live), then
/// `bump()` re-renders the settings composition (covering same-screen mirrored readouts) and
/// `change`, when given, is forwarded to `onSettingsChanged`.
@MainActor
struct PreferenceBinder {
    let preferences: PreferencesStore
    let notify: (SettingsChange) -> Void
    let bump: () -> Void

    func callAsFunction<Value>(
        _ keyPath: ReferenceWritableKeyPath<PreferencesStore, Value>,
        _ change: SettingsChange? = nil
    ) -> Binding<Value> {
        Binding(
            get: { preferences[keyPath: keyPath] },
            set: { newValue in
                preferences[keyPath: keyPath] = newValue
                bump()
                if let change { notify(change) }
            }
        )
    }

    /// A binding for a switch. Flipping one is a real commit (behavior changes the moment it
    /// lands), so it confirms through the tactile channel; plain value bindings behind text
    /// fields and pickers must not, because over-feedback trains readers to ignore all of it.
    func toggle(
        _ keyPath: ReferenceWritableKeyPath<PreferencesStore, Bool>,
        _ change: SettingsChange? = nil
    ) -> Binding<Bool> {
        Binding(
            get: { preferences[keyPath: keyPath] },
            set: { newValue in
                guard newValue != preferences[keyPath: keyPath] else { return }
                preferences[keyPath: keyPath] = newValue
                NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
                bump()
                if let change { notify(change) }
            }
        )
    }
}
