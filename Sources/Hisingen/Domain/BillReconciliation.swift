import Foundation
@testable import HisingenSupport

struct BillLine: Equatable, Sendable {
    enum Category: String, CaseIterable, Codable, Sendable, Identifiable {
        case energy, tax, standingFee, other

        var id: String { rawValue }

        var title: String {
            switch self {
            case .energy: L10n.text("Energy")
            case .tax: L10n.text("Tax")
            case .standingFee: L10n.text("Standing fee")
            case .other: L10n.text("Other line")
            }
        }

        /// A first guess from the line's wording; the reader can change it before importing.
        static func guess(description: String, energyKwh: Double?) -> Category {
            // "Price incl. VAT" names what the price holds, not a tax line.
            let text = description.lowercased().replacingOccurrences(
                of: #"\b(inkl|incl)[a-z]*\.?\s+(moms|vat|mva|skatt|tax)[a-z]*"#, with: " ", options: .regularExpression)
            let words = text.split { !$0.isLetter }
            // Short words are matched whole: "privat" holds "vat".
            if ["tax", "skatt", "steuer"].contains(where: text.contains)
                || words.contains(where: { $0 == "vat" || $0 == "mva" || $0.hasPrefix("moms") }) { return .tax }
            if ["standing", "subscription", "monthly fee", "fixed fee", "abonnemang", "fast avgift", "månadsavgift",
                "grundavgift", "årsavgift"].contains(where: text.contains) {
                return .standingFee
            }
            return (energyKwh ?? 0) > 0 ? .energy : .other
        }
    }

    var start: Date
    var end: Date?
    var energyKwh: Double?
    var amount: Double
    var currency: String
    var category: Category
    var description: String
}

struct BillReconciliation: Equatable, Sendable {
    struct Session: Equatable, Sendable {
        let start: Date
        let end: Date
        let energyKwh: Double
        /// The car's VIN, or empty for a guest.
        var vin = ""
    }

    /// One car's, or the guests', part of the energy the bill shows.
    struct Allocation: Equatable, Sendable {
        var energyKwh = 0.0
        var energyAmount = 0.0
    }

    /// One line of the split. `vin` is nil for what no session accounts for.
    struct Share: Equatable, Sendable, Identifiable {
        let vin: String?
        let energyKwh: Double
        let amount: Double
        var id: String { vin ?? "unassigned" }
    }

    var allocations: [String: Allocation] = [:]

    var currency = ""
    var period: ClosedRange<Date>?
    var billedEnergyKwh = 0.0
    var energyAmount = 0.0
    var taxAmount = 0.0
    var standingFeeAmount = 0.0
    var otherAmount = 0.0
    /// Session energy that falls on a billed interval, and what that energy cost on the bill.
    var chargedKwh = 0.0
    var chargedAmount = 0.0
    /// Billed energy no session accounts for: the rest of the household, or charging not recorded.
    var unmatchedBilledKwh = 0.0
    /// Session energy above what the bill shows for its interval.
    var unmatchedChargedKwh = 0.0
    /// Parts of the period no energy line covers, and the session energy that fell in them.
    var missingIntervals: [DateInterval] = []
    var chargedInMissingKwh = 0.0

    var totalAmount: Double { energyAmount + taxAmount + standingFeeAmount + otherAmount }

    enum Failure: Error, Equatable {
        case empty, mixedCurrencies
    }

    /// Gaps shorter than this are rounding between two lines, not a missing interval.
    static let gapTolerance: TimeInterval = 60

    /// Splits the bill total. Taxes and fees follow the energy when `includingCharges` is set and
    /// stay unassigned otherwise. The rounded shares add up to the rounded total.
    func shares(includingCharges: Bool) -> [Share] {
        let charges = includingCharges && billedEnergyKwh > 0 ? taxAmount + standingFeeAmount + otherAmount : 0
        var parts: [(vin: String?, kwh: Double, amount: Double)] = allocations.sorted { $0.key < $1.key }.map {
            ($0.key, $0.value.energyKwh,
             $0.value.energyAmount + (billedEnergyKwh > 0 ? charges * $0.value.energyKwh / billedEnergyKwh : 0))
        }
        parts.append((nil, max(0, billedEnergyKwh - parts.reduce(0) { $0 + $1.kwh }),
                      totalAmount - parts.reduce(0) { $0 + $1.amount }))
        // Largest remainder: each share is rounded down, then the leftover cents go to those cut most.
        let exact = parts.map { $0.amount * 100 }
        var cents = exact.map { ($0 + 1e-7).rounded(.down) }
        let left = Int((totalAmount * 100).rounded() - cents.reduce(0, +))
        let order = exact.indices.sorted { exact[$0] - cents[$0] > exact[$1] - cents[$1] }
        for index in order.prefix(max(0, left)) { cents[index] += 1 }
        return parts.indices.map { Share(vin: parts[$0].vin, energyKwh: parts[$0].kwh, amount: cents[$0] / 100) }
    }

