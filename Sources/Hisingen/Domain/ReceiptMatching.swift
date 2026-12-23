import Foundation
@testable import HisingenSupport

/// Matches rows of a public charging receipt file to recorded sessions. A receipt counts energy at
/// the charger and a session mostly counts it at the battery, so the receipt may run well above.
enum ReceiptMatching {
    static let timeTolerance: TimeInterval = 30 * 60
    static let energyRatio = 0.85...1.30
    static let energyToleranceKwh = 1.0

    enum Status: Equatable, Sendable {
        /// One session fits and nothing else claims it.
        case matched
        /// Several sessions fit, or another receipt fits the same session. The reader chooses.
        case competing
        /// The session was recorded in another currency. The reader confirms it.
        case currencyDiffers
        case unmatched
        case duplicate
    }

    struct Proposal: Equatable, Sendable, Identifiable {
        let id: Int
        let receipt: StatementRow
        let status: Status
        let candidates: [String]
    }

    static func propose(
        receipts: [StatementRow], sessions: [HistoricalChargingSession], imported: Set<String>,
        linked: Set<String>
    ) -> [Proposal] {
        var seen = imported
        let open = sessions.filter { $0.endedAt != nil && !linked.contains($0.id) }
        let found: [(receipt: StatementRow, duplicate: Bool, candidates: [HistoricalChargingSession])] =
            receipts.map { receipt in
                guard seen.insert(receipt.fingerprint).inserted else { return (receipt, true, []) }
                return (receipt, false, open.filter { fits(receipt, $0) })
            }
        var claims: [String: Int] = [:]
        for entry in found {
            for session in entry.candidates { claims[session.id, default: 0] += 1 }
        }
        return found.enumerated().map { index, entry in
            let status: Status
            if entry.duplicate {
                status = .duplicate
            } else if let only = entry.candidates.first, entry.candidates.count == 1, claims[only.id] == 1 {
                let recorded = chargingCurrency(only.currencySymbol)
                status = recorded == nil || isSameSessionCurrency(session: recorded, series: entry.receipt.currency)
                    ? .matched : .currencyDiffers
            } else {
                status = entry.candidates.isEmpty ? .unmatched : .competing
            }
            return Proposal(id: index, receipt: entry.receipt, status: status, candidates: entry.candidates.map(\.id))
        }
    }

    private static func fits(_ receipt: StatementRow, _ session: HistoricalChargingSession) -> Bool {
        guard let endedAt = session.endedAt, let energy = receipt.energyKwh, energy > 0,
              session.energyDeliveredKwh > 0 else { return false }
        let start = receipt.start.addingTimeInterval(-timeTolerance)
        let end = (receipt.end ?? receipt.start).addingTimeInterval(timeTolerance)
        guard start <= endedAt, end >= session.startedAt else { return false }
        return energyRatio.contains(energy / session.energyDeliveredKwh)
            || abs(energy - session.energyDeliveredKwh) <= energyToleranceKwh
    }
}
