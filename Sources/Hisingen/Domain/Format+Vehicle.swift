import Foundation
@testable import HisingenSupport

extension Format {
    static func icon(for data: VehicleState?, includeConnection: Bool = true) -> String {
        guard let data else { return "car" }
        if data.powertrain.isCombustionOnly {
            return "fuelpump.fill"
        }
        if data.powertrain.isHybrid {
            if includeConnection, data.isCharging { return "bolt.car.fill" }
            if data.fuelSystem.isEngineRunning == true { return "engine.combustion.fill" }
            return "bolt.and.leaf.fill"
        }
        if includeConnection, data.isCharging { return "bolt.car.fill" }
        if includeConnection, data.isPluggedIn == true { return "bolt.car" }
        return "car"
    }

    /// A crisp SF Symbol for the security state. Keeping this separate from the menu-bar
    /// text lets AppKit render a real template image instead of a tiny, ambiguous emoji.
    static func lockStatusSymbol(for data: VehicleState?) -> String? {
        guard let isLocked = data?.exteriorStatus?.isLocked else { return nil }
        return isLocked ? "lock.fill" : "lock.open.fill"
    }

    static func scheduleText(_ schedule: VehicleSchedule) -> String {
        guard let hour = schedule.startHour, let minute = schedule.startMinute else { return L10n.text("Active") }
        let start = clockTime(hour: hour, minute: minute)
        let window: String
        if let endHour = schedule.endHour, let endMinute = schedule.endMinute {
            window = "\(start)–\(clockTime(hour: endHour, minute: endMinute))"
        } else { window = start }
        guard !schedule.weekdays.isEmpty else { return window }
        return "\(schedule.weekdays.map(\.shortName).joined(separator: ", ")) · \(window)"
    }
}
