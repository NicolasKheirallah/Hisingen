import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

// Reader-entered due dates and per-trip extras. Both tables are additive and live in the baseline
// schema, so an existing store picks them up without a schema version change.
extension VehicleDatabase {
    @discardableResult
    func saveDueDate(_ due: VehicleDueDate) -> Bool {
        let sql = """
        INSERT INTO vehicle_due_dates (vin, kind, due_date) VALUES (?, ?, ?)
        ON CONFLICT(vin, kind) DO UPDATE SET due_date = excluded.due_date;
        """
        do {
            try db.query(sql: sql) { statement in
                try statement.bindText(due.vin.normalizedVIN, at: 1)
                try statement.bindText(due.kind.rawValue, at: 2)
                try statement.bindDate(due.dueDate, at: 3)
                try statement.executeUpdate()
            } process: { _ in }
            return true
        } catch { return false }
    }

    @discardableResult
    func deleteDueDate(vin: String, kind: DueDateKind) -> Bool {
        do {
            try db.query(sql: "DELETE FROM vehicle_due_dates WHERE vin = ? AND kind = ?;") { statement in
                try statement.bindText(vin.normalizedVIN, at: 1)
                try statement.bindText(kind.rawValue, at: 2)
                try statement.executeUpdate()
            } process: { _ in }
            return true
        } catch { return false }
    }

    /// Every car's dates when `vin` is nil.
    func dueDates(for vin: String? = nil) -> [VehicleDueDate] {
        let sql = "SELECT vin, kind, due_date FROM vehicle_due_dates"
            + (vin == nil ? "" : " WHERE vin = ?") + " ORDER BY due_date;"
        return (try? db.query(sql: sql) { statement in
            if let vin { try statement.bindText(vin.normalizedVIN, at: 1) }
        } process: { statement in
            var rows: [VehicleDueDate] = []
            while try statement.stepOrThrow() {
                guard let vin = statement.columnText(at: 0),
                      let kind = statement.columnText(at: 1).flatMap(DueDateKind.init(rawValue:)),
                      let date = statement.columnDate(at: 2) else { continue }
                rows.append(VehicleDueDate(vin: vin, kind: kind, dueDate: date))
            }
            return rows
        }) ?? []
    }

    @discardableResult
    func saveTripExtra(_ extra: TripExtra) -> Bool {
        guard extra.amount.isFinite, extra.amount > 0, !extra.tripID.isEmpty,
              TripExtra.normalizedCurrency(extra.currencyCode) == extra.currencyCode else { return false }
        let sql = """
        INSERT INTO trip_extras (vin, trip_id, kind, trip_date, amount, currency_code) VALUES (?, ?, ?, ?, ?, ?)
        ON CONFLICT(vin, trip_id, kind) DO UPDATE SET trip_date = excluded.trip_date,
            amount = excluded.amount, currency_code = excluded.currency_code;
        """
        do {
            try db.query(sql: sql) { statement in
                try statement.bindText(extra.vin.normalizedVIN, at: 1)
                try statement.bindText(extra.tripID, at: 2)
                try statement.bindText(extra.kind.rawValue, at: 3)
                try statement.bindDate(extra.tripDate, at: 4)
                try statement.bindDouble(extra.amount, at: 5)
                try statement.bindText(extra.currencyCode, at: 6)
                try statement.executeUpdate()
            } process: { _ in }
            return true
        } catch { return false }
    }

    @discardableResult
    func deleteTripExtra(_ extra: TripExtra) -> Bool {
        do {
            try db.query(sql: "DELETE FROM trip_extras WHERE vin = ? AND trip_id = ? AND kind = ?;") { statement in
                try statement.bindText(extra.vin.normalizedVIN, at: 1)
                try statement.bindText(extra.tripID, at: 2)
                try statement.bindText(extra.kind.rawValue, at: 3)
                try statement.executeUpdate()
            } process: { _ in }
            return true
        } catch { return false }
    }

    /// Every car's extras when `vin` is nil, oldest trip first.
    func tripExtras(for vin: String? = nil) -> [TripExtra] {
        let sql = "SELECT vin, trip_id, trip_date, kind, amount, currency_code FROM trip_extras"
            + (vin == nil ? "" : " WHERE vin = ?") + " ORDER BY trip_date, kind;"
        return (try? db.query(sql: sql) { statement in
            if let vin { try statement.bindText(vin.normalizedVIN, at: 1) }
        } process: { statement in
            var rows: [TripExtra] = []
            while try statement.stepOrThrow() {
                guard let vin = statement.columnText(at: 0), let tripID = statement.columnText(at: 1),
                      let date = statement.columnDate(at: 2),
                      let kind = statement.columnText(at: 3).flatMap(TripExtraKind.init(rawValue:)),
                      let amount = statement.columnDouble(at: 4),
                      let currency = statement.columnText(at: 5) else { continue }
                rows.append(TripExtra(vin: vin, tripID: tripID, tripDate: date, kind: kind,
                                      amount: amount, currencyCode: currency))
            }
            return rows
        }) ?? []
    }
}
