import Foundation
@testable import HisingenSupport

/// Why the last live connection ended.
enum LiveConnectionDrop: Equatable, Sendable {
    case unsupported
    case repeatedFailures
    case rateLimited
    case signIn
    case brief
}

/// What the live connection is doing, and why it is not open when it is not.
enum LiveConnectionStatus: Equatable, Sendable {
    case connected
    /// Turned off in Settings.
    case off
    /// This connection has no live updates at all.
    case notOffered
    case offline
    case macAsleep
    case signInRequired
    case carAsleep
    /// Nothing is happening that a live connection would show sooner.
    case notNeeded
    case dropped(LiveConnectionDrop, retryAt: Date?)
    case connecting

    struct Inputs {
        var isEnabled: Bool
        var isOffered: Bool
        var isConnected: Bool
        var networkAvailable: Bool
        var isMacAsleep: Bool
        var needsAuthorization: Bool
        var isCarAsleep: Bool
        /// The car is charging, or a command waits for its effect.
        var isWanted: Bool
        var drop: LiveConnectionDrop?
        var retryAt: Date?
    }

    init(_ inputs: Inputs) {
        if inputs.isConnected { self = .connected }
        else if !inputs.isOffered { self = .notOffered }
        else if !inputs.isEnabled { self = .off }
        else if inputs.isMacAsleep { self = .macAsleep }
        else if !inputs.networkAvailable { self = .offline }
        else if inputs.needsAuthorization { self = .signInRequired }
        else if !inputs.isWanted { self = inputs.isCarAsleep ? .carAsleep : .notNeeded }
        else if let drop = inputs.drop { self = .dropped(drop, retryAt: inputs.retryAt) }
        else { self = .connecting }
    }

    var title: String {
        switch self {
        case .connected: return L10n.text("Connected")
        case .off: return L10n.text("Off")
        case .notOffered: return L10n.text("Not available")
        case .offline: return L10n.text("Offline")
        case .macAsleep, .connecting: return L10n.text("Connecting")
        case .signInRequired: return L10n.text("Sign-in needed")
        case .carAsleep: return L10n.text("Car asleep")
        case .notNeeded: return L10n.text("Not needed now")
        case .dropped(.unsupported, _): return L10n.text("Not supported by the service")
        case .dropped(.repeatedFailures, _): return L10n.text("Paused after repeated drops")
        case .dropped: return L10n.text("Reconnecting")
        }
    }

    var explanation: String {
        switch self {
        case .connected: return L10n.text("New readings arrive as the car sends them.")
        case .off: return L10n.text("Live updates are turned off in Settings.")
        case .notOffered: return L10n.text("This connection has no live updates.")
        case .offline: return L10n.text("The Mac has no network connection. Live updates start again when it returns.")
        case .macAsleep, .connecting: return L10n.text("The live connection starts after the next update.")
        case .signInRequired: return L10n.text("The live service refused the sign-in. Sign in again to restore live updates.")
        case .carAsleep: return L10n.text("A sleeping car sends no new readings. Live updates start when it wakes and charges.")
        case .notNeeded: return L10n.text("Live updates run while the car charges or a command waits for confirmation.")
        case .dropped(.unsupported, _): return L10n.text("The service refused live updates for this car.")
        case .dropped(.repeatedFailures, _): return L10n.text("The live connection dropped several times in a row, so Hisingen waits before it tries again.")
        case .dropped(.rateLimited, _): return L10n.text("The service asked Hisingen to wait before it connects again.")
        case .dropped: return L10n.text("The live connection dropped. Hisingen is connecting again.")
        }
    }

    var retryAt: Date? {
        if case .dropped(_, let date) = self { return date }
        return nil
    }

    var needsAttention: Bool {
        switch self {
        case .signInRequired, .offline, .dropped(.repeatedFailures, _), .dropped(.unsupported, _): return true
        default: return false
        }
    }
}
