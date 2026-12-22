import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct ChargeLevelChartTests {
    private let day = Date(timeIntervalSince1970: 1_800_057_600)
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        return calendar
    }

    private func charge(_ id: String, hour: Double, _ from: Double, _ to: Double) -> EnergyTrace.Charge {
        let start = calendar.startOfDay(for: day).addingTimeInterval(hour * 3_600)
        return .init(id: id, start: start, end: start.addingTimeInterval(1_800), from: from, to: to)
    }

    @Test func automaticFollowsTheLengthOfThePeriod() {
        #expect(ChargeLevelChartStyle.automatic.resolved(forDays: 30) == .dailyBars)
        #expect(ChargeLevelChartStyle.automatic.resolved(forDays: 90) == .habits)
        #expect(ChargeLevelChartStyle.timeline.resolved(forDays: 365) == .timeline)
    }

    @Test func overlappingChargesOnOneDaySitSideBySide() {
        let bars = EnergyTrace.dayBars([charge("a", hour: 1, 20, 60), charge("b", hour: 3, 60, 90),
                                        charge("c", hour: 9, 45, 80), charge("d", hour: 30, 45, 80)], calendar: calendar)
        #expect(bars.map(\.lane) == [0, 0, 1, 0])
        #expect(bars.map(\.lanes) == [2, 2, 2, 1])
    }

    @Test func timelineLeavesAGapWhereAChargeWentUnrecorded() {
        let drives = EnergyTrace.drives([charge("a", hour: 1, 20, 60), charge("b", hour: 5, 40, 80),
                                         charge("c", hour: 9, 95, 100)])
        #expect(drives.map(\.from.id) == ["a"])
    }

    @Test func habitsCountEveryChargeOnceAtEachEnd() {
        let counts = EnergyTrace.habits([charge("a", hour: 1, 0, 20), charge("b", hour: 2, 19.9, 100),
                                         charge("c", hour: 3, 80, 90)])
        #expect(counts.starts == [2, 0, 0, 0, 1])
        #expect(counts.ends == [0, 1, 0, 0, 2])
    }

    @MainActor
    @Test func theChoiceIsSavedAndMovesWithASettingsExport() throws {
        let source = ScopedPreferences(label: "ChargeChartSource"), target = ScopedPreferences(label: "ChargeChartTarget")
        #expect(source.store.chargeLevelChartStyle == .automatic)
        source.store.chargeLevelChartStyle = .perCharge
        try target.store.importSettingsPropertyList(source.store.exportSettingsPropertyList())
        #expect(target.store.chargeLevelChartStyle == .perCharge)
    }
}
