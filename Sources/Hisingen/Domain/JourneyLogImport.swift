import Foundation
@testable import HisingenSupport

/// Reads the CSV that Polestar's Journey Log app exports.
///
/// Polestar does not document the file, so columns are found by name, in any order, and the
/// separator, the decimal mark and the date order are read from the file itself. A row that does
/// not describe a trip is counted as skipped instead of guessed at.
struct JourneyLogImport: Equatable, Sendable {
    struct Journey: Equatable, Sendable {
        let trip: LoggedTrip
        let details: TripDetails
        let purpose: TripPurpose?
    }

    enum Failure: Error, Equatable {
        case notAJourneyLog
        case noJourneys
    }

    let journeys: [Journey]
    let skippedRows: Int
    /// Slashed dates that read as well month first as day first.
    var dateOrderIsAmbiguous = false

    var totalKm: Double { journeys.reduce(0) { $0 + $1.trip.distanceKm } }

    private static let kmPerMile = 1 / DistanceUnit.miles.convert(km: 1.0)

    private enum Column: CaseIterable {
        case start, end, distance, startPlace, endPlace, category, startOdometer, endOdometer
        case startLatitude, startLongitude, endLatitude, endLongitude, consumption, note

        var names: [String] {
            switch self {
            case .start: ["startdate", "started", "starttime", "startedat", "startdatetime", "tripstart", "departuretime", "departure", "start"]
            case .end: ["enddate", "stopped", "ended", "endtime", "endedat", "enddatetime", "tripend", "arrivaltime", "arrival", "stopdate", "end"]
            case .distance: ["distanceinkm", "distancekm", "distanceinmiles", "distancemiles", "distancemi", "tripdistance", "distancedriven", "distance"]
            case .startPlace: ["startaddress", "startlocation", "startplace", "origin", "from"]
            case .endPlace: ["endaddress", "stopaddress", "endlocation", "endplace", "destination", "to"]
            case .category: ["category", "purpose", "triptype", "classification", "type"]
            case .startOdometer: ["startodometer", "startodometerkm", "startodometermiles", "startodometermi"]
            case .endOdometer: ["endodometer", "endodometerkm", "endodometermiles", "endodometermi"]
            case .startLatitude: ["startlatitude"]
            case .startLongitude: ["startlongitude"]
            case .endLatitude: ["endlatitude"]
            case .endLongitude: ["endlongitude"]
            case .consumption: ["consumptioninkwh", "consumptionkwh", "energyusedkwh", "energykwh"]
            case .note: ["comments", "comment", "usernotes", "notes", "note", "description", "reason"]
            }
        }
    }

    /// `monthFirst` settles an ambiguous file; a file that only reads one way ignores it.
    static func parse(_ text: String, vin: String, timeZone: TimeZone = .current,
                      monthFirst: Bool? = nil) throws -> JourneyLogImport {
        let normalized = text.replacingOccurrences(of: "\u{FEFF}", with: "")
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
        let rows = HistoryWorkbook.parseCSV(normalized, separator: separator(of: normalized))
            .filter { $0.contains { !$0.trimmingCharacters(in: .whitespaces).isEmpty } }
        guard let header = rows.first else { throw Failure.notAJourneyLog }

        let names = header.map { $0.lowercased().filter(\.isLetter) }
        var positions: [Column: Int] = [:]
        for column in Column.allCases {
            positions[column] = column.names.lazy.compactMap { names.firstIndex(of: $0) }.first
        }
        guard let startColumn = positions[.start], let endColumn = positions[.end],
              positions[.distance] != nil else { throw Failure.notAJourneyLog }

        func usesMiles(_ column: Column) -> Bool {
            guard let index = positions[column] else { return false }
            return names[index].hasSuffix("mi") || names[index].hasSuffix("miles")
        }
        let distanceFactor = usesMiles(.distance) ? kmPerMile : 1
        let odometerFactor = usesMiles(.startOdometer) || usesMiles(.distance) ? kmPerMile : 1

        let body = rows.dropFirst()
        func cells(_ index: Int) -> [String] { body.compactMap { $0.indices.contains(index) ? $0[index] : nil } }
        let dates = DateReader(samples: cells(startColumn) + cells(endColumn), timeZone: timeZone,
                               preferMonthFirst: monthFirst ?? false)

        var journeys: [Journey] = []
        var skipped = 0
        for row in body {
            func cell(_ column: Column) -> String {
                guard let index = positions[column], row.indices.contains(index) else { return "" }
                return row[index].trimmingCharacters(in: .whitespacesAndNewlines)
            }
            func coordinate(_ column: Column, limit: Double) -> Double? {
                number(cell(column)).flatMap { abs($0) <= limit && $0 != 0 ? $0 : nil }
            }
            guard let start = dates.date(cell(.start)), let end = dates.date(cell(.end)), end >= start,
                  let distance = number(cell(.distance)).map({ $0 * distanceFactor }),
                  distance > 0, distance <= TripSegmentation.maximumDistanceKm else {
                skipped += 1
                continue
            }
            let energy = number(cell(.consumption))
            let trip = LoggedTrip(
                id: LoggedTrip.importID(startedAt: start, distanceKm: distance), vin: vin,
                startedAt: start, endedAt: end, distanceKm: distance,
                startOdometerKm: number(cell(.startOdometer), wholeNumber: true).map { $0 * odometerFactor },
                endOdometerKm: number(cell(.endOdometer), wholeNumber: true).map { $0 * odometerFactor },
                averageConsumption: energy.flatMap { $0 > 0 ? $0 / distance * 100 : nil },
                startLatitude: coordinate(.startLatitude, limit: 90),
                startLongitude: coordinate(.startLongitude, limit: 180),
                endLatitude: coordinate(.endLatitude, limit: 90),
                endLongitude: coordinate(.endLongitude, limit: 180),
                source: .journeyLog
            )
            journeys.append(Journey(
                trip: trip,
                details: TripDetails(startPlace: cell(.startPlace), endPlace: cell(.endPlace), note: cell(.note)),
                purpose: purpose(cell(.category))
            ))
        }
        guard !journeys.isEmpty else { throw Failure.noJourneys }
        return JourneyLogImport(journeys: journeys, skippedRows: skipped, dateOrderIsAmbiguous: dates.isAmbiguous)
    }

