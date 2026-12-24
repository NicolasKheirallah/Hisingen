import Foundation
@testable import HisingenSupport

/// A trip the reader typed in or imported, as opposed to one detected from telemetry.
struct LoggedTrip: Equatable, Identifiable, Sendable {
    enum Source: String, Sendable {
        case manual
        case journeyLog = "journey_log"
    }

    static let idPrefix = "logged-"

    let id: String
    let vin: String
    let startedAt: Date
    let endedAt: Date
    let distanceKm: Double
    var startOdometerKm: Double?
    var endOdometerKm: Double?
    var averageConsumption: Double?
    var startLatitude: Double?
    var startLongitude: Double?
    var endLatitude: Double?
    var endLongitude: Double?
    var source: Source = .manual

    /// The same journey imported twice gets the same id, so the second import adds nothing.
    static func importID(startedAt: Date, distanceKm: Double) -> String {
        "\(idPrefix)import-\(Int(startedAt.timeIntervalSince1970))-\(Int((distanceKm * 10).rounded()))"
    }

    var entry: TripHistoryEntry { entry(ambientTemperatureCelsius: nil) }

    /// A logged trip has no thermometer of its own; the detected trip it was driven inside may.
    private func entry(ambientTemperatureCelsius: Double?) -> TripHistoryEntry {
        TripHistoryEntry(
            id: id, vin: vin, startedAt: startedAt, endedAt: endedAt, distanceKm: distanceKm,
            averageConsumption: averageConsumption, ambientTemperatureCelsius: ambientTemperatureCelsius,
            startLatitude: startLatitude, startLongitude: startLongitude,
            endLatitude: endLatitude, endLongitude: endLongitude
        )
    }

    /// Puts logged trips among the detected ones without counting a kilometre twice.
    ///
    /// A detected trip already contains the distance of any logged trip driven inside it, most
    /// often because the Mac slept through the drive and the odometer jumped. The logged distance
    /// is taken off that detected trip, and a remainder under a kilometre is dropped as rounding.
    static func merge(_ logged: [LoggedTrip], into detected: [TripHistoryEntry],
                      slack: TimeInterval = 15 * 60) -> [TripHistoryEntry] {
        guard !logged.isEmpty else { return detected }
        var claimed: [String: Double] = [:]
        var temperatures: [String: Double] = [:]
        for trip in logged {
            let middle = trip.startedAt.addingTimeInterval(trip.endedAt.timeIntervalSince(trip.startedAt) / 2)
            let holder = detected.first { $0.startedAt <= middle && middle <= $0.endedAt }
                ?? detected.first {
                    $0.startedAt.addingTimeInterval(-slack) <= middle && middle <= $0.endedAt.addingTimeInterval(slack)
                }
            if let holder {
                claimed[holder.id, default: 0] += trip.distanceKm
                // A gap can span a night; its temperature says nothing about the drive.
                if !holder.isReconciledGap { temperatures[trip.id] = holder.ambientTemperatureCelsius }
            }
        }
        let remaining = detected.compactMap { trip -> TripHistoryEntry? in
            guard let distance = claimed[trip.id] else { return trip }
            let rest = trip.distanceKm - distance
            guard rest >= 1 else { return nil }
            return TripHistoryEntry(
                id: trip.id, vin: trip.vin, startedAt: trip.startedAt, endedAt: trip.endedAt,
                distanceKm: rest, averageConsumption: trip.averageConsumption,
                ambientTemperatureCelsius: trip.ambientTemperatureCelsius,
                startLatitude: trip.startLatitude, startLongitude: trip.startLongitude,
                endLatitude: trip.endLatitude, endLongitude: trip.endLongitude,
                isReconciledGap: trip.isReconciledGap,
                consumptionIsEstimated: trip.consumptionIsEstimated
            )
        }
        let entries = logged.map { $0.entry(ambientTemperatureCelsius: temperatures[$0.id]) }
        return (remaining + entries).sorted { $0.endedAt > $1.endedAt }
    }
}

extension TripHistoryEntry {
    var isLogged: Bool { id.hasPrefix(LoggedTrip.idPrefix) }
}

/// What the reader adds to a trip: where it went and why. Kept apart from the trip so detected
/// trips, which are derived again on every read, can carry it too.
struct TripDetails: Equatable, Sendable {
    var startPlace: String = ""
    var endPlace: String = ""
    var note: String = ""

    var isEmpty: Bool { startPlace.isEmpty && endPlace.isEmpty && note.isEmpty }

    var trimmed: TripDetails {
        func clean(_ text: String) -> String { text.trimmingCharacters(in: .whitespacesAndNewlines) }
        return TripDetails(startPlace: clean(startPlace), endPlace: clean(endPlace), note: clean(note))
    }
}

/// Checks the trip form. Distances and odometers arrive in the reader's own unit.
struct LoggedTripValidation: Equatable {
    let distanceKm: Double?
    let startOdometerKm: Double?
    let endOdometerKm: Double?
    let distanceReason: String?
    let odometerReason: String?
    let datesReason: String?

    var isValid: Bool { distanceReason == nil && odometerReason == nil && datesReason == nil && distanceKm != nil }

    static func validate(distanceText: String, startOdometerText: String, endOdometerText: String,
                         startedAt: Date, endedAt: Date, unit: DistanceUnit) -> LoggedTripValidation {
        func kilometres(_ text: String) -> Double? {
            parse(text).map { $0 / unit.convert(km: 1.0) }
        }
        let start = kilometres(startOdometerText)
        let end = kilometres(endOdometerText)
        let hasStart = !startOdometerText.trimmingCharacters(in: .whitespaces).isEmpty
        let hasEnd = !endOdometerText.trimmingCharacters(in: .whitespaces).isEmpty
        let odometerOK = (!hasStart || (start ?? -1) >= 0) && (!hasEnd || (end ?? -1) >= 0)
            && !(start.flatMap { s in end.map { $0 <= s } } ?? false)
        var distance = kilometres(distanceText)
        if distanceText.trimmingCharacters(in: .whitespaces).isEmpty, odometerOK, let start, let end {
            distance = end - start
        }
        let distanceOK = distance.map { $0 > 0 && $0 <= TripSegmentation.maximumDistanceKm } ?? false
        return LoggedTripValidation(
            distanceKm: distanceOK ? distance : nil,
            startOdometerKm: odometerOK ? start : nil,
            endOdometerKm: odometerOK ? end : nil,
            distanceReason: distanceOK ? nil
                : L10n.text("Enter the distance, or both odometer readings."),
            odometerReason: odometerOK ? nil
                : L10n.text("The end reading must be higher than the start reading."),
            datesReason: endedAt > startedAt ? nil : L10n.text("The trip must end after it starts.")
        )
    }

    static func parse(_ text: String) -> Double? {
        let value = Double(text.replacingOccurrences(of: ",", with: ".")
            .replacingOccurrences(of: "\u{00A0}", with: "")
            .replacingOccurrences(of: " ", with: ""))
        return value.flatMap { $0.isFinite ? $0 : nil }
    }
}
