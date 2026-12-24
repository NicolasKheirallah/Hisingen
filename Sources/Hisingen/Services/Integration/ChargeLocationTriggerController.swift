import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Fires the reader's actions when the car arrives at, or leaves, a saved charge location.
///
/// The comparison is Hisingen's own: the vehicle snapshot already carries a position and the
/// saved locations already carry coordinates (`ChargeLocationPresence`). No Location Services
/// request is made, so the feature works on a Mac where Hisingen has never asked for anything,
/// and the reader is never shown a prompt that a menu-bar app has no business raising.
///
/// Triggers react to a *change*. The first snapshot after launch only records where the car is:
/// otherwise every launch while parked at home would send "arrived at Home" again.
@MainActor
final class ChargeLocationTriggerController {
    private let logger = AppLog.logger("automation")
    private let preferences: PreferencesStore
    private let send: @MainActor (RemoteCommand, String?) async -> AutomationSendResult
    private let runRoutine: @MainActor (UUID, String?) async -> AutomationSendResult
    private let isPaused: @MainActor (String?) -> Bool

    /// Where each vehicle was the last time this process looked. Optional-of-optional because
    /// "never looked" and "looked, not at a saved location" are different answers: the first must
    /// not fire, the second can end in an arrival.
    private struct Observation {
        let presence: ChargeLocationPresence?
    }
    private var observations: [String: Observation] = [:]
    /// The same, for the reader's named places.
    private struct PlaceObservation {
        let locationID: String?
    }
    private var placeObservations: [String: PlaceObservation] = [:]
    private var lastPlaceRun: [String: Date] = [:]
    /// Nil when the places cannot be read, which must not look like every place being gone.
    private let namedPlaces: @MainActor () -> [NamedPlace]?
    private let perform: @MainActor (RuleEffect, UUID, String) async -> Void

    init(preferences: PreferencesStore,
         send: @escaping @MainActor (RemoteCommand, String?) async -> AutomationSendResult,
         runRoutine: @escaping @MainActor (UUID, String?) async -> AutomationSendResult = { _, _ in
             .failed(reason: L10n.text("The routine no longer exists."))
         },
         isPaused: @escaping @MainActor (String?) -> Bool = { _ in false },
         namedPlaces: @escaping @MainActor () -> [NamedPlace]? = { nil },
         perform: @escaping @MainActor (RuleEffect, UUID, String) async -> Void = { _, _, _ in }) {
        self.preferences = preferences
        self.send = send
        self.runRoutine = runRoutine
        self.isPaused = isPaused
        self.namedPlaces = namedPlaces
        self.perform = perform
    }

    convenience init(preferences: PreferencesStore,
                     send: @escaping @MainActor (RemoteCommand) async -> AutomationSendResult) {
        self.init(preferences: preferences) { command, _ in await send(command) }
    }

    /// Called for every fresh snapshot. `state.chargeLocationPresence` was resolved from the
    /// position and the saved locations during the snapshot merge.
    func vehicleStateDidUpdate(_ state: VehicleState, now: Date = Date()) async {
        let vin = state.identity.vin.normalizedVIN
        guard !vin.isEmpty else { return }
        await evaluateNamedPlaces(state, vin: vin, now: now)
        let current = state.chargeLocationPresence
        let previous = observations[vin]
        observations[vin] = Observation(presence: current)

        let triggers = preferences.locationTriggers.filter(\.isRunnable)
        guard !triggers.isEmpty, let previous else { return }

        let transition = ChargeLocationTransition.between(previous: previous.presence, current: current)
        guard transition != .none else { return }

        for trigger in triggers where trigger.applies(to: vin) {
            let destinationVIN = trigger.targetVIN ?? vin
            switch trigger.event {
            case .arrival:
                guard let arrival = transition.arrival, trigger.watches(locationID: arrival.locationID) else { continue }
                logger.info("Arrival trigger at \(arrival.locationID, privacy: .private) firing")
                await run(trigger, vin: destinationVIN)
            case .departure:
                guard let departure = transition.departure, trigger.watches(locationID: departure.locationID) else { continue }
                logger.info("Departure trigger from \(departure.locationID, privacy: .private) firing")
                await run(trigger, vin: destinationVIN)
            }
        }
    }

    private func evaluateNamedPlaces(_ state: VehicleState, vin: String, now: Date) async {
        guard preferences.locationTriggers.contains(where: { $0.watchesNamedPlace && $0.isEnabled }),
              let places = namedPlaces() else { return }
        disableTriggers(missingFrom: places)
        // A reading without a position says nothing about having left.
        guard let latitude = state.location?.latitude, let longitude = state.location?.longitude else { return }
        let previous = placeObservations[vin]
        let current = NamedPlace.presence(latitude: latitude, longitude: longitude, in: places,
                                          previous: previous?.locationID)
        placeObservations[vin] = PlaceObservation(locationID: current)
        guard let previous, previous.locationID != current else { return }

        for trigger in preferences.locationTriggers.filter(\.isRunnable)
        where trigger.watchesNamedPlace && trigger.applies(to: vin) {
            let crossed = trigger.event == .arrival ? current : previous.locationID
            guard crossed == trigger.locationID else { continue }
            let key = "\(trigger.id)|\(vin)"
            if let last = lastPlaceRun[key], now.timeIntervalSince(last) < NamedPlace.ruleCooldown { continue }
            lastPlaceRun[key] = now
            logger.info("Named place trigger firing")
            await run(trigger, vin: trigger.targetVIN ?? vin)
        }
    }

    private func disableTriggers(missingFrom places: [NamedPlace]) {
        let known = Set(places.map(\.locationID))
        var triggers = preferences.locationTriggers
        var changed = false
        for index in triggers.indices where triggers[index].watchesNamedPlace && triggers[index].isEnabled {
            guard let id = triggers[index].locationID, !known.contains(id) else { continue }
            triggers[index].isEnabled = false
            changed = true
        }
        if changed { preferences.locationTriggers = triggers }
    }

    private func run(_ trigger: LocationTrigger, vin: String) async {
        guard !isPaused(vin) else { return }
        if let effect = preferences.ruleEffect(for: trigger.id) {
            await perform(effect, trigger.id, trigger.event == .arrival ? L10n.text("Arrive") : L10n.text("Leave"))
        } else if let routineID = trigger.routineID {
            _ = await runRoutine(routineID, vin)
        } else {
            _ = await send(trigger.command, vin)
        }
    }

    /// Forgets the recorded positions. Called when the reader edits triggers so the next snapshot
    /// re-baselines instead of comparing against a stale location.
    func resetObservations() {
        observations.removeAll()
        placeObservations.removeAll()
    }
}
