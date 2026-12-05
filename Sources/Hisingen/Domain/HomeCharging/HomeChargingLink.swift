import Foundation

/// The state of the Home Assistant connection, as the home-charging card reads it.
enum HomeChargingLink: Equatable, Sendable {
    case notConfigured
    case connecting
    case live
    case reconnecting
    case unreachable(String)
    case unauthorized
}
