import Foundation

struct AnnualOwnershipCost: Identifiable, Sendable {
    enum Kind: String, CaseIterable, Sendable {
        case charging, fuel, maintenance, depreciation

        var title: String {
            switch self {
            case .charging: L10n.text("Charging")
            case .fuel: L10n.text("Fuel")
            case .maintenance: L10n.text("Maintenance")
            case .depreciation: L10n.text("Depreciation")
            }
        }
    }

    let year: Int
    var id: Int { year }
    var distanceKm: Double?
    var chargingEnergyKwh: Double?
    var missingCosts = 0
    private(set) var costs: [String: [Kind: Double]] = [:]

    mutating func add(_ amount: Double?, kind: Kind, currency: String?) {
        guard let amount, amount.isFinite, let code = Self.currencyCode(currency) else {
            missingCosts += 1
            return
        }
        costs[code, default: [:]][kind, default: 0] += amount
    }

    static func currencyCode(_ raw: String?) -> String? {
        guard let value = raw?.trimmingCharacters(in: .whitespacesAndNewlines) else { return nil }
        switch value {
        case "€": return "EUR"
        case "£": return "GBP"
        default:
            let code = value.uppercased()
            return Locale.commonISOCurrencyCodes.contains(code) ? code : nil
        }
    }
}