    private static func separator(of text: String) -> Character {
        let header = text.prefix { $0 != "\n" }
        return [",", ";", "\t"].max { a, b in
            header.count { $0 == a } < header.count { $0 == b }
        } ?? ","
    }

    private static func purpose(_ text: String) -> TripPurpose? {
        switch text.lowercased() {
        case "business", "work": .business
        case "private", "personal": .privateTrip
        default: nil
        }
    }

    /// `wholeNumber` marks a column where "24,813" means twenty-four thousand.
    static func number(_ text: String, wholeNumber: Bool = false) -> Double? {
        var digits = text.filter { !$0.isWhitespace && $0 != "'" }
        let comma = digits.lastIndex(of: ","), point = digits.lastIndex(of: ".")
        if let comma, let point {
            digits.removeAll { $0 == (comma < point ? "," : ".") }
        } else if wholeNumber, let mark = comma ?? point,
                  digits.distance(from: mark, to: digits.endIndex) == 4 {
            digits.remove(at: mark)
        }
        return Double(digits.replacingOccurrences(of: ",", with: ".")).flatMap { $0.isFinite ? $0 : nil }
    }

    /// Picks one date layout for the whole file, so a day never swaps places with a month
    /// between two rows.
    private struct DateReader {
        /// By the date's separator. `DateFormatter` reads "06/05/2026" with a dotted format too, so
        /// trying every layout in turn would swap a month with a day.
        private let formatters: [Character: [DateFormatter]]
        let isAmbiguous: Bool

        init(samples: [String], timeZone: TimeZone, preferMonthFirst: Bool) {
            // A year-first date has one reading; only "a/b/year" can be read two ways.
            let pairs = samples.compactMap { sample -> (Int, Int)? in
                let parts = sample.split { !$0.isNumber }.compactMap { Int($0) }
                return sample.contains("/") && parts.count >= 2 && parts[0] <= 31 ? (parts[0], parts[1]) : nil
            }
            let provenMonthFirst = pairs.contains { $0.0 <= 12 && (13...31).contains($0.1) }
            let provenDayFirst = pairs.contains { $0.0 > 12 && $0.1 <= 12 }
            isAmbiguous = !provenMonthFirst && !provenDayFirst && pairs.contains { $0.0 != $0.1 }
            let monthFirst = provenMonthFirst || (!provenDayFirst && preferMonthFirst)
            let slashed = monthFirst ? "MM/dd/yyyy" : "dd/MM/yyyy"
            let layouts: [Character: [String]] = [
                "-": ["yyyy-MM-dd", "dd-MM-yyyy"], ".": ["dd.MM.yyyy", "yyyy.MM.dd"], "/": ["yyyy/MM/dd", slashed]
            ]
            formatters = layouts.mapValues { days in days.flatMap { day in
                ["HH:mm:ss", "HH:mm", "h:mm:ss a", "h:mm a"].map { time in
                    let formatter = DateFormatter()
                    formatter.locale = Locale(identifier: "en_US_POSIX")
                    formatter.timeZone = timeZone
                    formatter.isLenient = false
                    formatter.dateFormat = "\(day) \(time)"
                    return formatter
                }
            } }
        }

        func date(_ text: String) -> Date? {
            if text.contains("T"), let date = Format.iso8601.date(from: text) { return date }
            let plain = text.replacingOccurrences(of: ",", with: " ")
                .replacingOccurrences(of: "T", with: " ")
                .split(whereSeparator: \.isWhitespace).joined(separator: " ")
            guard let separator = plain.first(where: { !$0.isNumber }) else { return nil }
            return formatters[separator]?.lazy.compactMap { $0.date(from: plain) }.first
        }
    }
}
