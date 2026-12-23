import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// One imported file of receipts or bill lines.
struct CostImportBatch: Equatable, Sendable, Identifiable {
    enum Kind: String, Sendable { case receipts, bill }

    let id: String
    let kind: Kind
    let fileName: String
    let importedAt: Date
    let rowCount: Int
}

/// A receipt file the reader keeps with a charging session.
struct SessionAttachment: Equatable, Sendable, Identifiable {
    let id: String
    let vin: String
    let sessionID: String
    let fileName: String
    let addedAt: Date
}

/// A receipt the reader accepted in the preview. `sessionID` is nil when a new public session
/// should be made from the receipt.
struct ReceiptImport: Equatable, Sendable {
    let receipt: StatementRow
    let sessionID: String?
}

/// Owns the dated electricity terms, the imported receipts and the imported bill lines.
final class CostAccountingLedger: Sendable {
    let sql: SQLiteDatabase
    private let logger = AppLog.logger("cost-accounting")

    init(sql: SQLiteDatabase) {
        self.sql = sql
    }

    // MARK: - Contracts

    func contracts() -> [DatedElectricityContract] {
        (try? sql.query(sql: "SELECT payload FROM electricity_contracts ORDER BY effective_from ASC;") { _ in
        } process: { statement in
            var result: [DatedElectricityContract] = []
            while try statement.stepOrThrow() {
                guard let data = statement.columnBlob(at: 0),
                      let contract = try? JSONDecoder().decode(DatedElectricityContract.self, from: data) else { continue }
                result.append(contract)
            }
            return result
        }) ?? []
    }

    @discardableResult
    func saveContract(_ contract: DatedElectricityContract) -> Bool {
        write("contract save") {
            let payload = try JSONEncoder().encode(contract)
            try run("INSERT OR REPLACE INTO electricity_contracts (id, effective_from, payload) VALUES (?, ?, ?);") {
                try $0.bindText(contract.id, at: 1)
                try $0.bindDate(contract.effectiveFrom, at: 2)
                try $0.bindBlob(payload, at: 3)
            }
        }
    }

    @discardableResult
    func deleteContract(id: String) -> Bool {
        write("contract delete") {
            try run("DELETE FROM electricity_contracts WHERE id = ?;") { try $0.bindText(id, at: 1) }
        }
    }

    /// Writes or clears the dated price of each listed session. Sessions the reader priced by hand
    /// are skipped here as well as in the preview.
    @discardableResult
    func applyContractPrices(_ changes: [ContractRepricingPreview.Change]) -> Bool {
        write("contract repricing") {
            try sql.withTransaction {
                for change in changes {
                    try run("""
                        UPDATE charging_sessions SET contract_cost = ?, contract_currency = ?
                        WHERE id = ? AND cost_manually_edited = 0;
                        """) {
                        try $0.bindDouble(change.newAmount, at: 1)
                        try $0.bindText(change.newCurrency, at: 2)
                        try $0.bindText(change.id, at: 3)
                    }
                }
            }
        }
    }

    /// Every session shows its recorded figure again.
    @discardableResult
    func removeContractPrices() -> Bool {
        write("contract price removal") {
            try sql.execute(sql: "UPDATE charging_sessions SET contract_cost = NULL, contract_currency = NULL;")
        }
    }

    var contractPricedSessionCount: Int {
        (try? sql.query(sql: "SELECT COUNT(*) FROM charging_sessions WHERE contract_cost IS NOT NULL;") { _ in
        } process: { try $0.stepOrThrow() ? Int($0.columnInt64(at: 0) ?? 0) : 0 }) ?? 0
    }

    // MARK: - Attachments

    static let attachmentLimit = 10 * 1_024 * 1_024

    func attachments(sessionID: String) -> [SessionAttachment] {
        (try? attachmentRows("WHERE session_id = ? ORDER BY added_at") { try $0.bindText(sessionID, at: 1) }) ?? []
    }

    func attachmentsAll() throws -> [SessionAttachment] {
        try attachmentRows("ORDER BY added_at") { _ in }
    }

    private func attachmentRows(
        _ filter: String, bind: (SQLiteStatement) throws -> Void
    ) throws -> [SessionAttachment] {
        try sql.query(sql: "SELECT id, vin, session_id, file_name, added_at FROM session_attachments \(filter);",
                      bindings: bind) { statement in
            var result: [SessionAttachment] = []
            while try statement.stepOrThrow() {
                guard let id = statement.columnText(at: 0), let vin = statement.columnText(at: 1),
                      let session = statement.columnText(at: 2), let name = statement.columnText(at: 3),
                      let date = statement.columnDate(at: 4) else { continue }
                result.append(SessionAttachment(id: id, vin: vin, sessionID: session, fileName: name, addedAt: date))
            }
            return result
        }
    }

    func attachmentData(id: String) -> Data? {
        (try? sql.query(sql: "SELECT data FROM session_attachments WHERE id = ?;") {
            try $0.bindText(id, at: 1)
        } process: { try $0.stepOrThrow() ? $0.columnBlob(at: 0) : nil }) ?? nil
    }

