import Foundation

/// Energy for one trip from a counter the car reports or a figure the car's own export carried.
/// A lifetime or period average is never put in its place.
enum TripEnergy: Equatable, Sendable {
    /// From the car's energy-since-charge counter around the trip.
    case measured(kwh: Double)
    /// From the Journey Log export of this trip.
    case imported(kwh: Double)
    case noReadings
    case counterReset
    case chargedBetween

    /// The longest a counter reading may sit from the trip's start or end.
    static let tolerance: TimeInterval = 30 * 60

    struct Sample: Equatable, Sendable {
        let date: Date
        let wattHours: Double
    }

    static func of(_ trip: TripHistoryEntry, importedConsumption: Double?, samples: [Sample],
                   charging: [ClosedRange<Date>]) -> TripEnergy {
        if let importedConsumption, importedConsumption > 0 {
            return .imported(kwh: importedConsumption * trip.distanceKm / 100)
        }
        let ordered = samples.sorted { $0.date < $1.date }
        guard let before = ordered.last(where: { $0.date <= trip.startedAt }),
              trip.startedAt.timeIntervalSince(before.date) <= tolerance,
              let after = ordered.first(where: { $0.date >= trip.endedAt }),
              after.date.timeIntervalSince(trip.endedAt) <= tolerance else { return .noReadings }
        if charging.contains(where: { $0.lowerBound <= after.date && $0.upperBound >= before.date }) {
            return .chargedBetween
        }
        let span = ordered.filter { $0.date >= before.date && $0.date <= after.date }
        guard zip(span, span.dropFirst()).allSatisfy({ $0.wattHours <= $1.wattHours }) else { return .counterReset }
        return .measured(kwh: (after.wattHours - before.wattHours) / 1_000)
    }
}
