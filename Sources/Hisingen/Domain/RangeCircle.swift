import Foundation

/// How far the car's own range estimate reaches in a straight line once a reserve is kept back.
/// Roads are longer than straight lines, so the reachable area is smaller than this circle.
enum RangeCircle {
    static let defaultReservePercent = 10

    /// `nil` without a positive range and charge, or when the charge is at or below the reserve.
    static func radiusKm(rangeKm: Double?, batteryPercent: Double?, reservePercent: Int) -> Double? {
        guard let rangeKm, let batteryPercent, rangeKm.isFinite, batteryPercent.isFinite,
              rangeKm > 0, batteryPercent > 0, batteryPercent <= 100 else { return nil }
        let reserve = Double(min(max(reservePercent, 0), 100))
        guard batteryPercent > reserve else { return nil }
        return rangeKm * (batteryPercent - reserve) / batteryPercent
    }
}
