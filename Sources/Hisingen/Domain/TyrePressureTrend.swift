import Foundation

/// Reads stored tyre-pressure samples for a slow leak: one tyre losing pressure steadily while
/// the other three hold still. A leak in one tyre moves that tyre alone, while a cold snap or a
/// refill moves all four, so the stable-others condition is what separates the two.
enum TyrePressureTrend {
    struct SlowLeak: Equatable, Sendable {
        let position: TyrePosition
        let dropKilopascals: Double
        let span: TimeInterval
    }

    /// Fewer samples than this for the suspect tyre and the reading is too thin to act on.
    static let minimumSamples = 6
    static let minimumDrop: Double = 10
    static let minimumSpan: TimeInterval = 2 * 86_400
    /// How far each of the other three tyres may move across the window.
    static let stableChange: Double = 4
    /// The trailing window the rule looks at, ending at the newest sample.
    static let window: TimeInterval = 7 * 86_400

    /// The first tyre, in position order, that fits the slow-leak pattern in the trailing window.
    /// The other three must each have at least two samples in the window, so a tyre that went
    /// silent cannot count as stable.
    static func slowLeak(in records: [TyrePressureRecord]) -> SlowLeak? {
        guard records.count >= minimumSamples, let latest = records.map(\.timestamp).max() else { return nil }
        let windowStart = latest.addingTimeInterval(-window)
        let recent = records.filter { $0.timestamp >= windowStart }
        let series = Dictionary(grouping: recent, by: \.position)
            .mapValues { $0.sorted { $0.timestamp < $1.timestamp } }

        for position in TyrePosition.allCases {
            guard let samples = series[position], samples.count >= minimumSamples,
                  let first = samples.first, let last = samples.last else { continue }
            let span = last.timestamp.timeIntervalSince(first.timestamp)
            let drop = first.kilopascals - last.kilopascals
            guard span >= minimumSpan, drop >= minimumDrop else { continue }

            let othersStable = TyrePosition.allCases.filter { $0 != position }.allSatisfy { other in
                guard let otherSamples = series[other], otherSamples.count >= 2,
                      let otherFirst = otherSamples.first, let otherLast = otherSamples.last else { return false }
                return abs(otherLast.kilopascals - otherFirst.kilopascals) < stableChange
            }
            if othersStable {
                return SlowLeak(position: position, dropKilopascals: drop, span: span)
            }
        }
        return nil
    }

    /// The gap to the other tyres, as a share of their pressure, that the projection counts towards.
    static let projectionGap = 0.2
    static let projectionHorizonDays = 60.0

    /// Days until the leaking tyre is `projectionGap` below the other three at its recent rate.
    /// Only readings where all four wheels reported together are compared, which cancels out the
    /// temperature. `nil` when the two halves of the window disagree about the rate.
    static func projectedDays(for position: TyrePosition, in records: [TyrePressureRecord]) -> Int? {
        guard let latest = records.map(\.timestamp).max() else { return nil }
        let recent = records.filter { $0.timestamp >= latest.addingTimeInterval(-window) }
        let readings = Dictionary(grouping: recent) { Int($0.timestamp.timeIntervalSince1970 / 60) }
        var gaps: [(x: Double, y: Double)] = []
        var reference = 0.0
        for (minute, wheels) in readings.sorted(by: { $0.key < $1.key }) {
            let pressures = Dictionary(wheels.map { ($0.position, $0.kilopascals) }, uniquingKeysWith: { first, _ in first })
            guard pressures.count == TyrePosition.allCases.count, let own = pressures[position],
                  let others = Statistics.median(pressures.filter { $0.key != position }.map(\.value)) else { continue }
            gaps.append((Double(minute) / 1_440, others - own))
            reference = others
        }
        guard gaps.count >= minimumSamples, let current = gaps.last?.y,
              let slope = Statistics.theilSenSlope(gaps), slope > 0 else { return nil }
        let half = gaps.count / 2
        guard let early = Statistics.theilSenSlope(Array(gaps.prefix(half))),
              let late = Statistics.theilSenSlope(Array(gaps.suffix(half))),
              early > 0, late > 0, max(early, late) <= 2 * min(early, late) else { return nil }
        let days = (reference * projectionGap - current) / slope
        guard days >= 1, days <= projectionHorizonDays else { return nil }
        return Int(days.rounded())
    }
}
