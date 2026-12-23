import Foundation
@testable import HisingenSupport

/// The reader's correction to an inferred trip. Anchored on reading times rather than trip ids,
/// so it still applies after the trips are inferred again.
struct TripCorrection: Equatable, Identifiable, Sendable {
    enum Kind: String, Sendable {
        case split
        /// Adjacent legs shown as one trip.
        case join
    }

    let id: String
    let vin: String
    let kind: Kind
    /// A split cuts at `from`; a join covers the legs starting between `from` and `to`.
    let from: Date
    let to: Date
    let createdAt: Date

    /// A stretch between two joined legs in which no trip was recorded.
    struct Gap: Equatable, Sendable {
        let start: Date
        let end: Date
        /// Odometer movement no leg accounts for. It is shown, never added to the distance.
        let unrecordedKm: Double?
    }

    /// What a trip on screen owes to a correction.
    struct Mark: Equatable, Sendable {
        let correctionID: String
        let kind: Kind
        var gaps: [Gap] = []
    }

    struct SplitPoint: Equatable, Identifiable, Sendable {
        let at: Date
        let distanceBeforeKm: Double
        let distanceAfterKm: Double
        /// Time until the next reading; a long one is where the car most likely stood.
        let pause: TimeInterval

        var id: Date { at }
    }

    struct Result: Equatable, Sendable {
        /// Newest first, as trip segmentation returns them.
        var trips: [TripHistoryEntry]
        var marks: [String: Mark]
    }

    /// Applies the corrections oldest first. One whose readings are gone does nothing.
    /// `records` must be in ascending timestamp order.
    static func apply(_ corrections: [TripCorrection], to trips: [TripHistoryEntry],
                      records: [HistoricalTelemetryRecord]) -> Result {
        var result = Result(trips: trips.sorted { $0.startedAt < $1.startedAt }, marks: [:])
        for correction in corrections.sorted(by: { $0.createdAt < $1.createdAt }) {
            switch correction.kind {
            case .split: split(correction, in: &result, records: records)
            case .join: join(correction, in: &result, records: records)
            }
        }
        result.trips.sort { $0.endedAt > $1.endedAt }
        return result
    }

    /// The readings inside a trip where both sides would still be a trip.
    static func splitPoints(of trip: TripHistoryEntry, records: [HistoricalTelemetryRecord]) -> [SplitPoint] {
        guard !trip.isReconciledGap, !trip.isLogged else { return [] }
        let inside = records.filter { $0.timestamp >= trip.startedAt && $0.timestamp <= trip.endedAt }
        guard inside.count > 2 else { return [] }
        return (1..<(inside.count - 1)).compactMap { index in
            let before = distance(of: Array(inside[0...index]), limitedTo: trip.distanceKm)
            let after = trip.distanceKm - before
            guard before >= TripSegmentation.minimumDistanceKm, after >= TripSegmentation.minimumDistanceKm,
                  inside[index].timestamp > trip.startedAt, inside[index].timestamp < trip.endedAt else { return nil }
            return SplitPoint(at: inside[index].timestamp, distanceBeforeKm: before, distanceAfterKm: after,
                              pause: inside[index + 1].timestamp.timeIntervalSince(inside[index].timestamp))
        }
    }

    private static func distance(of records: [HistoricalTelemetryRecord], limitedTo total: Double) -> Double {
        let trips = TripSegmentation.trips(from: records, vin: records.first?.vin ?? "",
                                           limit: records.count, includeReconciledGaps: true)
        return min(total, trips.reduce(0) { $0 + $1.distanceKm })
    }

