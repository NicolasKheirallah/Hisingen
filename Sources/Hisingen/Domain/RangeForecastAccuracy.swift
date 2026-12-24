import Foundation

/// A range estimate as it was shown, kept to compare with what the car then used.
struct SavedRangeEstimate: Codable, Equatable, Sendable {
    var departure: Date
    var temperatureCelsius: Double
    var kwhPer100Km: Double
}

/// How far saved estimates were from the trips that followed them.
struct RangeForecastAccuracy: Equatable, Sendable {
    /// Groups smaller than this are hidden.
    static let minimumSamples = 3
    static let matchWindow: TimeInterval = 2 * 3_600

    struct Group: Equatable, Identifiable, Sendable {
        /// Lower edge of the 5 degree temperature band.
        let temperature: Int
        /// 0 under 10 km, 1 from 10 to 30 km, 2 over 30 km.
        let distanceBand: Int
        let samples: Int
        /// Positive means the car used more than estimated.
        let meanErrorPercent: Double

        var id: String { "\(temperature)/\(distanceBand)" }
    }

    let groups: [Group]
    let matched: Int
    let saved: Int
    let suppressed: Int

    static func compare(_ estimates: [SavedRangeEstimate], trips: [TripHistoryEntry]) -> RangeForecastAccuracy {
        var errors: [String: (temperature: Int, band: Int, values: [Double])] = [:]
        var used: Set<String> = []
        var matched = 0
        for estimate in estimates.sorted(by: { $0.departure < $1.departure }) where estimate.kwhPer100Km > 0 {
            let trip = trips
                .filter { !used.contains($0.id) && ($0.averageConsumption ?? 0) > 0 && !$0.isReconciledGap
                    && abs($0.startedAt.timeIntervalSince(estimate.departure)) <= matchWindow }
                .min { abs($0.startedAt.timeIntervalSince(estimate.departure))
                    < abs($1.startedAt.timeIntervalSince(estimate.departure)) }
            guard let trip, let actual = trip.averageConsumption else { continue }
            used.insert(trip.id)
            matched += 1
            let temperature = Int((estimate.temperatureCelsius / 5).rounded(.down)) * 5
            let band = trip.distanceKm < 10 ? 0 : (trip.distanceKm <= 30 ? 1 : 2)
            errors["\(temperature)/\(band)", default: (temperature, band, [])].values
                .append((actual / estimate.kwhPer100Km - 1) * 100)
        }
        let groups = errors.values
            .filter { $0.values.count >= minimumSamples }
            .map { Group(temperature: $0.temperature, distanceBand: $0.band, samples: $0.values.count,
                         meanErrorPercent: $0.values.reduce(0, +) / Double($0.values.count)) }
            .sorted { ($0.temperature, $0.distanceBand) < ($1.temperature, $1.distanceBand) }
        return RangeForecastAccuracy(groups: groups, matched: matched, saved: estimates.count,
                                     suppressed: errors.values.filter { $0.values.count < minimumSamples }.count)
    }
}
