import Foundation
@testable import HisingenSupport

/// A part of a card the reader can leave out. Every part is shown until hidden.
enum CardSection: String, CaseIterable, Sendable {
    case trip, winterStorage, departureTimes, chargingSpeed, roundTrip, sharedSupply, solarTrial, priceOutlook, backTest

    /// The card that draws this part.
    var card: TabItemID { .controlsChargingPlanner }

    static func sections(of item: TabItemID) -> [CardSection] {
        let item = TabItemCatalog.canonicalID(item)
        return allCases.filter { $0.card == item }
    }

    var title: String {
        switch self {
        case .trip: return L10n.text("Plan a trip")
        case .winterStorage: return L10n.text("Winter storage")
        case .departureTimes: return L10n.text("Departure times from your trips")
        case .chargingSpeed: return L10n.text("Charging speed at your chargers")
        case .roundTrip: return L10n.text("Round trip")
        case .sharedSupply: return L10n.text("Two cars on one supply")
        case .solarTrial: return L10n.text("Solar and storage trial")
        case .priceOutlook: return L10n.text("Price outlook")
        case .backTest: return L10n.text("Back-test the planner")
        }
    }
}
