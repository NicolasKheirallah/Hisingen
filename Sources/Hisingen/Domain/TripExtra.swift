import Foundation
@testable import HisingenSupport

enum TripExtraKind: String, CaseIterable, Identifiable, Sendable, Codable {
    case toll
    case congestion
    case parking

    var id: String { rawValue }

    var title: String {
        switch self {
        case .toll: return L10n.text("Toll")
        case .congestion: return L10n.text("Congestion charge")
        case .parking: return L10n.text("Parking")
        }
    }
}

/// A toll, congestion charge or parking fee on one trip, in the currency it was paid in.
/// A trip holds at most one of each kind, so entering it again replaces the amount.
struct TripExtra: Equatable, Identifiable, Sendable, Codable {
    let vin: String
    let tripID: String
    /// Kept with the amount because detected trips are derived again on every read.
    let tripDate: Date
    let kind: TripExtraKind
    let amount: Double
    let currencyCode: String

    var id: String { "\(vin)|\(tripID)|\(kind.rawValue)" }

    static func normalizedCurrency(_ text: String) -> String? {
        let code = text.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        return code.count == 3 && code.allSatisfy({ $0.isASCII && $0.isLetter }) ? code : nil
    }

    var formatted: String { Self.format(amount, currencyCode: currencyCode) }

    static func format(_ amount: Double, currencyCode: String) -> String {
        String(format: "%.2f %@", locale: L10n.displayLocale, amount, currencyCode)
    }

    /// One total per currency. Amounts in different currencies are never added together.
    static func totals(_ extras: [TripExtra]) -> [(currencyCode: String, amount: Double)] {
        var seen = Set<String>()
        var sums: [String: Double] = [:]
        for extra in extras where seen.insert(extra.id).inserted {
            sums[extra.currencyCode, default: 0] += extra.amount
        }
        return sums.sorted { $0.key < $1.key }.map { ($0.key, $0.value) }
    }
}
