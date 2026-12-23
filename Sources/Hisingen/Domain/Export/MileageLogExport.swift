import Foundation
@testable import HisingenSupport

/// One line per trip with what a mileage claim asks for: date, places, odometer, distance,
/// reason and the amount at the reader's own rate.
struct MileageLogExport: Sendable {
    struct Line: Equatable, Sendable {
        let trip: TripHistoryEntry
        let details: TripDetails
        let purpose: TripPurpose?
        let startOdometerKm: Double?
        let endOdometerKm: Double?
        /// Names of the places the trip started and ended in; a typed address wins over them.
        var startPlaceName: String? = nil
        var endPlaceName: String? = nil
    }

    static let header = [
        "Date", "Start Time", "End Time", "From", "To", "Start Odometer (km)", "End Odometer (km)",
        "Distance (km)", "Purpose", "Note", "Rate per km", "Amount", "Currency", "Recorded By"
    ].joined(separator: ",")

    let lines: [Line]
    let ratePerKm: Double?
    let currency: String

    /// Only business trips earn an amount; a private or unsorted trip leaves it empty.
    func amount(for line: Line) -> Double? {
        guard let ratePerKm, line.purpose == .business else { return nil }
        return line.trip.distanceKm * ratePerKm
    }

    var totalAmount: Double { lines.compactMap(amount(for:)).reduce(0, +) }

    func csv(timeZone: TimeZone = .current) -> String {
        let day = Self.formatter("yyyy-MM-dd", timeZone)
        let time = Self.formatter("HH:mm", timeZone)
        func number(_ value: Double?, _ places: Int) -> String {
            value.map { String(format: "%.\(places)f", locale: Locale(identifier: "en_US_POSIX"), $0) } ?? ""
        }
        var csv = Self.header + "\n"
        for line in lines.sorted(by: { $0.trip.startedAt < $1.trip.startedAt }) {
            let amount = amount(for: line)
            let purpose: String = switch line.purpose {
            case .business: "Business"
            case .privateTrip: "Private"
            case nil: "Unclassified"
            }
            let from = line.details.startPlace.isEmpty ? line.startPlaceName ?? "" : line.details.startPlace
            let to = line.details.endPlace.isEmpty ? line.endPlaceName ?? "" : line.details.endPlace
            let place: [String] = [Self.text(from), Self.text(to)]
            let when: [String] = [day.string(from: line.trip.startedAt), time.string(from: line.trip.startedAt),
                                  time.string(from: line.trip.endedAt)]
            let distance: [String] = [number(line.startOdometerKm, 0), number(line.endOdometerKm, 0),
                                      number(line.trip.distanceKm, 1)]
            let money: [String] = [number(amount == nil ? nil : ratePerKm, 2), number(amount, 2),
                                   amount == nil ? "" : CSV.field(currency)]
            let origin = line.trip.isLogged ? "Driver" : "Vehicle data"
            csv += (when + place + distance + [purpose, Self.text(line.details.note)] + money + [origin])
                .joined(separator: ",") + "\n"
        }
        return csv
    }

    /// A place or note that starts like a formula would run when a spreadsheet opens the file.
    private static func text(_ value: String) -> String {
        let risky = value.first.map { "=+-@\t".contains($0) } ?? false
        return CSV.field(risky ? "'" + value : value)
    }

    private static func formatter(_ format: String, _ timeZone: TimeZone) -> DateFormatter {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = timeZone
        formatter.dateFormat = format
        return formatter
    }
}
