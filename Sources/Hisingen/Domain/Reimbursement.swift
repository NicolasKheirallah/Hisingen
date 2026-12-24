import Foundation
@testable import HisingenSupport

/// A mileage rate that applies from a date, in the distance unit the reader claims in.
struct ReimbursementRate: Codable, Equatable, Identifiable, Sendable {
    var id = UUID().uuidString
    var effectiveFrom: Date
    var ratePerUnit: Double
    var unit: String
    var currencyCode: String

    var distanceUnit: DistanceUnit { DistanceUnit(rawValue: unit) ?? .kilometers }

    static func applying(on date: Date, in rates: [ReimbursementRate]) -> ReimbursementRate? {
        rates.filter { $0.effectiveFrom <= date }.max { $0.effectiveFrom < $1.effectiveFrom }
    }
}

struct ClaimRow: Codable, Equatable, Sendable {
    var tripID: String
    var date: Date
    var distance: Double
    var unit: String
    var rate: Double
    var currencyCode: String
    var removed = false

    var amount: Double { removed ? 0 : distance * rate }
}

/// Rows as they were filed. Later edits never change them.
struct ClaimSubmission: Codable, Equatable, Identifiable, Sendable {
    var id = UUID().uuidString
    var submittedAt: Date
    var periodStart: Date
    /// Everything on a first submission, only what differs on a later one.
    var rows: [ClaimRow]
}

enum Reimbursement {
    /// What stands as filed for a period after all its submissions.
    static func filed(_ submissions: [ClaimSubmission], period: Date) -> [String: ClaimRow] {
        var rows: [String: ClaimRow] = [:]
        for submission in submissions.filter({ $0.periodStart == period })
            .sorted(by: { $0.submittedAt < $1.submittedAt }) {
            for row in submission.rows { rows[row.tripID] = row.removed ? nil : row }
        }
        return rows
    }

    struct Pending: Equatable, Sendable {
        var rows: [ClaimRow]
        /// Business trips with no rate dated on or before them.
        var unrated: Int
        /// The change in what is owed compared with what was already filed.
        var amountByCurrency: [String: Double]
    }

    /// The rows the next submission of `period` would carry. `trips` are the business trips of
    /// that period. A trip filed before keeps the unit and rate it was filed with.
    static func pending(trips: [TripHistoryEntry], rates: [ReimbursementRate],
                        submissions: [ClaimSubmission], period: Date) -> Pending {
        let previous = filed(submissions, period: period)
        var result = Pending(rows: [], unrated: 0, amountByCurrency: [:])
        func add(_ row: ClaimRow, replacing old: ClaimRow?) {
            result.rows.append(row)
            result.amountByCurrency[row.currencyCode, default: 0] += row.amount
            if let old { result.amountByCurrency[old.currencyCode, default: 0] -= old.amount }
        }
        for trip in trips.sorted(by: { $0.startedAt < $1.startedAt }) {
            let old = previous[trip.id]
            let rate = ReimbursementRate.applying(on: trip.startedAt, in: rates)
            guard let unit = old?.unit ?? rate?.unit, let value = old?.rate ?? rate?.ratePerUnit,
                  let currency = old?.currencyCode ?? rate?.currencyCode else {
                result.unrated += 1
                continue
            }
            let distanceUnit = DistanceUnit(rawValue: unit) ?? .kilometers
            let distance = (distanceUnit.convert(km: trip.distanceKm) * 10).rounded() / 10
            let row = ClaimRow(tripID: trip.id, date: trip.startedAt, distance: distance, unit: unit,
                               rate: value, currencyCode: currency)
            if old?.distance != row.distance || old?.date != row.date { add(row, replacing: old) }
        }
        let current = Set(trips.map(\.id))
        // A trip older than the history still held was not removed; it just aged out.
        let oldest = trips.map(\.startedAt).min()
        for old in previous.values.sorted(by: { $0.date < $1.date })
        where !current.contains(old.tripID) && oldest.map({ old.date > $0 }) == true {
            var row = old
            row.removed = true
            add(row, replacing: old)
        }
        return result
    }

    static func csv(_ rows: [ClaimRow], correction: Bool, timeZone: TimeZone = .current) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = timeZone
        formatter.dateFormat = "yyyy-MM-dd"
        func number(_ value: Double, _ places: Int) -> String {
            String(format: "%.\(places)f", locale: Locale(identifier: "en_US_POSIX"), value)
        }
        var csv = "Date,Distance,Unit,Rate,Amount,Currency,Status\n"
        for row in rows {
            let status = row.removed ? "Withdrawn" : (correction ? "Correction" : "Filed")
            csv += [formatter.string(from: row.date), number(row.distance, 1),
                    (DistanceUnit(rawValue: row.unit) ?? .kilometers).suffix, number(row.rate, 2),
                    number(row.amount, 2), CSV.field(row.currencyCode), status]
                .joined(separator: ",") + "\n"
        }
        return csv
    }
}
