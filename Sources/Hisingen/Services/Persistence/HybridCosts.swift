import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Fuel and electricity over the same whole months. A month without a fill-up has unknown fuel use
/// and is counted apart, never as zero. Distance is not divided between the two.
struct HybridCosts: Equatable, Sendable {
    var months = 0
    var distanceKm = 0.0
    var electricityKwh = 0.0
    var electricityCost = 0.0
    var litres = 0.0
    var fuelCost = 0.0
    var unknownFuelMonths = 0
    var unknownFuelDistanceKm = 0.0

    var costPerKm: Double? {
        distanceKm > 0 ? (electricityCost + fuelCost) / distanceKm : nil
    }

    static func build(
        months totals: [String: MonthlyVehicleTotals], fills: [VehicleDatabase.FuelEntry],
        currency: String, now: Date = Date()
    ) -> HybridCosts {
        var result = HybridCosts()
        guard let own = chargingCurrency(currency),
              let first = totals.values.compactMap(\.distanceSince).min() else { return result }
        // The month recording began and the month under way are only partly covered.
        let partial = [MonthlyVehicleTotals.monthKey(first), MonthlyVehicleTotals.monthKey(now)]
        let filled = Dictionary(grouping: fills) { MonthlyVehicleTotals.monthKey($0.date) }
        for (key, month) in totals where !partial.contains(key) && month.distanceKm > 0 {
            // Charging without a price, or priced in another currency, cannot be added to fuel.
            let matching = month.costs.filter { chargingCurrency($0.key) == own }
            guard matching.count == month.costs.count, month.energyKwh <= 0 || !matching.isEmpty else { continue }
            guard let entries = filled[key], entries.allSatisfy({ $0.pricePerLiter > 0 }) else {
                result.unknownFuelMonths += 1
                result.unknownFuelDistanceKm += month.distanceKm
                continue
            }
            result.months += 1
            result.distanceKm += month.distanceKm
            result.electricityKwh += month.energyKwh
            result.electricityCost += matching.values.reduce(0, +)
            result.litres += entries.reduce(0) { $0 + $1.liters }
            result.fuelCost += entries.reduce(0) { $0 + $1.liters * $1.pricePerLiter }
        }
        return result
    }
}