    private static func split(_ correction: TripCorrection, in result: inout Result,
                              records: [HistoricalTelemetryRecord]) {
        guard let index = result.trips.firstIndex(where: {
            $0.startedAt < correction.from && correction.from < $0.endedAt && !$0.isReconciledGap
        }) else { return }
        let trip = result.trips[index]
        guard let cut = records.first(where: { $0.timestamp == correction.from }),
              let point = splitPoints(of: trip, records: records).first(where: { $0.at == cut.timestamp }),
              let ends = recordIDs(trip.id) else { return }
        let first = TripHistoryEntry(
            id: "\(ends.first)-\(cut.id)-split", vin: trip.vin, startedAt: trip.startedAt, endedAt: cut.timestamp,
            distanceKm: point.distanceBeforeKm, averageConsumption: trip.averageConsumption,
            ambientTemperatureCelsius: trip.ambientTemperatureCelsius,
            startLatitude: trip.startLatitude, startLongitude: trip.startLongitude,
            endLatitude: cut.latitude, endLongitude: cut.longitude)
        let second = TripHistoryEntry(
            id: "\(cut.id)-\(ends.last)-split", vin: trip.vin, startedAt: cut.timestamp, endedAt: trip.endedAt,
            distanceKm: point.distanceAfterKm, averageConsumption: trip.averageConsumption,
            ambientTemperatureCelsius: trip.ambientTemperatureCelsius,
            startLatitude: cut.latitude, startLongitude: cut.longitude,
            endLatitude: trip.endLatitude, endLongitude: trip.endLongitude)
        result.trips.replaceSubrange(index...index, with: [first, second])
        result.marks[trip.id] = nil
        let mark = Mark(correctionID: correction.id, kind: .split)
        result.marks[first.id] = mark
        result.marks[second.id] = mark
    }

    private static func join(_ correction: TripCorrection, in result: inout Result,
                             records: [HistoricalTelemetryRecord]) {
        let legs = result.trips.filter { $0.startedAt >= correction.from && $0.startedAt <= correction.to }
        guard legs.count > 1, let first = legs.first, let last = legs.last,
              let start = recordIDs(first.id), let end = recordIDs(last.id),
              let index = result.trips.firstIndex(of: first) else { return }
        let temperatures = legs.compactMap(\.ambientTemperatureCelsius)
        var gaps = legs.flatMap { result.marks[$0.id]?.gaps ?? [] }
        for (previous, next) in zip(legs, legs.dropFirst()) where next.startedAt > previous.endedAt {
            let left = records.first { $0.timestamp == previous.endedAt }?.odometerKm
            let resumed = records.first { $0.timestamp == next.startedAt }?.odometerKm
            let moved = left.flatMap { from in resumed.map { $0 - from } }
            gaps.append(Gap(start: previous.endedAt, end: next.startedAt,
                            unrecordedKm: moved.flatMap { $0 >= TripSegmentation.minimumDistanceKm ? $0 : nil }))
        }
        let trip = TripHistoryEntry(
            id: "\(start.first)-\(end.last)-joined", vin: first.vin,
            startedAt: first.startedAt, endedAt: last.endedAt,
            distanceKm: legs.reduce(0) { $0 + $1.distanceKm },
            averageConsumption: nil,
            ambientTemperatureCelsius: temperatures.isEmpty ? nil : temperatures.reduce(0, +) / Double(temperatures.count),
            startLatitude: first.startLatitude, startLongitude: first.startLongitude,
            endLatitude: last.endLatitude, endLongitude: last.endLongitude,
            isReconciledGap: legs.allSatisfy(\.isReconciledGap))
        for leg in legs { result.marks[leg.id] = nil }
        result.trips.removeSubrange(index..<(index + legs.count))
        result.trips.insert(trip, at: index)
        result.marks[trip.id] = Mark(correctionID: correction.id, kind: .join,
                                     gaps: gaps.sorted { $0.start < $1.start })
    }

    /// The first and last reading of a trip, from its id.
    private static func recordIDs(_ id: String) -> (first: Substring, last: Substring)? {
        let parts = id.split(separator: "-")
        guard parts.count >= 2 else { return nil }
        return (parts[0], parts[1])
    }

    // MARK: - Notes and classifications

    /// What a trip made of `sources` (in driving order) says.
    static func combine(_ sources: [TripDetails]) -> TripDetails {
        var notes: [String] = []
        for note in sources.flatMap({ $0.note.components(separatedBy: "; ") }) where !note.isEmpty {
            if !notes.contains(note) { notes.append(note) }
        }
        return TripDetails(startPlace: sources.first?.startPlace ?? "", endPlace: sources.last?.endPlace ?? "",
                           note: notes.joined(separator: "; "))
    }

    /// Kept when every classified source agrees; a mix is left for the reader to decide.
    static func combine(_ purposes: [TripPurpose]) -> TripPurpose? {
        Set(purposes).count == 1 ? purposes.first : nil
    }
}
