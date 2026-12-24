import Foundation
@testable import HisingenDomain

extension ChargingSessionLedger {
    /// Every finished session, for one vehicle or for the whole household.
    func finishedSessions(vin: String? = nil) -> [HistoricalChargingSession] {
        (try? sql.query(sql: """
            SELECT \(Self.chargingSessionColumns) FROM charging_sessions
            WHERE ended_at IS NOT NULL AND lifecycle_state IN ('completed', 'interrupted')
              \(vin == nil ? "" : "AND vin = ?")
            ORDER BY started_at DESC;
            """) { statement in
            if let vin { try statement.bindText(vin, at: 1) }
        } process: { try Self.sessionRows($0) }) ?? []
    }
}
