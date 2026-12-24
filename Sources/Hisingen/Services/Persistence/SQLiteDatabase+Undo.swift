import Foundation

/// The rows of the reader's last removal, kept in temporary tables so it can be undone once. They
/// live only as long as the connection, and every privacy erasure discards them first.
extension SQLiteDatabase {
    struct RowSelection {
        let table: String
        /// A `WHERE` clause whose parameters are all text.
        let condition: String
        let values: [String]
    }

    /// Replaces whatever was kept before. `label` says what was removed.
    func keepForUndo(_ label: String, _ selections: [RowSelection]) throws {
        try discardUndo()
        try withTransaction {
            for selection in selections {
                try query(sql: "CREATE TEMP TABLE undo_rows_\(selection.table) AS SELECT * FROM main.\(selection.table) WHERE \(selection.condition);") { statement in
                    for (index, value) in selection.values.enumerated() { try statement.bindText(value, at: Int32(index + 1)) }
                } process: { try $0.executeUpdate() }
            }
            try query(sql: "CREATE TEMP TABLE undo_label AS SELECT ? AS label;") {
                try $0.bindText(label, at: 1)
            } process: { try $0.executeUpdate() }
        }
    }

    var undoLabel: String? {
        guard (try? undoTables())?.contains("undo_label") == true else { return nil }
        return try? query(sql: "SELECT label FROM temp.undo_label;") { statement in
            try statement.stepOrThrow() ? statement.columnText(at: 0) : nil
        }
    }

    /// Puts the kept rows back. A row that exists again by now is left as it is.
    func restoreUndo() throws {
        try withTransaction {
            for name in try undoTables() where name.hasPrefix("undo_rows_") {
                let table = name.dropFirst("undo_rows_".count)
                try execute(sql: "INSERT OR IGNORE INTO main.\(table) SELECT * FROM temp.\(name);")
            }
            try discardUndo()
        }
    }

    func discardUndo() throws {
        for name in try undoTables() {
            try execute(sql: "DROP TABLE temp.\(name);")
        }
    }

    private func undoTables() throws -> [String] {
        try query(sql: "SELECT name FROM sqlite_temp_master WHERE type = 'table' AND name LIKE 'undo!_%' ESCAPE '!';") { statement in
            var names: [String] = []
            while try statement.stepOrThrow() {
                if let name = statement.columnText(at: 0) { names.append(name) }
            }
            return names
        }
    }
}
