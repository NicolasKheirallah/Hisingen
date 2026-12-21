import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct InterfaceControlsTests {
    @Test func aFilterRowKeepsTheChosenItemOutOfMore() {
        let values = [1, 2, 3, 4, 5]
        let split = UnderlineSegments<Int>.split(values, selection: 5, showing: 3)
        #expect(split.shown == [1, 2, 5])
        #expect(split.overflow == [3, 4])
        #expect(UnderlineSegments<Int>.split(values, selection: 2, showing: 5).overflow.isEmpty)
    }

    @Test func theTextSizeIsStoredAndUnknownValuesFallBack() throws {
        let suite = "HisingenTextSizeTests.\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PreferencesStore(defaults: defaults)
        #expect(store.textSize == .standard)
        store.textSize = .larger
        #expect(store.textSize == .larger)
        defaults.set(999, forKey: PreferencesStore.textSizeKey)
        #expect(store.textSize == .standard)
    }

    @Test func aMarketPriceBreakdownAddsUpToTheBill() {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let spot = ElectricityPricePoint(startDate: start, endDate: start.addingTimeInterval(3_600), sekPerKwh: 0.50)
        let policy = ElectricityRatePolicy(mode: .automatic, provider: .other, contract: .hourly,
                                           markupOrePerKwh: 8, otherChargesOrePerKwh: 44, includesVAT: true)
        let result = PricePerKwhBreakdown.market(spot: spot, policy: policy, gridTariff: .flat(orePerKwh: 30))
        #expect(result.lines.map(\.part) == [.market, .markup, .otherCharges, .vat, .gridFee])
        #expect(abs(result.lines.reduce(0) { $0 + $1.amount } - result.total) < 0.000_001)
        // (0.50 + 0.08 + 0.44) with 25% VAT, then the grid fee, which already includes it.
        #expect(abs(result.total - 1.575) < 0.000_001)
    }

    @Test func aSupplierPriceNamesTheGridFeeItAlreadyCarries() {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let slot = ElectricityPricePoint(startDate: start, endDate: start.addingTimeInterval(3_600), sekPerKwh: 1.30)
        let split = PricePerKwhBreakdown.supplier(slot: slot, includedGridTariff: .flat(orePerKwh: 30))
        #expect(split.lines.map(\.part) == [.supplier, .gridFee])
        #expect(abs(split.lines[0].amount - 1.0) < 0.000_001)
        #expect(split.total == 1.30)
        #expect(PricePerKwhBreakdown.supplier(slot: slot, includedGridTariff: nil).lines.count == 1)
    }
}
