import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Chart keyboard navigation")
struct ChartNavigationTests {
    private let start = Date(timeIntervalSince1970: 1_700_000_000)

    private func readings(_ days: [(Double, Double?)]) -> [ChartReading] {
        days.map { day, value in
            ChartReading(date: start.addingTimeInterval(day * 86_400), value: value, text: "day \(Int(day))")
        }
    }

    @Test
    func readingsAreSteppedInChronologicalOrderAndStopAtTheEnds() {
        let navigator = ChartNavigator(readings([(2, 1), (0, 1), (1, 1)]), spacing: .every(86_400))
        #expect(navigator.readings.map(\.text) == ["day 0", "day 1", "day 2"])
        #expect(navigator.step(from: nil, forward: true) == 0)
        #expect(navigator.step(from: nil, forward: false) == 2)
        #expect(navigator.step(from: 2, forward: true) == 2)
        #expect(navigator.step(from: 0, forward: false) == 0)
        #expect(navigator.nearest(to: start.addingTimeInterval(80_000)) == 1)
    }

    @Test
    func missingIntervalsFollowTheChartsSpacing() {
        let values: [(Double, Double?)] = [(0, 1), (1, 1), (2, 1), (5, 1), (6, 1), (8, 1)]
        #expect(ChartNavigator(readings(values), spacing: .every(86_400)).gaps == [3, 5])
        // Telemetry has no fixed rate, so only a step far beyond the typical one counts.
        #expect(ChartNavigator(readings(values), spacing: .irregular).gaps == [])
        #expect(ChartNavigator(readings([(0, 1), (1, 1), (2, 1), (12, 1)]), spacing: .irregular).gaps == [3])
        #expect(ChartNavigator(readings(values), spacing: .events).gaps == [])
    }

    @Test
    func peaksAreLocalHighsAboveTheAverageAndAPlateauCountsOnce() {
        #expect(ChartNavigator.peakIndices([1, 9, 9, 1, 2, 1, 8]) == [1, 6])
        #expect(ChartNavigator.peakIndices([5, 5, 5]) == [])
        #expect(ChartNavigator.peakIndices([1, nil, 4, nil, 1]) == [2])
        // Rising through a plateau is not a peak.
        #expect(ChartNavigator.peakIndices([1, 6, 6, 9, 1]) == [3])
    }

    @Test
    func jumpingStopsWhenNothingIsLeftInThatDirection() {
        let navigator = ChartNavigator(readings([(0, 1), (1, 9), (2, 1), (3, 9), (4, 1)]), spacing: .every(86_400))
        #expect(navigator.jump(to: navigator.peaks, from: nil, forward: true) == 1)
        #expect(navigator.jump(to: navigator.peaks, from: 1, forward: true) == 3)
        #expect(navigator.jump(to: navigator.peaks, from: 3, forward: true) == nil)
        #expect(navigator.jump(to: navigator.peaks, from: nil, forward: false) == 3)
    }

    @Test
    func theAnnouncementCarriesValuePeakGapAndSource() {
        let navigator = ChartNavigator(readings([(0, 1), (1, 1), (4, 9), (5, 1)]), spacing: .every(86_400))
        let spoken = navigator.announcement(at: 2, source: "Test source")
        #expect(spoken.hasPrefix("day 4"))
        #expect(spoken.contains(L10n.text("Peak")))
        #expect(spoken.contains(ChartNavigator.span(3 * 86_400)))
        #expect(spoken.contains("Test source"))
        #expect(navigator.announcement(at: 9, source: "x").isEmpty)
    }
}
