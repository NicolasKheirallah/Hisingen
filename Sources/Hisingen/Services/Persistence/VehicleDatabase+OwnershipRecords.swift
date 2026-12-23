import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Records the reader keeps about one car. One additive table holds them all as JSON.
enum OwnershipRecordKind: String, CaseIterable, Sendable {
    case lease
    case tyreSet = "tyre_set"
    case warranty
    case reimbursementRate = "reimbursement_rate"
    case claimSubmission = "claim_submission"
    case rangeEstimate = "range_estimate"
}

extension VehicleDatabase {
    static let retainedRangeEstimates = 200

    @discardableResult
    func saveOwnershipRecord<Value: Encodable>(_ value: Value, kind: OwnershipRecordKind,
                                               id: String, vin: String) -> Bool {
        let vin = vin.normalizedVIN
        guard !vin.isEmpty, let payload = try? JSONEncoder().encode(value) else { return false }
        let sql = """
        INSERT INTO ownership_records (vin, kind, id, payload, updated_at) VALUES (?, ?, ?, ?, ?)
        ON CONFLICT(vin, kind, id) DO UPDATE SET payload = excluded.payload, updated_at = excluded.updated_at;
        """
        do {
            try db.query(sql: sql) { statement in
                try statement.bindText(vin, at: 1)
                try statement.bindText(kind.rawValue, at: 2)
                try statement.bindText(id, at: 3)
                try statement.bindBlob(payload, at: 4)
                try statement.bindDate(Date(), at: 5)
                try statement.executeUpdate()
            } process: { _ in }
            return true
        } catch { return false }
    }

    func ownershipRecords<Value: Decodable>(_ type: Value.Type, kind: OwnershipRecordKind, vin: String) -> [Value] {
        let sql = "SELECT payload FROM ownership_records WHERE vin = ? AND kind = ? ORDER BY updated_at, id;"
        return (try? db.query(sql: sql) { statement in
            try statement.bindText(vin.normalizedVIN, at: 1)
            try statement.bindText(kind.rawValue, at: 2)
        } process: { statement in
            var values: [Value] = []
            while try statement.stepOrThrow() {
                if let data = statement.columnBlob(at: 0),
                   let value = try? JSONDecoder().decode(Value.self, from: data) { values.append(value) }
            }
            return values
        }) ?? []
    }

    @discardableResult
    func deleteOwnershipRecord(kind: OwnershipRecordKind, id: String, vin: String) -> Bool {
        do {
            try db.query(sql: "DELETE FROM ownership_records WHERE vin = ? AND kind = ? AND id = ?;") { statement in
                try statement.bindText(vin.normalizedVIN, at: 1)
                try statement.bindText(kind.rawValue, at: 2)
                try statement.bindText(id, at: 3)
                try statement.executeUpdate()
            } process: { _ in }
            return true
        } catch { return false }
    }

    /// One estimate per departure hour, oldest dropped past the limit.
    func saveRangeEstimate(_ estimate: SavedRangeEstimate, vin: String) {
        let id = String(Int(estimate.departure.timeIntervalSince1970 / 3_600))
        guard saveOwnershipRecord(estimate, kind: .rangeEstimate, id: id, vin: vin) else { return }
        let sql = """
        DELETE FROM ownership_records WHERE vin = ?1 AND kind = 'range_estimate' AND id NOT IN (
            SELECT id FROM ownership_records WHERE vin = ?1 AND kind = 'range_estimate'
            ORDER BY CAST(id AS INTEGER) DESC LIMIT \(Self.retainedRangeEstimates));
        """
        try? db.query(sql: sql) { statement in
            try statement.bindText(vin.normalizedVIN, at: 1)
            try statement.executeUpdate()
        } process: { _ in }
    }

    /// Every record as stored, for the JSON backup.
    func allOwnershipRecords() throws -> [(vin: String, kind: String, id: String, json: String)] {
        try db.query(sql: "SELECT vin, kind, id, payload FROM ownership_records ORDER BY vin, kind, id;") { _ in }
        process: { statement in
            var rows: [(vin: String, kind: String, id: String, json: String)] = []
            while try statement.stepOrThrow() {
                guard let vin = statement.columnText(at: 0), let kind = statement.columnText(at: 1),
                      let id = statement.columnText(at: 2), let data = statement.columnBlob(at: 3) else { continue }
                rows.append((vin, kind, id, String(decoding: data, as: UTF8.self)))
            }
            return rows
        }
    }
}
