import Foundation
@testable import HisingenSupport

/// One action that runs when a reading of the car, or the electricity price, changes to a chosen state.
struct ConditionTrigger: Codable, Equatable, Identifiable, Sendable {
    enum Event: String, Codable, CaseIterable, Sendable {
        case batteryBelow, batteryAbove, pluggedIn, unplugged, priceBelow, priceAbove
        case chargingStarted, chargingStopped, unlocked

        var watchesBattery: Bool { self == .batteryBelow || self == .batteryAbove }
        var watchesPrice: Bool { self == .priceBelow || self == .priceAbove }
        /// Stored readings do not keep charging and lock changes, so a rehearsal cannot replay them.
        var isReplayable: Bool { self != .chargingStarted && self != .chargingStopped && self != .unlocked }
    }

    var id = UUID()
    var event: Event
    var batteryPercent = 30
    var pricePerKwh = 1.0
    /// The currency `pricePerKwh` was typed in. A price in any other currency never matches.
    var currency = "SEK"
    var command: RemoteCommand
    var routineID: UUID?
    var isEnabled = true
    /// `nil` applies to whichever car the reading came from. A price trigger needs a car when there
    /// is more than one.
    var targetVIN: String?
    /// What must also be true. Optional so triggers saved before this decode.
    var requirements: [ConditionRequirement]?

    var isRunnable: Bool { isEnabled && (routineID != nil || AutomationCommandPolicy.allows(command)) }

    func applies(to vin: String) -> Bool {
        guard let targetVIN, !targetVIN.isEmpty else { return true }
        return targetVIN.normalizedVIN == vin.normalizedVIN
    }

    /// Whether going from `old` to `new` is the change this trigger waits for. An unknown reading on
    /// either side is never a change.
    func fires(battery old: Double?, to new: Double?) -> Bool {
        guard let old, let new else { return false }
        let level = Double(batteryPercent)
        switch event {
        case .batteryBelow: return old >= level && new < level
        case .batteryAbove: return old < level && new >= level
        default: return false
        }
    }

    func fires(pluggedIn old: Bool?, to new: Bool?) -> Bool {
        guard let old, let new, old != new else { return false }
        return event == (new ? .pluggedIn : .unplugged)
    }

    func fires(charging old: Bool?, to new: Bool?) -> Bool {
        guard let old, let new, old != new else { return false }
        return event == (new ? .chargingStarted : .chargingStopped)
    }

    func fires(locked old: Bool?, to new: Bool?) -> Bool {
        event == .unlocked && old == true && new == false
    }

    /// Whether `price` meets the condition now, or `nil` for another kind of trigger.
    func isMet(price: Double) -> Bool? {
        switch event {
        case .priceBelow: return price < pricePerKwh
        case .priceAbove: return price > pricePerKwh
        default: return nil
        }
    }
}
