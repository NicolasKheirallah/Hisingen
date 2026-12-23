import Foundation

/// How long the battery sat low, mid and high, counting only stretches that were observed.
struct ChargeBandTime: Equatable {
    static let lowBelow = 20.0
    static let highAbove = 80.0
    /// The log writes a reading at least every half hour while the app runs.
    static let longestGap: TimeInterval = 3_600
    static let minimumObserved: TimeInterval = 86_400

    let low: TimeInterval
    let middle: TimeInterval
    let high: TimeInterval
    /// First reading to last, gaps included.
    let span: TimeInterval

    var observed: TimeInterval { low + middle + high }
    var coverage: Double { span > 0 ? observed / span : 0 }

    /// `nil` with less than a day of observed time.
    init?(readings: [(date: Date, percent: Double)]) {
        let sorted = readings.filter { (0...100).contains($0.percent) }.sorted { $0.date < $1.date }
        guard let first = sorted.first, let last = sorted.last else { return nil }
        var low = 0.0, middle = 0.0, high = 0.0
        for (from, to) in zip(sorted, sorted.dropFirst()) {
            let duration = to.date.timeIntervalSince(from.date)
            guard duration > 0, duration <= Self.longestGap else { continue }
            if from.percent < Self.lowBelow {
                low += duration
            } else if from.percent > Self.highAbove {
                high += duration
            } else {
                middle += duration
            }
        }
        guard low + middle + high >= Self.minimumObserved else { return nil }
        self.low = low
        self.middle = middle
        self.high = high
        span = last.date.timeIntervalSince(first.date)
    }
}
