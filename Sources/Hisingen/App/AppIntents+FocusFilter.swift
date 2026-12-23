import AppIntents
import AppKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// How a Focus treats the chosen vehicle's notifications. The raw values are what the
/// system stores per Focus; the display representations are what Focus settings show.
enum FocusNotificationPolicy: String, AppEnum {
    /// All notifications for the vehicle, which clears the per-vehicle mute.
    case all
    /// The per-vehicle mute Hisingen's notification settings already use.
    case muted

    static let typeDisplayRepresentation: TypeDisplayRepresentation =
        TypeDisplayRepresentation(name: "Notifications")
    static let caseDisplayRepresentations: [FocusNotificationPolicy: DisplayRepresentation] = [
        .all: DisplayRepresentation(title: "All notifications"),
        .muted: DisplayRepresentation(title: "Muted")
    ]
}

/// The concrete settings one applied filter leaves behind, resolved from the parameters
/// before anything is written. Pure so the mapping is testable without the AppIntents
/// machinery.
@MainActor
enum FocusFilterMapping {
    struct Applied: Equatable {
        let vin: String?
        let brand: VehicleBrand?
        let muted: Bool
        /// False when the filter left the vehicle blank and `vin` is only the active one.
        let namesVehicle: Bool
        /// What the vehicle is called in the Focus filter's own summary.
        let vehicleName: String?
        /// Why the vehicle argument did not name one car; nil when it did.
        let lookupFailure: VehicleLookupFailure?
        /// The saved layout to switch to, by name; nil leaves the layout alone.
        var layout: String?
    }

    /// A blank or missing vehicle argument means the default vehicle, exactly as the
    /// Shortcuts vehicle argument behaves. A name that matches nothing, or more than one car,
    /// resolves to no vehicle, so nothing is applied and the summary says which it was.
    static func resolve(
        vehicle: String?, policy: FocusNotificationPolicy, layout: String? = nil, preferences: PreferencesStore
    ) -> Applied {
        var vin: String?
        var failure: VehicleLookupFailure?
        switch AutomationHandoff.resolveVehicle(from: vehicle, preferences: preferences) {
        case .success(let resolved): vin = resolved
        case .failure(let why): failure = why
        }
        let brand = vin.map { Self.brand(of: $0, preferences: preferences) }
        let name = vin.map { Self.displayName(for: $0, preferences: preferences) }
        return Applied(vin: vin, brand: brand, muted: policy == .muted,
                       namesVehicle: vehicle?.trimmingCharacters(in: .whitespacesAndNewlines).nilIfEmpty != nil, vehicleName: name,
                       lookupFailure: failure,
                       layout: layout?.trimmingCharacters(in: .whitespacesAndNewlines).nilIfEmpty)
    }

    /// Writes what the Focus chose: the active vehicle, and the mute the Notifier already
    /// reads per VIN. Baselines keep advancing while muted, so un-muting later never
    /// replays a burst of stale edge events. The mute from the Focus before is taken back first, and
    /// a filter that names no vehicle and asks for no mute, which is also what the end of a Focus
    /// looks like, leaves the reader's own mutes alone.
    static func apply(_ applied: Applied, to preferences: PreferencesStore) {
        if applied.namesVehicle, let brand = applied.brand { preferences.activeBrand = brand }
        preferences.endFocusMute()
        if let vin = applied.vin, applied.namesVehicle || applied.muted {
            preferences.beginFocusMute(applied.muted, for: vin)
        }
        if let name = applied.layout, let layout = preferences.savedLayout(named: name) {
            preferences.beginFocusLayout(layout)
        } else {
            preferences.endFocusLayout()
        }
    }

    /// The summary Focus settings shows for this filter once it has run.
    static func displaySummary(_ applied: Applied) -> String {
        guard applied.vin != nil else {
            // `resolve` reports why it found no car, so an ambiguous name never falls back to the
            // unknown-name copy.
            return applied.lookupFailure?.message ?? VehicleLookupFailure.noMatch.message
        }
        let name = applied.vehicleName ?? L10n.text("Vehicle")
        return applied.muted
            ? L10n.format("%@: notifications muted", name)
            : L10n.format("%@: notifications on", name)
    }

    private static func brand(of vin: String, preferences: PreferencesStore) -> VehicleBrand {
        if preferences.vin(for: .polestar) == vin { return .polestar }
        if preferences.vin(for: .volvo) == vin { return .volvo }
        return VehicleBrand.isVolvoVIN(vin) ? .volvo : .polestar
    }

    private static func displayName(for vin: String, preferences: PreferencesStore) -> String {
        let nickname = preferences.vehicleNickname(for: vin)
        if !nickname.isEmpty { return nickname }
        if let model = AutomationHandoff.sharedStateStore.snapshot(for: vin)?.identity.modelName {
            return model
        }
        return L10n.text("Vehicle")
    }
}

/// A macOS Focus filter. When a Focus that carries this filter turns on, Hisingen applies
/// the vehicle and notification policy that Focus was configured with; the system stores
/// the parameter values per Focus, so two Focuses can pick two different vehicles.
/// When the Focus turns off, macOS runs the intent once more with its parameters empty. That run
/// brings back the arrangement a layout replaced and the mute the vehicle had. It names no vehicle,
/// so the active one stays.
///
/// System-wide discovery of Hisingen's AppIntents (Shortcuts, Focus configuration) is
/// now discoverable in packaged builds: `make app` generates `Metadata.appintents`
/// (see docs/development/app-intents-metadata.md), and its mapping is unit-tested here.
struct SetHisingenFocusFilterIntent: SetFocusFilterIntent {
    static let title: LocalizedStringResource = "Hisingen Focus Filter"
    static let description = IntentDescription("Sets the active vehicle and whether that vehicle's notifications are muted when a Focus turns on.")
    static let openAppWhenRun = false

    @Parameter(title: "Vehicle",
               description: "Vehicle nickname or VIN (optional)")
    var vehicle: String?

    @Parameter(title: "Notifications", default: .all)
    var notifications: FocusNotificationPolicy

    @Parameter(title: "Layout",
               description: "The name of a layout saved under Settings, Tabs & Cards (optional)")
    var layout: String?

    /// What Focus settings shows for the configured filter. Built from the stored
    /// parameters only, without touching app state, so the system can read it from
    /// whatever context it holds.
    var displayRepresentation: DisplayRepresentation {
        let policy = notifications == .muted
            ? L10n.text("Muted")
            : L10n.text("All notifications")
        return DisplayRepresentation(
            title: "Vehicle and notifications",
            subtitle: LocalizedStringResource(stringLiteral: policy)
        )
    }

    /// Hisingen mutes a vehicle's notifications itself, in the per-VIN preference the
    /// Notifier already reads, so the system-side notification predicate stays unset:
    /// Focus only needs to run `perform` to apply the app-side choice.
    @MainActor
    func perform() async throws -> some IntentResult {
        let preferences = PreferencesStore.shared
        let applied = FocusFilterMapping.resolve(
            vehicle: vehicle, policy: notifications, layout: layout, preferences: preferences
        )
        let hadLayout = preferences.hasFocusLayout, mutes = preferences.mutedVINs
        FocusFilterMapping.apply(applied, to: preferences)
        if hadLayout || preferences.hasFocusLayout, let app = NSApp.delegate as? AppDelegate {
            for change in [SettingsChange.presentation, .panelLayout, .notifications] { app.settingsChanged(change) }
        } else if mutes != preferences.mutedVINs, let app = NSApp.delegate as? AppDelegate {
            app.settingsChanged(.notifications)
        }
        return .result()
    }
}
