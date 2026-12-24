import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// History → lifetime: what a petrol car the reader describes would have cost over the same distance.
@MainActor
struct PetrolComparisonSection: View {
    let preferences: PreferencesStore
    let since: Date
    let distanceKm: Double
    /// Estimated cost of the energy charged over that distance.
    let chargingCost: Double

    @State private var litresText = ""
    @State private var priceText = ""
    @State private var litres = 0.0
    @State private var price = 0.0

    var body: some View {
        DisclosureGroup(L10n.text("Compare with a petrol car")) {
            VStack(alignment: .leading, spacing: 6) {
                field(L10n.text("Petrol car, litres per 100 km"), text: $litresText) {
                    litres = $0
                    preferences.petrolReferenceLitresPer100Km = $0
                }
                field(L10n.text("Petrol price per litre"), text: $priceText) {
                    price = $0
                    preferences.petrolReferencePricePerLitre = $0
                }
                if let comparison = PetrolComparison.build(
                    distanceKm: distanceKm, chargingCost: chargingCost, litresPer100Km: litres, pricePerLitre: price) {
                    KVRow(L10n.text("Petrol car, hypothetical"), money(comparison.petrolCost))
                    KVRow(L10n.text("Charging, estimated"), money(comparison.chargingCost))
                    KVRow(comparison.difference >= 0 ? L10n.text("Petrol would cost more") : L10n.text("Petrol would cost less"),
                          money(abs(comparison.difference)))
                }
                Text(L10n.format("Your own assumptions over %@ recorded since %@. This is not spending and is in no cost total.",
                                 Format.distance(km: Int(distanceKm.rounded()), unit: preferences.distanceUnit),
                                 Format.dateFormatter.string(from: since)))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.top, 4)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body, weight: .medium)
        .onAppear {
            litres = preferences.petrolReferenceLitresPer100Km
            price = preferences.petrolReferencePricePerLitre
            litresText = text(litres)
            priceText = text(price)
        }
    }

    private func money(_ amount: Double) -> String {
        Format.currency(amount, symbol: preferences.currencySymbol)
    }

    private func text(_ value: Double) -> String {
        value > 0 ? String(format: "%g", locale: L10n.displayLocale, value) : ""
    }

    private func field(_ title: String, text: Binding<String>, commit: @escaping (Double) -> Void) -> some View {
        HStack {
            Text(title).hisType(.body)
            Spacer()
            HisTextField("", text: Binding(get: { text.wrappedValue }, set: { value in
                text.wrappedValue = value
                commit(NumberParsing.decimal(from: value).flatMap { $0 > 0 && $0 <= 1_000 ? $0 : nil } ?? 0)
            }))
            .frame(width: 80)
            .multilineTextAlignment(.trailing)
            .controlSize(.small)
            .accessibilityLabel(title)
        }
    }
}
