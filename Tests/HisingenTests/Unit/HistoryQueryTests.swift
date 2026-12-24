import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("History questions")
struct HistoryQueryTests {
    private let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .current
        return calendar
    }()

    private var now: Date {
        calendar.date(from: DateComponents(year: 2025, month: 3, day: 15, hour: 12)) ?? .distantPast
    }

    private func parse(_ text: String) -> HistoryQuery {
        HistoryQuery.parse(text, now: now, calendar: calendar)
    }

    @Test
    func questionsChooseAFigureAndAPeriod() {
        #expect(parse("How far did I drive last month?").metric == .distance)
        #expect(parse("How far did I drive last month?").span == .lastMonth)
        #expect(parse("What did charging cost this year").metric == .cost)
        #expect(parse("How much did I charge in January?").metric == .energy)
        #expect(parse("How much did I charge in January?").span == .month(1, year: 2025))
        #expect(parse("trips in December").span == .month(12, year: 2024))
        #expect(parse("charging sessions 2023").metric == .charges)
        #expect(parse("charging sessions 2023").span == .year(2023))
    }

    @Test
    func whatIsNotUnderstoodStaysEmpty() {
        #expect(parse("what colour is my car").metric == nil)
        #expect(parse("how far did I drive").span == nil)
        #expect(parse("what was my average trip last month").unsupported)
        #expect(parse("cost of charging at home this year").unsupported)
        #expect(!parse("How many trips this week?").unsupported)
    }

    @Test
    func periodsFollowTheCalendar() {
        let last = HistoryQuery.Span.lastMonth.interval(now: now, calendar: calendar)
        #expect(calendar.dateComponents([.month, .day], from: last.start) == DateComponents(month: 2, day: 1))
        #expect(calendar.component(.month, from: last.end) == 3)
        let recent = HistoryQuery.Span.last30Days.interval(now: now, calendar: calendar)
        #expect(recent.duration == 30 * 86_400)
        #expect(recent.contains(now))
    }

    @Test
    func theAnswerListsTheRecordsBehindItsFigure() {
        let report = PeriodReportInput(
            vehicleName: "", vin: "YSMQUERY000000001",
            period: ReportPeriod(cadence: .monthly, start: now, end: now.addingTimeInterval(86_400)),
            trips: [], charges: [PeriodReportCharge(startedAt: now, energyKwh: 10, cost: 20),
                                 PeriodReportCharge(startedAt: now, energyKwh: 5, cost: nil)],
            maintenance: [], currencySymbol: "kr", distanceUnit: .kilometers, generatedAt: now,
            redacted: true)

        let cost = HistoryQueryAnswer(metric: .cost, report: report)
        #expect(cost.records.count == 2)
        #expect(cost.note != nil)
        #expect(HistoryQueryAnswer(metric: .distance, report: report).figure == L10n.text("Not reported"))
        #expect(HistoryQueryAnswer(metric: .charges, report: report).figure == "2")
    }
}
