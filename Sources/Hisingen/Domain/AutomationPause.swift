import Foundation
@testable import HisingenSupport

/// A stretch of time in which automation rules do not run. The rules keep their own switches, so a
/// rule that was off before the pause is still off after it.
struct AutomationPause: Codable, Equatable, Sendable {
    var from: Date
    var until: Date

    func contains(_ date: Date) -> Bool { from <= date && date < until }
}

/// The pause for every car and the pauses for single cars.
struct AutomationPauses: Equatable, Sendable {
    var all: AutomationPause?
    /// Keyed by normalized VIN.
    var vehicles: [String: AutomationPause] = [:]

    /// The pause that holds at `date`: the one that ends last when both apply.
    func active(for vin: String?, at date: Date) -> AutomationPause? {
        [all, vin.flatMap { vehicles[$0.normalizedVIN] }]
            .compactMap { $0 }
            .filter { $0.contains(date) }
            .max { $0.until < $1.until }
    }

    /// Whether a rule that was due at `due` must be skipped now. An occurrence that fell inside a
    /// pause stays skipped after the pause ends, so waking the Mac does not run it late.
    func skips(vin: String?, due: Date, now: Date) -> Bool {
        active(for: vin, at: due) != nil || active(for: vin, at: now) != nil
    }
}
