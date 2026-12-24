import Foundation
@testable import HisingenSupport

/// One supplier contract to replay the same charging under. Grid fees and power-peak fees do not
/// depend on the supplier, so they are in neither side.
struct ReplayContract: Equatable, Sendable {
    enum Kind: String, CaseIterable, Sendable {
        case fixed, hourly, quarterHourly

        var needsMarketPrices: Bool { self != .fixed }
    }

    var kind = Kind.fixed
    var pricePerKwh = 0.0
    var markupOrePerKwh = 0.0
    var includesVAT = true
    var monthlyFee = 0.0
}

/// Recorded home charging priced under two contracts over the same days. A day that either side
/// cannot price in full is left out of both and listed.
struct TariffReplay: Equatable, Sendable {
    struct Usage: Sendable {
        var startedAt: Date
        var endedAt: Date
        var energyKwh: Double
        var samples: [HistoricalChargingSample]
    }

    struct Side: Equatable, Sendable {
        var energyCost = 0.0
        var fees = 0.0
        var total: Double { energyCost + fees }
    }

    var first = Side()
    var second = Side()
    var energyKwh = 0.0
    var coveredDays = 0
    var incompleteDays: [Date] = []

    private struct Segment {
        let start: Date
        let end: Date
        let kwh: Double
    }

    /// The days of `period` are compared, charged or not: a fee runs on the quiet ones too.
    /// `market` holds raw spot prices per kWh without VAT, as published.
    static func run(
        usage: [Usage], period: Range<Date>, first: ReplayContract, second: ReplayContract,
        market: [ElectricityPricePoint], calendar: Calendar
    ) -> TariffReplay {
        let quarter = market.sorted { $0.startDate < $1.startDate }
        let hourly = ElectricityPriceContract.hourly.settle(quarter, calendar: calendar)
        var days: [Date: [Segment]] = [:]
        for session in usage {
            for segment in segments(session, calendar: calendar) where period.contains(segment.start) {
                days[calendar.startOfDay(for: segment.start), default: []].append(segment)
            }
        }
        var result = TariffReplay()
        var day = calendar.startOfDay(for: period.lowerBound)
        while day < period.upperBound, let next = calendar.date(byAdding: .day, value: 1, to: day) {
            defer { day = next }
            let segments = days[day] ?? []
            guard let a = cost(segments, first, quarter: quarter, hourly: hourly),
                  let b = cost(segments, second, quarter: quarter, hourly: hourly) else {
                result.incompleteDays.append(day)
                continue
            }
            let share = 1 / Double(calendar.range(of: .day, in: .month, for: day)?.count ?? 30)
            result.first.energyCost += a
            result.second.energyCost += b
            result.first.fees += first.monthlyFee * share
            result.second.fees += second.monthlyFee * share
            result.energyKwh += segments.reduce(0) { $0 + $1.kwh }
            result.coveredDays += 1
        }
        return result
    }

    private static func cost(
        _ segments: [Segment], _ contract: ReplayContract,
        quarter: [ElectricityPricePoint], hourly: [ElectricityPricePoint]
    ) -> Double? {
        if contract.kind == .fixed { return segments.reduce(0) { $0 + $1.kwh * contract.pricePerKwh } }
        let prices = contract.kind == .hourly ? hourly : quarter
        let vat = contract.includesVAT ? ElectricityRatePolicy.vatMultiplier : 1
        var sum = 0.0
        for segment in segments where segment.kwh > 0 {
            let length = segment.end.timeIntervalSince(segment.start)
            var priced = 0.0
            for point in prices where point.endDate > segment.start && point.startDate < segment.end {
                let overlap = min(point.endDate, segment.end).timeIntervalSince(max(point.startDate, segment.start))
                priced += overlap
                sum += segment.kwh * overlap / length
                    * (point.sekPerKwh + contract.markupOrePerKwh / 100) * vat
            }
            guard priced >= length - 1 else { return nil }
        }
        return sum
    }

    /// The session's energy over its power readings, or evenly over its time without them, cut at
    /// midnight so each piece belongs to one day.
    private static func segments(_ session: Usage, calendar: Calendar) -> [Segment] {
        guard session.energyKwh > 0, session.endedAt > session.startedAt else { return [] }
        let ordered = session.samples.sorted { $0.timestamp < $1.timestamp }
        var weighted = zip(ordered, ordered.dropFirst()).compactMap { a, b -> Segment? in
            let length = b.timestamp.timeIntervalSince(a.timestamp)
            guard length > 0, length <= HistoryInsights.chargingCurveGapThreshold,
                  let p0 = a.powerKw, let p1 = b.powerKw, p0 + p1 > 0 else { return nil }
            return Segment(start: a.timestamp, end: b.timestamp, kwh: (p0 + p1) / 2 * length)
        }
        if weighted.isEmpty {
            weighted = [Segment(start: session.startedAt, end: session.endedAt,
                                kwh: session.endedAt.timeIntervalSince(session.startedAt))]
        }
        let total = weighted.reduce(0) { $0 + $1.kwh }
        return weighted.flatMap { piece -> [Segment] in
            let energy = session.energyKwh * piece.kwh / total
            let length = piece.end.timeIntervalSince(piece.start)
            var parts: [Segment] = []
            var from = piece.start
            while from < piece.end {
                let midnight = calendar.dateInterval(of: .day, for: from)?.end ?? piece.end
                let to = min(piece.end, max(midnight, from.addingTimeInterval(1)))
                parts.append(Segment(start: from, end: to, kwh: energy * to.timeIntervalSince(from) / length))
                from = to
            }
            return parts
        }
    }
}
