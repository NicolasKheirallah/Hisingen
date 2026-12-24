import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct CardSectionTests {
    @Test func partsAreShownUntilHidden() throws {
        let suite = "card-sections-\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(defaults: defaults)

        #expect(CardSection.allCases.allSatisfy { preferences.showsCardSection($0) })
        preferences.setCardSection(.roundTrip, shown: false)
        #expect(!preferences.showsCardSection(.roundTrip))
        #expect(preferences.showsCardSection(.backTest))
        preferences.setCardSection(.roundTrip, shown: true)
        #expect(preferences.showsCardSection(.roundTrip))
    }

    @Test func bothPlannerIdentifiersOfferTheSameParts() {
        #expect(CardSection.sections(of: .vehicleChargingPlanner) == CardSection.allCases)
        #expect(CardSection.sections(of: .vehicleHero).isEmpty)
    }
}
