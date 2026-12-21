import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
@Suite("Energy shortcuts")
struct EnergyShortcutsTests {
    private let now = Date(timeIntervalSince1970: 1_797_800_400)

    /// Hourly prices from now: 5, 4, 1, 1, 5, 0.5, 0.5, 5.
    private var prices: [ElectricityPricePoint] {
        [5, 4, 1, 1, 5, 0.5, 0.5, 5].enumerated().map { hour, price in
            let start = now.addingTimeInterval(Double(hour) * 3_600)
            return ElectricityPricePoint(startDate: start, endDate: start.addingTimeInterval(3_600), sekPerKwh: price)
        }
    }

    @Test("The cheapest stretch is found, and an earlier finish picks another")
    func cheapestStretch() throws {
        let free = try EnergyShortcuts.cheapestWindow(prices: prices, hours: 2, finishBy: nil, now: now)
        #expect(free.start == now.addingTimeInterval(5 * 3_600))
        #expect(free.duration == 7_200)
        let early = try EnergyShortcuts.cheapestWindow(prices: prices, hours: 2, finishBy: now.addingTimeInterval(4 * 3_600), now: now)
        #expect(early.start == now.addingTimeInterval(2 * 3_600))
    }

    @Test("Missing prices and a stretch that does not fit are errors, never a guess")
    func noAnswer() {
        #expect(throws: EnergyShortcutError.noPrices) {
            try EnergyShortcuts.cheapestWindow(prices: [], hours: 2, finishBy: nil, now: now)
        }
        #expect(throws: EnergyShortcutError.noPrices) {
            try EnergyShortcuts.cheapestWindow(prices: prices, hours: 2, finishBy: nil, now: now.addingTimeInterval(86_400))
        }
        #expect(throws: EnergyShortcutError.noWindow) {
            try EnergyShortcuts.cheapestWindow(prices: prices, hours: 12, finishBy: nil, now: now)
        }
        #expect(throws: EnergyShortcutError.noWindow) {
            try EnergyShortcuts.cheapestWindow(prices: prices, hours: 3, finishBy: now.addingTimeInterval(3_600), now: now)
        }
    }
}
