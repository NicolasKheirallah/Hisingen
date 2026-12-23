import Foundation
@testable import HisingenSupport

/// What one kWh costs right now, split into the parts the reader enters or a supplier reports.
/// The lines always add up to ``total``.
struct PricePerKwhBreakdown: Equatable, Sendable {
    enum Part: Equatable, Sendable {
        case supplier, market, markup, otherCharges, vat, gridFee

        var title: String {
            switch self {
            case .supplier: return L10n.text("Tibber, taxes included")
            case .market: return L10n.text("Market price")
            case .markup: return L10n.text("Provider markup")
            case .otherCharges: return L10n.text("Energy tax and other charges")
            case .vat: return L10n.text("VAT")
            case .gridFee: return L10n.text("Grid fee")
            }
        }
    }

    struct Line: Equatable, Sendable {
        let part: Part
        let amount: Double
    }

    let lines: [Line]
    let total: Double

    /// Market price: VAT covers the energy, markup and other charges. The grid tariff is entered
    /// with VAT already in it, so it is added last.
    static func market(spot: ElectricityPricePoint, policy: ElectricityRatePolicy, gridTariff: GridTariff) -> Self {
        let markup = policy.markupOrePerKwh / 100
        let other = policy.otherChargesOrePerKwh / 100
        let beforeVAT = spot.sekPerKwh + markup + other
        let vat = policy.includesVAT ? beforeVAT * (ElectricityRatePolicy.vatMultiplier - 1) : 0
        let grid = gridTariff.averageFeePerKwh(from: spot.startDate, to: spot.endDate)
        let extras = [Line(part: .markup, amount: markup), Line(part: .otherCharges, amount: other),
                      Line(part: .vat, amount: vat), Line(part: .gridFee, amount: grid)]
        return Self(lines: [Line(part: .market, amount: spot.sekPerKwh)] + extras.filter { $0.amount != 0 },
                    total: policy.retailPrice(for: spot, gridTariff: gridTariff))
    }

    /// Tibber's own price, with the grid fee taken back out when the series already carries it.
    static func supplier(slot: ElectricityPricePoint, includedGridTariff: GridTariff?) -> Self {
        let grid = slot.gridSekPerKwh ?? includedGridTariff?.averageFeePerKwh(from: slot.startDate, to: slot.endDate) ?? 0
        let lines = [Line(part: .supplier, amount: slot.sekPerKwh - grid)]
            + (grid == 0 ? [] : [Line(part: .gridFee, amount: grid)])
        return Self(lines: lines, total: slot.sekPerKwh)
    }
}