    static func build(lines: [BillLine], sessions: [Session]) throws -> BillReconciliation {
        guard let first = lines.map(\.start).min() else { throw Failure.empty }
        guard Set(lines.map(\.currency)).count == 1 else { throw Failure.mixedCurrencies }
        var result = BillReconciliation(currency: lines[0].currency)
        let last = lines.map { $0.end ?? $0.start }.max() ?? first
        result.period = first...max(first, last)

        var intervals: [(range: DateInterval, billed: Double, amount: Double, charged: Double)] = []
        for line in lines {
            switch line.category {
            case .tax: result.taxAmount += line.amount
            case .standingFee: result.standingFeeAmount += line.amount
            case .other: result.otherAmount += line.amount
            case .energy:
                result.energyAmount += line.amount
                guard let end = line.end, end > line.start else {
                    result.billedEnergyKwh += line.energyKwh ?? 0
                    continue
                }
                let range = DateInterval(start: line.start, end: end)
                // Supply and transfer lines bill the same kilowatt-hours twice: once each in money.
                if let index = intervals.firstIndex(where: { $0.range == range }) {
                    intervals[index].amount += line.amount
                    intervals[index].billed = max(intervals[index].billed, line.energyKwh ?? 0)
                } else {
                    intervals.append((range, line.energyKwh ?? 0, line.amount, 0))
                }
            }
        }
        result.billedEnergyKwh += intervals.reduce(0) { $0 + $1.billed }
        intervals.sort { $0.range.start < $1.range.start }

        var cursor = first
        for interval in intervals {
            if interval.range.start.timeIntervalSince(cursor) > gapTolerance {
                result.missingIntervals.append(DateInterval(start: cursor, end: interval.range.start))
            }
            cursor = max(cursor, interval.range.end)
        }
        if last.timeIntervalSince(cursor) > gapTolerance {
            result.missingIntervals.append(DateInterval(start: cursor, end: last))
        }

        var owned: [[String: Double]] = Array(repeating: [:], count: intervals.count)
        // Each session's energy is spread evenly over the time it ran.
        for session in sessions where session.end > session.start && session.energyKwh > 0 {
            let duration = session.end.timeIntervalSince(session.start)
            func share(_ range: DateInterval) -> Double {
                let overlap = min(session.end, range.end).timeIntervalSince(max(session.start, range.start))
                return session.energyKwh * max(0, overlap) / duration
            }
            var covered = session.start
            for index in intervals.indices {
                // Lines that overlap each other count a moment only once.
                let start = max(intervals[index].range.start, covered)
                guard intervals[index].range.end > start else { continue }
                let energy = share(DateInterval(start: start, end: intervals[index].range.end))
                intervals[index].charged += energy
                if energy > 0 { owned[index][session.vin, default: 0] += energy }
                covered = min(intervals[index].range.end, session.end)
                if covered >= session.end { break }
            }
            result.chargedInMissingKwh += result.missingIntervals.reduce(0) { $0 + share($1) }
        }

        for (interval, owners) in zip(intervals, owned) {
            // More charged than billed: everyone's part shrinks alike, so the split stays within the bill.
            let scale = interval.charged > interval.billed ? interval.billed / interval.charged : 1
            for (vin, energy) in owners where interval.billed > 0 {
                result.allocations[vin, default: Allocation()].energyKwh += energy * scale
                result.allocations[vin, default: Allocation()].energyAmount += interval.amount * energy * scale / interval.billed
            }
            let matched = min(interval.charged, interval.billed)
            result.chargedKwh += matched
            if interval.billed > 0 { result.chargedAmount += interval.amount * matched / interval.billed }
            result.unmatchedBilledKwh += interval.billed - matched
            result.unmatchedChargedKwh += interval.charged - matched
        }
        return result
    }
}
