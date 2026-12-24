import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Siri answer cards")
@MainActor
struct CarAnswerTests {
    @Test
    func theSpokenAnswerCarriesEveryFigureAndTheAge() {
        let answer = CarAnswer(name: "Blue", figures: [.init(label: "Battery", value: "62%"),
                                                        .init(label: "Range", value: "240 km")],
                               age: "3 hours ago")
        #expect(answer.spoken.contains("Blue"))
        #expect(answer.spoken.contains("Battery: 62%"))
        #expect(answer.spoken.contains("Range: 240 km"))
        #expect(answer.spoken.contains("3 hours ago"))
    }

    @Test
    func privacyModeLeavesTheCarNameOut() {
        let scoped = ScopedPreferences(label: "car-answer")
        let state = DemoMode.state()
        scoped.store.setVehicleNickname("Secret Name", for: state.identity.vin)
        #expect(CarAnswer.name(for: state, preferences: scoped.store) == "Secret Name")
        scoped.store.privacyRedactionEnabled = true
        #expect(CarAnswer.name(for: state, preferences: scoped.store) == L10n.text("Vehicle"))
    }
}