    /// False for an empty or oversized file, and when the write fails.
    @discardableResult
    func addAttachment(vin: String, sessionID: String, fileName: String, data: Data, now: Date = Date()) -> Bool {
        guard !data.isEmpty, data.count <= Self.attachmentLimit else { return false }
        return write("attachment save") {
            try run("""
                INSERT INTO session_attachments (id, vin, session_id, file_name, added_at, data) VALUES (?, ?, ?, ?, ?, ?);
                """) {
                try $0.bindText(UUID().uuidString, at: 1)
                try $0.bindText(vin.normalizedVIN, at: 2)
                try $0.bindText(sessionID, at: 3)
                try $0.bindText(fileName, at: 4)
                try $0.bindDate(now, at: 5)
                try $0.bindBlob(data, at: 6)
            }
        }
    }

    @discardableResult
    func removeAttachment(id: String) -> Bool {
        write("attachment delete") {
            try run("DELETE FROM session_attachments WHERE id = ?;") { try $0.bindText(id, at: 1) }
        }
    }

    // MARK: - Batches

    func batches(_ kind: CostImportBatch.Kind) -> [CostImportBatch] {
        let table = kind == .receipts ? "charging_receipts" : "bill_lines"
        return (try? sql.query(sql: """
            SELECT b.id, b.file_name, b.imported_at, (SELECT COUNT(*) FROM \(table) r WHERE r.batch_id = b.id)
            FROM cost_import_batches b WHERE b.kind = ? ORDER BY b.imported_at DESC;
            """) {
            try $0.bindText(kind.rawValue, at: 1)
        } process: { statement in
            var result: [CostImportBatch] = []
            while try statement.stepOrThrow() {
                guard let id = statement.columnText(at: 0), let name = statement.columnText(at: 1),
                      let date = statement.columnDate(at: 2) else { continue }
                result.append(CostImportBatch(id: id, kind: kind, fileName: name, importedAt: date,
                                              rowCount: Int(statement.columnInt64(at: 3) ?? 0)))
            }
            return result
        }) ?? []
    }

    /// Takes back one import. Sessions the import matched keep everything they recorded; only
    /// sessions the import itself created are removed, and not if the reader has edited them since.
    @discardableResult
    func removeBatch(id: String) -> Bool {
        write("import removal") {
            try sql.withTransaction {
                try run("""
                    DELETE FROM charging_sessions WHERE energy_source = 'manual_entry' AND cost_manually_edited = 0
                      AND id IN (SELECT session_id FROM charging_receipts WHERE batch_id = ? AND created_session = 1);
                    """) { try $0.bindText(id, at: 1) }
                for table in ["charging_receipts", "bill_lines"] {
                    try run("DELETE FROM \(table) WHERE batch_id = ?;") { try $0.bindText(id, at: 1) }
                }
                try run("DELETE FROM cost_import_batches WHERE id = ?;") { try $0.bindText(id, at: 1) }
            }
        }
    }

    // MARK: - Receipts

    /// Receipts whose session still exists. A receipt left behind by a deleted session can be
    /// imported again.
    func receiptFingerprints() -> (fingerprints: Set<String>, sessions: Set<String>) {
        (try? sql.query(sql: """
            SELECT r.fingerprint, r.session_id FROM charging_receipts r
            JOIN charging_sessions s ON s.id = r.session_id;
            """) { _ in } process: { statement in
            var prints: Set<String> = []
            var sessions: Set<String> = []
            while try statement.stepOrThrow() {
                if let value = statement.columnText(at: 0) { prints.insert(value) }
                if let value = statement.columnText(at: 1) { sessions.insert(value) }
            }
            return (prints, sessions)
        }) ?? ([], [])
    }

