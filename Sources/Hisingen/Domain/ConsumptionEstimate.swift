import Foundation

/// Consumption worked out from readings Hisingen stored, for the trips and charge cycles the car
/// gives no figure for. Every value from here is an estimate and is labelled as one where it is shown.
enum ConsumptionEstimate {
    /// Under this a rounding step in the energy counter moves the answer too far.
    static let minimumDistanceKm = 2.0
    /// Charge level is stored in whole points, so a smaller drop is mostly rounding.
    static let minimumPercentageDrop = 4.0
    /// The reading that closes a trip can arrive with the poll after it.
    static let slack: TimeInterval = 90
    /// A charge cycle shorter than this says more about the last errand than about the car.
    static let minimumCycleKm = 10.0

    // MARK: Trips

    /// Fills in consumption for the trips without one. The car's energy counter since the last charge
    /// comes first, because it is in watt-hours; the drop in charge level is the fallback.
    static func fill(_ trips: [TripHistoryEntry], energy: [VehicleMetricRecord],
                     levels: [VehicleMetricRecord], capacityKwh: Double) -> [TripHistoryEntry] {
        guard !energy.isEmpty || !levels.isEmpty else { return trips }
        return trips.map { trip in
            guard trip.averageConsumption == nil, !trip.isReconciledGap, trip.distanceKm >= minimumDistanceKm,
                  let kwh = energyFromCounter(trip, energy) ?? energyFromLevel(trip, levels, capacityKwh: capacityKwh)
            else { return trip }
            let consumption = kwh / trip.distanceKm * 100
            guard HistoryInsights.efficiencyBounds.contains(consumption) else { return trip }
            var filled = trip
            filled.averageConsumption = consumption
            filled.consumptionIsEstimated = true
            return filled
        }
    }

    private static func energyFromCounter(_ trip: TripHistoryEntry, _ samples: [VehicleMetricRecord]) -> Double? {
        guard let window = window(samples, trip), let first = window.first?.value, let last = window.last?.value,
              last > first, isMonotonic(window, ascending: true) else { return nil }
        return (last - first) / 1_000
    }

    private static func energyFromLevel(_ trip: TripHistoryEntry, _ samples: [VehicleMetricRecord],
                                        capacityKwh: Double) -> Double? {
        guard capacityKwh > 0, let window = window(samples, trip),
              !window.dropFirst().contains(where: { $0.text == "plugged" }),
              let first = window.first?.value, let last = window.last?.value,
              first - last >= minimumPercentageDrop, isMonotonic(window, ascending: false) else { return nil }
        return (first - last) / 100 * capacityKwh
    }

    /// The reading in force when the trip began, through the last one it produced. Readings are stored
    /// when they change, so an old opening reading still held at departure.
    private static func window(_ samples: [VehicleMetricRecord], _ trip: TripHistoryEntry) -> ArraySlice<VehicleMetricRecord>? {
        let opening = lastIndex(samples, notAfter: trip.startedAt.addingTimeInterval(slack))
        let closing = lastIndex(samples, notAfter: trip.endedAt.addingTimeInterval(slack))
        guard let opening, let closing, closing > opening else { return nil }
        return samples[opening...closing]
    }

    /// `samples` is oldest first.
    private static func lastIndex(_ samples: [VehicleMetricRecord], notAfter date: Date) -> Int? {
        var low = 0, high = samples.count
        while low < high {
            let middle = (low + high) / 2
            if samples[middle].timestamp <= date { low = middle + 1 } else { high = middle }
        }
        return low > 0 ? low - 1 : nil
    }

    /// A counter that fell or a level that rose means a charge inside the window.
    private static func isMonotonic(_ window: ArraySlice<VehicleMetricRecord>, ascending: Bool) -> Bool {
        let values = window.compactMap(\.value)
        guard values.count == window.count else { return false }
        return zip(values, values.dropFirst()).allSatisfy { ascending ? $1 >= $0 : $1 <= $0 }
    }

    // MARK: Between charges

    /// One point per charge cycle, oldest first: what the car used from one charge to the next. The
    /// car's own since-charge average is used where it was stored, and its energy counter over the
    /// odometer distance otherwise.
    static func betweenCharges(sessions: [HistoricalChargingSession], reported: [VehicleMetricRecord],
                               energy: [VehicleMetricRecord],
                               odometer: [HistoryInsights.OdometerPoint]) -> [HistoryInsights.EfficiencyPoint] {
        let charges = sessions.compactMap { session in session.endedAt.map { (start: session.startedAt, end: $0) } }
            .sorted { $0.start < $1.start }
        guard !charges.isEmpty else { return [] }
        let odometer = odometer.sorted { $0.timestamp < $1.timestamp }
        return charges.indices.compactMap { index in
            let start = charges[index].end
            let end = index + 1 < charges.count ? charges[index + 1].start : Date.distantFuture
            guard start < end else { return nil }
            func inside(_ record: VehicleMetricRecord) -> Bool { record.timestamp > start && record.timestamp <= end }
            func distance(until date: Date) -> Double? {
                guard let from = odometer.last(where: { $0.timestamp <= start.addingTimeInterval(slack) })
                        ?? odometer.first(where: { $0.timestamp > start }),
                      let to = odometer.last(where: { $0.timestamp <= date.addingTimeInterval(slack) }),
                      to.odometerKm > from.odometerKm else { return nil }
                return to.odometerKm - from.odometerKm
            }
            if let last = reported.last(where: inside), let value = last.value,
               HistoryInsights.efficiencyBounds.contains(value),
               let km = distance(until: last.timestamp), km >= minimumCycleKm {
                return .init(id: last.id, timestamp: last.timestamp, kwhPer100Km: value, distanceKm: km)
            }
            // The first reading of a cycle can still be the finished one's total, so the counter must
            // have climbed inside the cycle rather than only be present in it.
            let samples = energy.filter(inside)
            guard let last = samples.last, let total = last.value, let first = samples.first?.value, total > first,
                  let km = distance(until: last.timestamp), km >= minimumCycleKm else { return nil }
            let value = total / 1_000 / km * 100
            guard HistoryInsights.efficiencyBounds.contains(value) else { return nil }
            return .init(id: last.id, timestamp: last.timestamp, kwhPer100Km: value, distanceKm: km)
        }
    }
}
