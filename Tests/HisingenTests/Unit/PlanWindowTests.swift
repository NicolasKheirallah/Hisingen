import Foundation
import Testing
@testable import Hisingen

@MainActor
struct PlanWindowTests {
    @Test
    func refreshRecoversAtProviderDeadlineWithoutWaitingForScheduledPoll() {
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        let deadline = now.addingTimeInterval(60)
        let snapshot = DiagnosticsSnapshot(
            lastSuccess: nil, lastError: nil, latency: nil, nextRefresh: now.addingTimeInterval(600),
            sessionValid: true, networkAvailable: true, refreshInProgress: false,
            rateLimitedUntil: deadline)
        let status = PanelRefreshStatus(diagnostics: snapshot)
        #expect(status.reason(at: now) != nil)
        #expect(status.reason(at: deadline) == nil)
        #expect(PanelRefreshStatus(signInRequired: true).reason(at: now) != nil)
        #expect(PanelRefreshStatus().reason(at: now) == nil)
        let offline = DiagnosticsSnapshot(
            lastSuccess: nil, lastError: nil, latency: nil, nextRefresh: nil,
            sessionValid: true, networkAvailable: false, refreshInProgress: false)
        #expect(PanelRefreshStatus(diagnostics: offline).reason(at: now) != nil)
    }

    @Test
    func overnightEndsFollowStockholmClock() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try #require(TimeZone(identifier: "Europe/Stockholm"))
        for (month, day, hours) in [(3, 28, 4), (10, 24, 6)] {
            let start = try #require(calendar.date(from: DateComponents(year: 2026, month: month, day: day, hour: 23)))
            let end = try #require(PlanDayTimeline.windowEnd(after: start, hour: 4, minute: 0, calendar: calendar))
            let window = DateInterval(start: start, end: end)
            #expect(PlanConflictWarning.covers(window, start: 23 * 60, end: 240, calendar: calendar))
            #expect(!PlanConflictWarning.covers(window, start: 23 * 60, end: 239, calendar: calendar))
            #expect(!PlanConflictWarning.covers(window, start: 23 * 60 + 1, end: 240, calendar: calendar))
            #expect(end.timeIntervalSince(start) == Double(hours * 3600))
            #expect(PlanDayTimeline.windowEnd(after: start, hour: nil, minute: nil, calendar: calendar) == nil)
            #expect(PlanDayTimeline.windowEnd(after: start, hour: 24, minute: 0, calendar: calendar) == nil)
        }
    }
}
