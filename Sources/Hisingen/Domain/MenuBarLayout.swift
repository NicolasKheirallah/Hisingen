import Foundation

/// One reading the menu bar can show in the reader's own arrangement.
enum MenuBarItem: String, CaseIterable, Codable, Sendable {
    case battery, range, chargeLimit = "charge-limit", timeLeft = "time-left", power

    /// Only meaningful while the car charges, so the idle list does not offer them.
    var needsCharging: Bool { self == .timeLeft || self == .power }
}

/// The reader's own menu bar text: one ordered list while the car rests and one while it charges.
struct MenuBarLayout: Codable, Equatable, Sendable {
    var idle: [MenuBarItem] = [.battery, .range]
    var charging: [MenuBarItem] = [.battery, .timeLeft]
    var showsLock = false
}
