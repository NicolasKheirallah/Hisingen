import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct SessionCurvePriceTests {
    @Test
    func pricesOutsideTheCurveAreNeitherDrawnNorScaled() {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let domain = start...start.addingTimeInterval(4 * 3_600)
        // Plugged in from two hours before the curve until far past it, with a price spike afterwards.
        let slots = (-2..<40).map { hour in
            let slotStart = start.addingTimeInterval(Double(hour) * 3_600 + 600)
            return HomePricePoint(start: slotStart, end: slotStart.addingTimeInterval(3_600),
                                  pricePerKwh: hour > 10 ? 9 : 2)
        }
        let visible = SessionCurveCharts.visibleSlots(slots, in: domain)
        let steps = SessionCurveCharts.priceSteps(visible, domain: domain)
        #expect(visible.count == 5)
        #expect(visible.allSatisfy { $0.pricePerKwh == 2 })
        #expect(steps.allSatisfy { domain.contains($0.0) })
        #expect(steps.first?.0 == domain.lowerBound)
        #expect(steps.last?.0 == domain.upperBound)
    }
}
