import AppIntents
import AppKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Why a vehicle argument did not name one car. A shared word is not a name Hisingen has never
/// seen, so the two refusals carry different copy instead of both claiming no vehicle matches.
enum VehicleLookupFailure: Error, Equatable {
    /// Nothing matched the argument, or this Mac has no default vehicle to fall back on.
    case noMatch
    /// More than one car in the garage answered to the argument.
    case ambiguous

    /// What the surface tells the user.
    var message: String {
        switch self {
        case .noMatch:
            return L10n.text("No vehicle in Hisingen matches that name or VIN.")
        case .ambiguous:
            return L10n.text("More than one vehicle in Hisingen matches that name. Use the full VIN instead.")
        }
    }
}

@MainActor
enum AutomationHandoff {
    /// Installed by `AppDelegate` once composition is complete. Shortcuts intents await
    /// this, so a shortcut that fires while the app is still launching dispatches as soon
    /// as the shell is wired – no URL round-trip, no polling the command audit table.
    private static var waiters: [UUID: CheckedContinuation<(any RemoteCommandDispatching)?, Never>] = [:]
    private(set) static var context: (any RemoteCommandDispatching)?

    /// One store shared by every Shortcuts entry point, so per-invocation instances cannot drift
    /// on their caches while answering. It is a pure reader: the launch maintenance
    /// (`activate()`) belongs to `applicationDidFinishLaunching`, and `init` no longer runs
    /// anything that a second store instance would repeat.
    static let sharedStateStore = VehicleStateStore(database: VehicleDatabase.shared)

    static func install(_ context: any RemoteCommandDispatching) {
        self.context = context
        let pending = waiters
        waiters = [:]
        for continuation in pending.values { continuation.resume(returning: context) }
    }

    /// The dispatch context, waiting for composition when the shortcut fired during launch.
    /// Nil when the waiting task is cancelled first, so a cancelled shortcut stops waiting and
    /// leaves no continuation behind for the next install to resume.
    static func waitForContext() async -> (any RemoteCommandDispatching)? {
        if let context { return context }
        let id = UUID()
        return await withTaskCancellationHandler {
            await withCheckedContinuation { (continuation: CheckedContinuation<(any RemoteCommandDispatching)?, Never>) in
                if Task.isCancelled {
                    continuation.resume(returning: nil)
                } else {
                    waiters[id] = continuation
                }
            }
        } onCancel: {
            Task { @MainActor in waiters.removeValue(forKey: id)?.resume(returning: nil) }
        }
    }

    static var pendingContextWaiterCount: Int { waiters.count }

    /// Installed by `AppDelegate` next to the dispatch context. A refresh is not a remote
    /// command, so it rides its own action; a shortcut firing before composition reports
    /// that instead of awaiting a handler that would never arrive.
    static var refreshAction: (() -> Void)?

    /// Installed by `AppDelegate` with the actions above. The home charger is not a vehicle, so its
    /// shortcuts talk to its own model.
    static weak var homeCharging: HomeChargingModel?

    static func installRefreshAction(_ action: @escaping () -> Void) {
        refreshAction = action
    }

    #if DEBUG
    /// Test isolation for the process-wide hub.
    static func resetForTesting() {
        context = nil
        waiters = [:]
        refreshAction = nil
        homeCharging = nil
    }
    #endif

    /// The one Remote Command path the Shortcuts surface uses: resolve the target vehicle,
    /// resolve it through the shell's awaited target-selection boundary, and describe the
    /// provider acknowledgement without claiming telemetry confirmation.
    static func send(_ command: RemoteCommand, vehicle: String?,
                     preferences: PreferencesStore = .shared,
                     origin: RemoteCommandOrigin = .userInitiated) async -> String {
        guard let context = await waitForContext() else {
            return L10n.text("Hisingen is still launching. Try again in a moment.")
        }
        let targetVin: String?
        if vehicle?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty == false {
            // A named vehicle that matches no car, or more than one, is refused here, before any
            // provider call. The two refusals do not read the same.
            switch resolveVehicle(from: vehicle, preferences: preferences) {
            case .success(let resolved): targetVin = resolved
            case .failure(let failure): return failure.message
            }
        } else {
            targetVin = resolveVIN(from: nil, preferences: preferences)
        }
        let outcome = await context.perform(
            command,
            targetVIN: targetVin,
            origin: origin
        )
        switch outcome {
        case .sent: return L10n.text("Command accepted; waiting for the vehicle to report the result.")
        case .deferred(let reason): return reason
        case .refused(let reason), .uncertain(let reason): return reason
        }
    }

    static func resolveVIN(from input: String?) -> String? {
        resolveVIN(from: input, preferences: .shared)
    }

