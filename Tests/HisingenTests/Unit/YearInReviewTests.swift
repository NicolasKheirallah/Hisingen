import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Year in review")
struct YearInReviewTests {
    private let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .current
        return calendar
    }()

    private func date(_ month: Int, _ day: Int = 10) -> Date {
        calendar.date(from: DateComponents(year: 2025, month: month, day: day)) ?? .distantPast
    }

    private func report(_ month: Int, distance: Double?, cost: Double?) -> PeriodReportInput {
        let period = ReportCadence.monthly.period(containing: date(month), calendar: calendar)
        return PeriodReportInput(
            vehicleName: "Secret Name", vin: "YSMYEARINREVIEW01", period: period,
            trips: distance.map {
                [PeriodReportTrip(endedAt: date(month), distanceKm: $0, energyKwh: nil, cost: nil, priceUsedFallback: false)]
            } ?? [],
            charges: distance == nil ? [] : [PeriodReportCharge(startedAt: date(month), energyKwh: 20, cost: cost)],
            maintenance: [], currencySymbol: "kr", distanceUnit: .kilometers, generatedAt: date(12),
            redacted: true)
    }

    @Test
    func onlyStartedMonthsAreAsked() {
        #expect(YearInReview.months(of: 2025, now: date(3), calendar: calendar).count == 3)
        #expect(YearInReview.months(of: 2025, now: date(12, 31), calendar: calendar).count == 12)
        #expect(YearInReview.months(of: 2026, now: date(12, 31), calendar: calendar).isEmpty)
    }

    @Test
    func totalsCoverageAndMissingMonthsAreStatedWithoutIdentity() {
        let review = YearInReview(year: 2025, months: [
            report(1, distance: 100, cost: 50), report(2, distance: nil, cost: nil), report(3, distance: 300, cost: nil),
        ])
        #expect(review.distanceKm == 400)
        #expect(review.trips == 2)
        #expect(review.charges == 2)
        #expect(review.chargingCost == 50)
        #expect(review.chargesWithCost == 1)
        #expect(review.missingMonths == [report(2, distance: nil, cost: nil).period.start])
        #expect(review.furthestMonth?.distanceKm == 300)
        let text = review.text()
        #expect(!text.contains("Secret Name"))
        #expect(!text.contains("YSMYEARINREVIEW01"))
        #expect(text.contains(L10n.format("Cost known for %d of %d charges.", 1, 2)))
    }
}
