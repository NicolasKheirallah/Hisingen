import Foundation
@testable import HisingenSupport

/// The one device that receives the Charging Planner's commands for a vehicle.
///
/// The reader picks it. Hisingen never moves a plan to the other device by itself: after an
/// unanswered command, a second one to the other device could leave both of them charging.
enum PlannerExecutor: Equatable, Hashable, Sendable {
    case vehicle
    /// `HomeChargingPairing.identity`, which names the charger and the vehicle together.
    case charger(identity: String)

    private static let chargerPrefix = "charger:"

    var storageValue: String {
        switch self {
        case .vehicle: return "vehicle"
        case .charger(let identity): return Self.chargerPrefix + identity
        }
    }

    init?(storageValue: String) {
        if storageValue == "vehicle" {
            self = .vehicle
        } else if storageValue.hasPrefix(Self.chargerPrefix), storageValue.count > Self.chargerPrefix.count {
            self = .charger(identity: String(storageValue.dropFirst(Self.chargerPrefix.count)))
        } else {
            return nil
        }
    }
}

/// What is known after the planner asked a charger to start or pause.
enum PlannerChargerOutcome: Equatable, Sendable {
    /// A reading from the charger, taken after the command, matches it.
    case confirmed
    /// Another command is running. Nothing was sent.
    case deferred
    /// Nothing reached the charger, or it refused.
    case notSent(reason: String)
    /// The command may have reached the charger. Nothing else may be sent in its place.
    case uncertain(reason: String)
}
