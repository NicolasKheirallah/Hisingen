import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension HomeChargingModel {
    /// Chargers that can run this vehicle's plan. A shared charger is left out: the cable may be in
    /// another car.
    func plannerChargers(for vin: String) -> [HomeChargingPairing] {
        pairings.filter { $0.isPaired(toVehicle: vin) && !$0.isSharedCharger }
    }

    /// Whether the car is known to be somewhere else than the location its charger is linked to,
    /// so a start would power whoever else is plugged in.
    func carIsAwayFromCharger(_ state: VehicleState, identity: String) -> Bool {
        guard let target = plannerChargers(for: state.identity.vin).first(where: { $0.identity == identity }),
              let home = state.savedChargeLocations.first(where: { $0.id == target.locationID }),
              home.latitude != nil, home.longitude != nil,
              state.location?.latitude != nil, state.location?.longitude != nil else { return false }
        return ChargeLocationPresence.resolve(location: state.location, locations: [home], previous: nil) == nil
    }

    /// Sends one planner command and waits for the charger's own reading to answer it.
    func sendPlannerCommand(_ kind: HomeChargerCommandKind, vin: String, identity: String) async -> PlannerChargerOutcome {
        guard let target = plannerChargers(for: vin).first(where: { $0.identity == identity }) else {
            return .notSent(reason: L10n.text("The chosen charger is not paired with this car alone."))
        }
        guard !command.isPending else { return .deferred }
        if kind == .pause, telemetry(for: target).status?.value == .unplugged,
           case .current = telemetry(for: target).freshness(now: dependencies.now()) {
            return .confirmed
        }
        dismissCommandResult()
        await send(kind, for: identity)

        let giveUp = ContinuousClock.now + .seconds(HomeChargerCommandTracker.confirmationWindow + 30)
        while pairing?.identity == identity, command.isPending, ContinuousClock.now < giveUp {
            do { try await Task.sleep(for: .milliseconds(250)) } catch { break }
        }
        guard pairing?.identity == identity else {
            return .uncertain(reason: L10n.text("The charger did not confirm the last command."))
        }
        switch command.phase {
        case .idle:
            return .deferred
        case .confirmed:
            return .confirmed
        case .rejected(_, let reason, _):
            return lastCommandMayHaveArrived ? .uncertain(reason: reason) : .notSent(reason: reason)
        case .sending, .awaitingCharger, .unconfirmed:
            return .uncertain(reason: L10n.text("The charger did not confirm the last command."))
        }
    }

    /// Reads back a charger before the planner moves to it: that it answers now, and whether a timer of
    /// its own is on. `nil` when either cannot be told.
    func plannerDestination(vin: String, identity: String) async -> PlanHandover.Destination? {
        guard let target = plannerChargers(for: vin).first(where: { $0.identity == identity }),
              case .current = telemetry(for: target).freshness(now: dependencies.now()) else { return nil }
        // Schedules can be read only from the charger that holds the live connection.
        guard pairing?.identity == identity else {
            return target.source == .nexBlue || target.source == .easee ? nil : .init(hasOwnSchedule: false)
        }
        do {
            switch target.source {
            case .nexBlue where target.canControlSchedule:
                return .init(hasOwnSchedule: try await readNexBlueSchedule().items.contains(where: \.enabled))
            case .easee:
                return .init(hasOwnSchedule: try await readEaseeNightSchedule()?.enabled == true)
            default:
                return .init(hasOwnSchedule: false)
            }
        } catch {
            return nil
        }
    }
}
