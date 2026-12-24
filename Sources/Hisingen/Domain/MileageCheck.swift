import Foundation
@testable import HisingenSupport

/// What a tax office would question in a mileage log, found before the file leaves the Mac.
enum MileageCheck {
    struct Issue: Equatable, Identifiable, Sendable {
        enum Kind: Equatable, Sendable {
            case missingReason
            case overlap(other: TripHistoryEntry)
            /// The next trip does not start where the previous one ended. Positive kilometres were
            /// driven but not logged; negative means the odometer runs backwards.
            case odometerGap(previous: TripHistoryEntry, km: Double)
            case odometerMismatch(odometerKm: Double)
        }

        let kind: Kind
        /// The trip to open.
        let trip: TripHistoryEntry

        /// Stable while the finding is unchanged, so an acknowledged one that later differs returns.
        var id: String {
            switch kind {
            case .missingReason: "reason|\(trip.id)"
            case .overlap(let other): "overlap|\(trip.id)|\(other.id)"
            case .odometerGap(let previous, let km): "gap|\(trip.id)|\(previous.id)|\(Int(km.rounded()))"
            case .odometerMismatch(let km): "mismatch|\(trip.id)|\(Int(km.rounded()))|\(Int(trip.distanceKm.rounded()))"
            }
        }
    }

    /// Odometers are whole kilometres in most readings, so a step of one is rounding.
    static let toleranceKm = 1.0
    static let overlapTolerance: TimeInterval = 60

    /// `lines` is every trip of the period, private ones too, because they explain the odometer.
    /// Only findings that touch a trip in `exported` are returned.
    static func issues(lines: [MileageLogExport.Line], exported: Set<String>) -> [Issue] {
        let sorted = lines.sorted { ($0.trip.startedAt, $0.trip.id) < ($1.trip.startedAt, $1.trip.id) }
        var issues: [Issue] = []
        var previous: MileageLogExport.Line?
        for (index, line) in sorted.enumerated() {
            let trip = line.trip
            let included = exported.contains(trip.id)
            if included, line.purpose == .business, line.details.note.isEmpty {
                issues.append(Issue(kind: .missingReason, trip: trip))
            }
            for other in sorted[(index + 1)...] {
                guard other.trip.startedAt < trip.endedAt.addingTimeInterval(-overlapTolerance) else { break }
                if included || exported.contains(other.trip.id), !isCountedOnce(trip, other.trip) {
                    issues.append(Issue(kind: .overlap(other: trip), trip: other.trip))
                }
            }
            if included, trip.isLogged, let start = line.startOdometerKm, let end = line.endOdometerKm,
               abs((end - start) - trip.distanceKm) > max(toleranceKm, trip.distanceKm * 0.02) {
                issues.append(Issue(kind: .odometerMismatch(odometerKm: end - start), trip: trip))
            }
            // An overlapping trip says nothing about what was driven between two others.
            if let last = previous, trip.startedAt < last.trip.endedAt.addingTimeInterval(-overlapTolerance) {
                continue
            }
            if let last = previous, included || exported.contains(last.trip.id),
               let end = last.endOdometerKm, let start = line.startOdometerKm, abs(start - end) > toleranceKm {
                issues.append(Issue(kind: .odometerGap(previous: last.trip, km: start - end), trip: trip))
            }
            previous = line
        }
        return issues
    }

    /// A logged trip driven inside a detected one has its distance taken off that trip, so the two
    /// sharing their time counts nothing twice.
    private static func isCountedOnce(_ a: TripHistoryEntry, _ b: TripHistoryEntry) -> Bool {
        guard a.isLogged != b.isLogged else { return false }
        let (logged, detected) = a.isLogged ? (a, b) : (b, a)
        let middle = logged.startedAt.addingTimeInterval(logged.duration / 2)
        return detected.startedAt <= middle && middle <= detected.endedAt
    }
}
