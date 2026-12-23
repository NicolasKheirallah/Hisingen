import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// What the reader can take back after removing something from history.
enum HistoryRemoval: String {
    case trip, importBatch, fuel, maintenance, place, costImport

    var message: String {
        switch self {
        case .trip: L10n.text("Trip removed.")
        case .importBatch: L10n.text("Imported trips removed.")
        case .fuel: L10n.text("Fill-up removed.")
        case .maintenance: L10n.text("Maintenance entry removed.")
        case .place: L10n.text("Place removed. Rules that watched it stay off.")
        case .costImport: L10n.text("Cost import removed.")
        }
    }
}

extension Notification.Name {
    static let historyRemovalChanged = Notification.Name("HisingenHistoryRemovalChanged")
}

extension HistoryWorkspace {
    var undoableRemoval: HistoryRemoval? {
        database.db.undoLabel.flatMap(HistoryRemoval.init(rawValue:))
    }

    func undoRemoval() -> Bool {
        defer { NotificationCenter.default.post(name: .historyRemovalChanged, object: nil) }
        return (try? database.db.restoreUndo()) != nil
    }

    func discardRemoval() {
        try? database.db.discardUndo()
        NotificationCenter.default.post(name: .historyRemovalChanged, object: nil)
    }

    /// Runs a removal after keeping its rows. A removal whose rows cannot be kept still happens.
    func removing<T>(_ kind: HistoryRemoval, _ rows: [SQLiteDatabase.RowSelection], _ remove: () -> T) -> T {
        try? database.db.keepForUndo(kind.rawValue, rows)
        defer { NotificationCenter.default.post(name: .historyRemovalChanged, object: nil) }
        return remove()
    }

    /// A logged trip and everything written on it, for the trips `ids` selects.
    static func tripRows(_ ids: String, _ values: [String], vin: String) -> [SQLiteDatabase.RowSelection] {
        [("logged_trips", "id"), ("trip_details", "trip_id"), ("trip_tags", "trip_id"), ("trip_import_batches", "trip_id"),
         ("trip_extras", "trip_id")]
            .map { table, column in
                SQLiteDatabase.RowSelection(table: table, condition: "vin = ? AND \(column) IN (\(ids))",
                                            values: [vin.normalizedVIN] + values)
            }
    }

    static func costImportRows(_ batchID: String) -> [SQLiteDatabase.RowSelection] {
        [
            SQLiteDatabase.RowSelection(table: "charging_sessions", condition: """
                energy_source = 'manual_entry' AND cost_manually_edited = 0
                AND id IN (SELECT session_id FROM charging_receipts WHERE batch_id = ? AND created_session = 1)
                """, values: [batchID]),
            SQLiteDatabase.RowSelection(table: "charging_receipts", condition: "batch_id = ?", values: [batchID]),
            SQLiteDatabase.RowSelection(table: "bill_lines", condition: "batch_id = ?", values: [batchID]),
            SQLiteDatabase.RowSelection(table: "cost_import_batches", condition: "id = ?", values: [batchID])
        ]
    }
}
