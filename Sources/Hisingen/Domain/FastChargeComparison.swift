import Foundation

/// Two fast charges set side by side, only over the charge levels both of them passed through.
enum FastChargeComparison {
    static let fastPeakKw = 25.0
    static let bandWidth = 10

    struct Band: Equatable, Identifiable {
        let lowerPercent: Int
        let currentKw: Double
        let previousKw: Double
        var id: Int { lowerPercent }
    }

    static func bands(current: [HistoryInsights.ChargingCurvePoint],
                      previous: [HistoryInsights.ChargingCurvePoint]) -> [Band] {
        func average(_ curve: [HistoryInsights.ChargingCurvePoint]) -> [Int: Double] {
            let powered = curve.filter { ($0.powerKw ?? 0) > 0 && (0..<100).contains($0.soc) }
            return Dictionary(grouping: powered) { Int($0.soc) / bandWidth * bandWidth }
                .mapValues { points in points.reduce(0) { $0 + ($1.powerKw ?? 0) } / Double(points.count) }
        }
        let now = average(current)
        let before = average(previous)
        return now.keys.filter { before[$0] != nil }.sorted().map {
            Band(lowerPercent: $0, currentKw: now[$0]!, previousKw: before[$0]!)
        }
    }
}
