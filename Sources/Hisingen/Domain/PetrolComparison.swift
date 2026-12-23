import Foundation

/// A petrol car the reader describes, over the distance this car's charging was recorded for. It is
/// a what-if: none of it is money spent, and it never enters a cost total.
struct PetrolComparison: Equatable, Sendable {
    var petrolCost: Double
    var chargingCost: Double
    var difference: Double { petrolCost - chargingCost }

    static func build(
        distanceKm: Double, chargingCost: Double, litresPer100Km: Double, pricePerLitre: Double
    ) -> PetrolComparison? {
        guard distanceKm > 0, chargingCost >= 0, litresPer100Km > 0, pricePerLitre > 0 else { return nil }
        return PetrolComparison(
            petrolCost: distanceKm / 100 * litresPer100Km * pricePerLitre, chargingCost: chargingCost)
    }
}
