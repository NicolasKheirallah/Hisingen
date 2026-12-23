import Foundation
@testable import HisingenSupport

/// One plotted point as a keyboard or VoiceOver reader meets it.
struct ChartReading: Equatable, Sendable {
    let date: Date
    let value: Double?
    /// The date, value and unit, as the chart's own callout words them.
    let text: String
}

/// How often a chart should have a reading, which decides what counts as a missing interval.
enum ChartSpacing: Equatable, Sendable {
    /// Buckets of a fixed width, such as days or price slots.
    case every(TimeInterval)
    /// Telemetry: the typical distance between readings, taken from the data.
    case irregular
    /// Events such as fill-ups or charges, where time between them is not missing data.
    case events
}

/// Moves a selection through a chart in chronological order.
struct ChartNavigator: Equatable, Sendable {
    let readings: [ChartReading]
    /// Indices of the first reading after a missing interval.
    let gaps: [Int]
    /// Indices of local highs that are also above the average.
    let peaks: [Int]

    init(_ unordered: [ChartReading], spacing: ChartSpacing) {
        let readings = unordered.sorted { $0.date < $1.date }
        self.readings = readings
        gaps = Self.gapIndices(readings.map(\.date), spacing: spacing)
        peaks = Self.peakIndices(readings.map(\.value))
    }

    static func gapIndices(_ dates: [Date], spacing: ChartSpacing) -> [Int] {
        guard dates.count > 1 else { return [] }
        let steps = zip(dates, dates.dropFirst()).map { $1.timeIntervalSince($0) }
        let limit: TimeInterval
        switch spacing {
        case .events: return []
        case .every(let width): limit = width * 1.5
        case .irregular:
            guard steps.count > 1 else { return [] }
            limit = steps.sorted()[steps.count / 2] * 3
        }
        return steps.enumerated().filter { $0.element > limit && limit > 0 }.map { $0.offset + 1 }
    }

    static func peakIndices(_ values: [Double?]) -> [Int] {
        let known = values.enumerated().compactMap { index, value in value.map { (index: index, value: $0) } }
        guard known.count > 2 else { return [] }
        let average = known.reduce(0) { $0 + $1.value } / Double(known.count)
        var peaks: [Int] = []
        var rising = true
        for position in known.indices {
            let value = known[position].value
            if position > 0 {
                let previous = known[position - 1].value
                if value > previous { rising = true } else if value < previous { rising = false }
            }
            // A plateau counts once, at its first reading.
            guard rising, value > average, position == 0 || known[position - 1].value < value else { continue }
            let next = known[position...].first { $0.value != value }
            if next.map({ $0.value < value }) ?? true { peaks.append(known[position].index) }
        }
        return peaks
    }

    func nearest(to date: Date) -> Int? {
        readings.indices.min {
            abs(readings[$0].date.timeIntervalSince(date)) < abs(readings[$1].date.timeIntervalSince(date))
        }
    }

    /// One reading earlier or later. With nothing selected, forward starts at the oldest.
    func step(from current: Int?, forward: Bool) -> Int? {
        guard !readings.isEmpty else { return nil }
        guard let current else { return forward ? 0 : readings.count - 1 }
        return min(max(current + (forward ? 1 : -1), 0), readings.count - 1)
    }

    /// The next of `marks` after `current`, or nil when there is none in that direction.
    func jump(to marks: [Int], from current: Int?, forward: Bool) -> Int? {
        if forward { return marks.first { $0 > (current ?? -1) } }
        return marks.last { $0 < (current ?? readings.count) }
    }

    /// Value and date, then what the reading is and where it came from.
    func announcement(at index: Int, source: String) -> String {
        guard readings.indices.contains(index) else { return "" }
        var parts = [readings[index].text]
        if peaks.contains(index) { parts.append(L10n.text("Peak")) }
        if gaps.contains(index) {
            parts.append(L10n.format("No readings for %@ before this one",
                                     Self.span(readings[index].date.timeIntervalSince(readings[index - 1].date))))
        }
        parts.append(L10n.format("Source: %@", source))
        return parts.joined(separator: ". ") + "."
    }

    static func span(_ interval: TimeInterval) -> String {
        let formatter = DateComponentsFormatter()
        var calendar = Calendar.current
        calendar.locale = L10n.displayLocale
        formatter.calendar = calendar
        formatter.unitsStyle = .full
        formatter.maximumUnitCount = 2
        formatter.allowedUnits = [.day, .hour, .minute]
        return formatter.string(from: max(interval, 60)) ?? ""
    }
}
