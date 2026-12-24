import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Fuel and electricity of a plug-in hybrid over matched months.
@MainActor
struct HybridCostSection: View {
    let preferences: PreferencesStore
    let costs: HybridCosts

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(L10n.text("Fuel and electricity")).hisType(.body, weight: .semibold)
            if costs.months > 0 {
                KVRow(L10n.text("Months compared"), String(costs.months))
                KVRow(L10n.text("Distance"), distance(costs.distanceKm))
                KVRow(L10n.text("Electricity"),
                      "\(Format.energyKwh(costs.electricityKwh)) · \(money(costs.electricityCost))")
                KVRow(L10n.text("Fuel"),
                      "\(Format.fuelVolume(liters: costs.litres, unit: preferences.fuelVolumeUnit)) · \(money(costs.fuelCost))")
                if let perKm = costs.costPerKm {
                    let unit = preferences.distanceUnit == .miles ? 160.9344 : 100
                    KVRow(preferences.distanceUnit == .miles ? L10n.text("Both per 100 mi") : L10n.text("Both per 100 km"),
                          money(perKm * unit))
                }
            }
            if costs.unknownFuelMonths > 0 {
                note(L10n.format("Months left out with no fill-up, so fuel use is unknown: %d, covering %@.",
                                 costs.unknownFuelMonths, distance(costs.unknownFuelDistanceKm)))
            }
            note(L10n.text("Whole months only. Fuel counts in the month it was bought, and distance is not split into electric and fuel driving."))
        }
    }

    private func distance(_ km: Double) -> String {
        Format.distance(km: Int(km.rounded()), unit: preferences.distanceUnit)
    }

    private func money(_ amount: Double) -> String {
        Format.currency(amount, symbol: preferences.currencySymbol)
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
