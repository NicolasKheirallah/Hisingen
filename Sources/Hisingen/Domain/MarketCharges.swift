import Foundation
@testable import HisingenSupport

/// What the reader adds to a bare ENTSO-E market price, per kWh in the price's currency. Each part is
/// listed on its own, and VAT is never added to an amount entered with VAT already in it.
struct MarketCharges: Codable, Equatable, Sendable {
    var markup = 0.0
    var energyTax = 0.0
    var gridFee = 0.0
    var vatPercent = 0.0
    var gridFeeIncludesVAT = false

    var isEmpty: Bool { markup == 0 && energyTax == 0 && gridFee == 0 && vatPercent == 0 }

    /// Lines that add up to the total.
    func breakdown(market: Double) -> PricePerKwhBreakdown {
        let taxed = market + markup + energyTax + (gridFeeIncludesVAT ? 0 : gridFee)
        let vat = taxed * vatPercent / 100
        let lines: [PricePerKwhBreakdown.Line] = [
            .init(part: .markup, amount: markup), .init(part: .otherCharges, amount: energyTax),
            .init(part: .gridFee, amount: gridFee), .init(part: .vat, amount: vat),
        ]
        return PricePerKwhBreakdown(
            lines: [.init(part: .market, amount: market)] + lines.filter { $0.amount != 0 },
            total: market + markup + energyTax + gridFee + vat)
    }

    func apply(to points: [ElectricityPricePoint]) -> [ElectricityPricePoint] {
        guard !isEmpty else { return points }
        return points.map {
            ElectricityPricePoint(startDate: $0.startDate, endDate: $0.endDate,
                                  sekPerKwh: breakdown(market: $0.sekPerKwh).total)
        }
    }
}
