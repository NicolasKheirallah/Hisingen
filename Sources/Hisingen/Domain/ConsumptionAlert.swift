import Foundation

/// Says when recent driving used noticeably more energy than earlier driving in similar
/// temperatures. It names no cause, and stays quiet when there is nothing fair to compare with.
struct ConsumptionAlert: Equatable {
    static let minimumTrips = 5
    static let minimumDistanceKm = 100.0
    static let thresholdPercent = 15.0
    static let temperatureBandCelsius = 5.0

    let percentAbove: Double
    let recentKwhPer100Km: Double
    let earlierKwhPer100Km: Double
    let recentTripCount: Int
    let earlierTripCount: Int

    static func evaluate(_ trips: [TripHistoryEntry]) -> ConsumptionAlert? {
        let usable = trips.compactMap { trip -> (end: Date, km: Double, use: Double, celsius: Double)? in
            guard let use = trip.averageConsumption, HistoryInsights.efficiencyBounds.contains(use),
                  let celsius = trip.ambientTemperatureCelsius, celsius.isFinite, trip.distanceKm > 0 else { return nil }
            return (trip.endedAt, trip.distanceKm, use, celsius)
        }.sorted { $0.end > $1.end }

        // The newest trips, just enough of them to meet both minimums.
        var recentCount = 0
        var recentKm = 0.0
        while recentCount < usable.count, recentCount < minimumTrips || recentKm < minimumDistanceKm {
            recentKm += usable[recentCount].km
            recentCount += 1
        }
        guard recentCount >= minimumTrips, recentKm >= minimumDistanceKm else { return nil }
        let recent = usable.prefix(recentCount)
        let temperature = recent.reduce(0) { $0 + $1.celsius * $1.km } / recentKm
        let earlier = usable.dropFirst(recentCount).filter { abs($0.celsius - temperature) <= temperatureBandCelsius }
        let earlierKm = earlier.reduce(0) { $0 + $1.km }
        guard earlier.count >= minimumTrips, earlierKm >= minimumDistanceKm else { return nil }
        let now = recent.reduce(0) { $0 + $1.use * $1.km } / recentKm
        let before = earlier.reduce(0) { $0 + $1.use * $1.km } / earlierKm
        let percent = (now / before - 1) * 100
        guard percent >= thresholdPercent else { return nil }
        return ConsumptionAlert(percentAbove: percent, recentKwhPer100Km: now, earlierKwhPer100Km: before,
                                recentTripCount: recentCount, earlierTripCount: earlier.count)
    }
}