    /// Maps a Shortcuts vehicle argument to one car. No argument means the default vehicle, as
    /// before. A named argument resolves to a configured VIN, an exact nickname, or a nickname or
    /// model substring match, and fails as `.ambiguous` when more than one car answers to it.
    ///
    /// A typed VIN is used directly only when it has the valid VIN shape and belongs to a
    /// configured or known car, so an unknown VIN never reaches the provider. Configured VINs are
    /// trusted as stored: `PreferencesStore.setVin` is a raw setter and its callers validate, so a
    /// stored VIN is not proof of shape and the direct match re-checks it.
    ///
    /// `stateStore` is where the nickname and model matches are read from. The command-line
    /// surface passes the store it opened, so a VIN it resolves is one it can also read; Shortcuts
    /// keeps the process-wide store.
    static func resolveVehicle(
        from input: String?, preferences: PreferencesStore,
        stateStore: VehicleStateStore = AutomationHandoff.sharedStateStore
    ) -> Result<String, VehicleLookupFailure> {
        guard let input = input?.trimmingCharacters(in: .whitespacesAndNewlines), !input.isEmpty else {
            // A detached car is not a vehicle this Mac can act on, so it is not the default
            // either. The session controller primes its display through the same guard.
            let storedVIN = preferences.vin
            let defaultVIN = preferences.isVehicleDetached(storedVIN) ? "" : storedVIN
            return defaultVIN.isEmpty ? .failure(.noMatch) : .success(defaultVIN)
        }
        let upper = input.normalizedVIN
        let knownVINs = Set(VehicleBrand.allCases.flatMap { brand in
            [preferences.vin(for: brand)] + preferences.knownVINs(for: brand)
        }.map(\.normalizedVIN)).filter { !$0.isEmpty && !preferences.isVehicleDetached($0) }

        if SettingsValidation.isValidVIN(upper), knownVINs.contains(upper) { return .success(upper) }
        if SettingsValidation.isValidVIN(upper), !preferences.isVehicleDetached(upper),
           stateStore.snapshot(for: upper) != nil {
            return .success(upper)
        }

        let exactNicknames = knownVINs.filter {
            preferences.vehicleNickname(for: $0).localizedCaseInsensitiveCompare(input) == .orderedSame
        }
        if exactNicknames.count > 1 { return .failure(.ambiguous) }
        if let exact = exactNicknames.first { return .success(exact) }

        let matches = knownVINs.filter { vin in
            preferences.vehicleNickname(for: vin).localizedCaseInsensitiveContains(input)
                || vin.localizedCaseInsensitiveContains(input)
                || stateStore.snapshot(for: vin)?.identity.modelName?.localizedCaseInsensitiveContains(input) == true
        }
        guard matches.count == 1, let match = matches.first else {
            return matches.isEmpty ? .failure(.noMatch) : .failure(.ambiguous)
        }
        return .success(match)
    }

    /// The VIN a Shortcuts argument names, or nil when it does not name exactly one car. Surfaces
    /// that show the user a message use `resolveVehicle` instead, which keeps an ambiguous name
    /// apart from an unknown one.
    static func resolveVIN(from input: String?, preferences: PreferencesStore,
                           stateStore: VehicleStateStore = AutomationHandoff.sharedStateStore) -> String? {
        switch resolveVehicle(from: input, preferences: preferences, stateStore: stateStore) {
        case .success(let vin): return vin
        case .failure: return nil
        }
    }

    static func snapshot(for input: String? = nil) -> (VehicleState, PreferencesStore)? {
        let preferences = PreferencesStore.shared
        guard let vin = resolveVIN(from: input),
              let state = sharedStateStore.snapshot(for: vin)
        else { return nil }
        return (state, preferences)
    }
}

struct HisingenShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(
            intent: GetVehicleBatteryIntent(),
            phrases: [
                "Check \(.applicationName) battery",
                "Check \(\.$car) battery with \(.applicationName)",
                "What is my \(.applicationName) charge level?",
                "How much range is left in \(.applicationName)?"
            ],
            shortTitle: "Vehicle Battery",
            systemImageName: "battery.100.bolt"
        )
        AppShortcut(
            intent: LockVehicleIntent(),
            phrases: ["Lock my car with \(.applicationName)", "Lock \(\.$car) with \(.applicationName)"],
            shortTitle: "Lock Vehicle",
            systemImageName: "lock.fill"
        )
        AppShortcut(
            intent: UnlockVehicleIntent(),
            phrases: ["Unlock my car with \(.applicationName)"],
            shortTitle: "Unlock Vehicle",
            systemImageName: "lock.open.fill"
        )
        AppShortcut(
            intent: StartClimateIntent(),
            phrases: ["Start my car climate with \(.applicationName)"],
            shortTitle: "Start Climate",
            systemImageName: "fan.fill"
        )
        AppShortcut(
            intent: StopClimateIntent(),
            phrases: ["Stop my car climate with \(.applicationName)"],
            shortTitle: "Stop Climate",
            systemImageName: "fan.slash.fill"
        )
        AppShortcut(
            intent: GetVehicleStatusIntent(),
            phrases: ["Check my vehicle with \(.applicationName)", "Check \(\.$car) with \(.applicationName)"],
            shortTitle: "Vehicle Status",
            systemImageName: "car.badge.gearshape"
        )
        AppShortcut(
            intent: GetChargingStatusIntent(),
            phrases: ["Check charging with \(.applicationName)"],
            shortTitle: "Charging Status",
            systemImageName: "bolt.fill"
        )
        AppShortcut(
            intent: GetRecentTripsIntent(),
            phrases: ["Summarize my trips with \(.applicationName)"],
            shortTitle: "Recent Trips",
            systemImageName: "point.topleft.down.to.point.bottomright.curvepath"
        )
        AppShortcut(
            intent: FlashLightsIntent(),
            phrases: ["Flash my car lights with \(.applicationName)"],
            shortTitle: "Flash Lights",
            systemImageName: "flashlight.on.fill"
        )
        AppShortcut(
            intent: HonkAndFlashIntent(),
            phrases: ["Find my car with \(.applicationName)"],
            shortTitle: "Honk and Flash",
            systemImageName: "horn.fill"
        )
    }
}