    /// New sessions are stored as recorded by hand, without a hand-set price, so the receipt stays
    /// the source of the money. Returns the number of receipts written.
    func importReceipts(_ imports: [ReceiptImport], vin: String, fileName: String, at date: Date = Date()) -> Int? {
        guard !imports.isEmpty else { return 0 }
        let batch = UUID().uuidString
        let saved = write("receipt import") {
            try sql.withTransaction {
                try insertBatch(batch, kind: .receipts, fileName: fileName, at: date)
                for item in imports {
                    let receipt = item.receipt
                    let sessionID = item.sessionID ?? UUID().uuidString
                    if item.sessionID == nil {
                        let end = receipt.end ?? receipt.start.addingTimeInterval(1_800)
                        try run("""
                            INSERT INTO charging_sessions (
                                id, vin, started_at, ended_at, start_soc, energy_delivered_kwh, peak_power_kw,
                                average_power_kw, charging_place, created_at, lifecycle_state, completion_reason,
                                energy_source, confidence, currency_symbol, last_observed_at, summary_version,
                                pending_stop_count
                            ) VALUES (?, ?, ?, ?, -1, ?, 0, 0, 'public', ?, 'completed', 'manual_entry',
                                      'manual_entry', 'high', ?, ?, 2, 0);
                            """) {
                            try $0.bindText(sessionID, at: 1)
                            try $0.bindText(vin, at: 2)
                            try $0.bindDate(receipt.start, at: 3)
                            try $0.bindDate(end, at: 4)
                            try $0.bindDouble(receipt.energyKwh ?? 0, at: 5)
                            try $0.bindDate(receipt.start, at: 6)
                            try $0.bindText(receipt.currency, at: 7)
                            try $0.bindDate(end, at: 8)
                        }
                    }
                    try run("""
                        INSERT INTO charging_receipts
                            (id, batch_id, vin, session_id, created_session, fingerprint, amount, currency, energy_kwh)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?);
                        """) {
                        try $0.bindText(UUID().uuidString, at: 1)
                        try $0.bindText(batch, at: 2)
                        try $0.bindText(vin, at: 3)
                        try $0.bindText(sessionID, at: 4)
                        try $0.bindInt64(item.sessionID == nil ? 1 : 0, at: 5)
                        try $0.bindText(receipt.fingerprint, at: 6)
                        try $0.bindDouble(receipt.amount, at: 7)
                        try $0.bindText(receipt.currency, at: 8)
                        try $0.bindDouble(receipt.energyKwh, at: 9)
                    }
                }
            }
        }
        return saved ? imports.count : nil
    }

    // MARK: - Bill lines

    func billFingerprints() -> Set<String> {
        (try? sql.query(sql: "SELECT fingerprint FROM bill_lines;") { _ in } process: { statement in
            var result: Set<String> = []
            while try statement.stepOrThrow() {
                if let value = statement.columnText(at: 0) { result.insert(value) }
            }
            return result
        }) ?? []
    }

    /// Returns the new statement's id.
    func importBill(_ lines: [(line: BillLine, fingerprint: String)], fileName: String, at date: Date = Date()) -> String? {
        guard !lines.isEmpty else { return nil }
        let batch = UUID().uuidString
        let saved = write("bill import") {
            try sql.withTransaction {
                try insertBatch(batch, kind: .bill, fileName: fileName, at: date)
                for (line, fingerprint) in lines {
                    try run("""
                        INSERT INTO bill_lines
                            (id, batch_id, fingerprint, started_at, ended_at, energy_kwh, amount, currency,
                             category, description)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?);
                        """) {
                        try $0.bindText(UUID().uuidString, at: 1)
                        try $0.bindText(batch, at: 2)
                        try $0.bindText(fingerprint, at: 3)
                        try $0.bindDate(line.start, at: 4)
                        try $0.bindDate(line.end, at: 5)
                        try $0.bindDouble(line.energyKwh, at: 6)
                        try $0.bindDouble(line.amount, at: 7)
                        try $0.bindText(line.currency, at: 8)
                        try $0.bindText(line.category.rawValue, at: 9)
                        try $0.bindText(line.description, at: 10)
                    }
                }
            }
        }
        return saved ? batch : nil
    }

    func billLines(batch: String) -> [BillLine] {
        (try? sql.query(sql: """
            SELECT started_at, ended_at, energy_kwh, amount, currency, category, description
            FROM bill_lines WHERE batch_id = ? ORDER BY started_at ASC;
            """) { try $0.bindText(batch, at: 1) } process: { statement in
            var result: [BillLine] = []
            while try statement.stepOrThrow() {
                guard let start = statement.columnDate(at: 0), let amount = statement.columnDouble(at: 3),
                      let currency = statement.columnText(at: 4),
                      let category = statement.columnText(at: 5).flatMap(BillLine.Category.init(rawValue:))
                else { continue }
                result.append(BillLine(start: start, end: statement.columnDate(at: 1),
                                       energyKwh: statement.columnDouble(at: 2), amount: amount, currency: currency,
                                       category: category, description: statement.columnText(at: 6) ?? ""))
            }
            return result
        }) ?? []
    }

    // MARK: - Writing

    private func insertBatch(_ id: String, kind: CostImportBatch.Kind, fileName: String, at date: Date) throws {
        try run("INSERT INTO cost_import_batches (id, kind, file_name, imported_at) VALUES (?, ?, ?, ?);") {
            try $0.bindText(id, at: 1)
            try $0.bindText(kind.rawValue, at: 2)
            try $0.bindText(fileName, at: 3)
            try $0.bindDate(date, at: 4)
        }
    }

    private func run(_ statement: String, bindings: (SQLiteStatement) throws -> Void) throws {
        try sql.query(sql: statement) { compiled in
            try bindings(compiled)
            try compiled.executeUpdate()
        } process: { _ in }
    }

    private func write(_ operation: String, _ work: () throws -> Void) -> Bool {
        do {
            try work()
            return true
        } catch {
            logger.error("Cost accounting \(operation, privacy: .public) failed: \(error, privacy: .public)")
            return false
        }
    }
}
