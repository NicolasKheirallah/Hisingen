import Foundation
@testable import HisingenSupport

/// What charging when it did cost, against a simulated charge of the same energy at the same power
/// that starts the moment the car was plugged in. Only sessions where both can be worked out count.
enum ChargingSavings {
    /// Raw market sums in SEK, without markup or VAT, so the reader's current rates apply on display.
    struct Sums: Codable, Equatable, Sendable {
        var sessions = 0
        var energyKwh = 0.0
        var spotSek = 0.0
        var immediateSpotSek = 0.0

        mutating func add(_ other: Sums) {
            sessions += other.sessions
            energyKwh += other.energyKwh
            spotSek += other.spotSek
            immediateSpotSek += other.immediateSpotSek
        }
    }

    struct Period: Equatable, Sendable, Identifiable {
        /// "2026-03" for a month, "2026" for a year, empty for everything.
        let id: String
        let compared: Int
        let homeSessions: Int
        let actual: Double
        let immediate: Double
        var saved: Double { immediate - actual }
    }

    struct Summary: Equatable, Sendable {
        var lifetime: Period?
        var years: [Period] = []
        var months: [Period] = []
    }

    /// The SEK spot cost of drawing `energyKwh` at `powerKw` from `pluggedIn`. Nil unless the whole
    /// charge fits before the cable came out and every part of it has a price.
    static func immediateSpotCost(
        pluggedIn: Date, unplugged: Date, energyKwh: Double, powerKw: Double, prices: [ElectricityPricePoint]
    ) -> Double? {
        guard energyKwh > 0, powerKw > 0 else { return nil }
        let end = pluggedIn.addingTimeInterval(energyKwh / powerKw * 3_600)
        guard end <= unplugged else { return nil }
        var cursor = pluggedIn
        var cost = 0.0
        for point in prices.sorted(by: { $0.startDate < $1.startDate }) where point.endDate > cursor {
            guard point.startDate <= cursor else { return nil }
            let stop = min(point.endDate, end)
            cost += powerKw * stop.timeIntervalSince(cursor) / 3_600 * point.sekPerKwh
            cursor = stop
            if cursor >= end { return cost }
        }
        return nil
    }

    /// Mean power while the car was actually drawing, the limit the simulated charge keeps.
    static func drawingPowerKw(_ samples: [HistoricalChargingSample]) -> Double? {
        let ordered = samples.sorted { $0.timestamp < $1.timestamp }
        var energy = 0.0
        var seconds = 0.0
        for (first, second) in zip(ordered, ordered.dropFirst()) {
            let length = second.timestamp.timeIntervalSince(first.timestamp)
            guard length > 0, length <= HistoryInsights.chargingCurveGapThreshold,
                  let p0 = first.powerKw, let p1 = second.powerKw, p0 > 0, p1 > 0 else { continue }
            energy += (p0 + p1) / 2 * length
            seconds += length
        }
        return seconds > 0 ? energy / seconds : nil
    }

    /// The month under way is left out: it is not complete yet.
    static func summary(
        months: [String: (sums: Sums, homeSessions: Int)], currentMonth: String, policy: ElectricityRatePolicy
    ) -> Summary {
        guard policy.isAutomatic else { return Summary() }
        func period(_ id: String, _ entries: [(sums: Sums, homeSessions: Int)]) -> Period? {
            var sums = Sums()
            for entry in entries { sums.add(entry.sums) }
            guard sums.sessions > 0 else { return nil }
            return Period(
                id: id, compared: sums.sessions, homeSessions: entries.reduce(0) { $0 + $1.homeSessions },
                actual: policy.retailCost(spotCost: sums.spotSek, energyKwh: sums.energyKwh),
                immediate: policy.retailCost(spotCost: sums.immediateSpotSek, energyKwh: sums.energyKwh))
        }
        let complete = months.filter { $0.key < currentMonth }
        let years = Dictionary(grouping: complete, by: { String($0.key.prefix(4)) })
        return Summary(
            lifetime: period("", complete.map(\.value)),
            years: years.compactMap { period($0.key, $0.value.map(\.value)) }.sorted { $0.id > $1.id },
            months: complete.compactMap { period($0.key, [$0.value]) }.sorted { $0.id > $1.id })
    }
}
