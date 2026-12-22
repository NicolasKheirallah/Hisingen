import Foundation

/// The newest value per vehicle whose database write is still queued.
///
/// The main actor saves a charging baseline on every reading and a receipt on every command. A
/// synchronous write would make it wait for the writer lock, which a `VACUUM` or a backup copy
/// holds for as long as the whole file takes. Reads answer from here until the row has landed, so
/// a save followed by a read still returns what was saved.
final class PendingVehicleWrites<Value: Sendable>: @unchecked Sendable {
    private struct Entry {
        let value: Value
        let sequence: UInt64
    }

    private let lock = NSLock()
    private var entries: [String: Entry] = [:]
    private var nextSequence: UInt64 = 0
    private var activeErases: [VehicleScope] = []

    func value(for vin: String) -> Value? {
        lock.withLock { entries[vin]?.value }
    }

    /// Queues `write`. Nothing is queued for a vehicle whose rows are being erased. Only the newest
    /// value of a vehicle is written.
    func enqueue(_ value: Value, for vin: String, in database: VehicleDatabase,
                 on queue: DispatchQueue, write: @escaping @Sendable (Value) -> Void) {
        let queued = lock.withLock { () -> UInt64? in
            guard !activeErases.contains(where: { $0.covers(vin) }) else { return nil }
            nextSequence &+= 1
            entries[vin] = Entry(value: value, sequence: nextSequence)
            return nextSequence
        }
        guard let sequence = queued else { return }
        queue.async { [self] in
            // An erase deletes its rows under the same barrier, so a write either lands before the
            // delete or finds its entry gone.
            database.eraseWithHistoryBarrier {
                guard lock.withLock({ entries[vin]?.sequence == sequence }) else { return }
                write(value)
            }
            lock.withLock {
                if entries[vin]?.sequence == sequence { entries.removeValue(forKey: vin) }
            }
        }
    }

    /// Forgets the queued values an erase covers and refuses new ones until `endErase`.
    func beginErase(_ vehicles: VehicleScope) {
        lock.withLock {
            activeErases.append(vehicles)
            entries = entries.filter { !vehicles.covers($0.key) }
        }
    }

    func endErase(_ vehicles: VehicleScope) {
        lock.withLock {
            if let index = activeErases.firstIndex(of: vehicles) { activeErases.remove(at: index) }
        }
    }
}

extension VehicleDatabase {
    func saveBaselineInBackground(_ baseline: ChargingBaseline) {
        let ledger = baselines
        pendingBaselines.enqueue(baseline, for: baseline.vin, in: self, on: vehicleRowWriter) {
            ledger.saveBaseline($0)
        }
    }

    func currentBaseline(for vin: String) -> ChargingBaseline? {
        pendingBaselines.value(for: vin) ?? baselines.loadBaseline(for: vin)
    }

    /// Empty receipts delete the row.
    func saveCommandReceiptsInBackground(_ receipts: StoredCommandReceipts, for vin: String) {
        let ledger = commandReceipts
        pendingReceipts.enqueue(receipts, for: vin, in: self, on: vehicleRowWriter) {
            ledger.saveCommandReceipts($0, for: vin)
        }
    }

    func currentCommandReceipts(for vin: String) -> StoredCommandReceipts? {
        pendingReceipts.value(for: vin) ?? commandReceipts.loadCommandReceipts(for: vin)
    }

    /// Blocks until every queued row write has finished. Call it off the main actor.
    func waitForQueuedRowWrites() { vehicleRowWriter.sync {} }
}
