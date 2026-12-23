import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Simple mode")
@MainActor
struct SimpleLayoutTests {
    @Test("Switching modes keeps the reader's layout and warnings stay reachable")
    func modes() {
        let scoped = ScopedPreferences(label: "SimpleLayout")
        var custom = TabComposition()
        custom.tabContents[TabRef.vehicle.storageKey] = [.vehicleHero, .vehicleWeather]
        scoped.store.tabComposition = custom

        scoped.store.simpleMode = true
        let simple = scoped.store.displayedTabComposition
        #expect(simple.visibleItems(for: .vehicle).contains(.vehicleExceptions))
        #expect(simple.visibleItems(for: .vehicle).contains(.vehicleAttention))
        #expect(simple.visibleItems(for: .history).contains(.historyWarnings))
        #expect(simple.visibleItems(for: .info).contains(.infoTyres))
        #expect(scoped.store.tabComposition == custom.normalized())

        scoped.store.simpleMode = false
        #expect(scoped.store.displayedTabComposition == custom.normalized())
    }

    @Test("Every card in the simple layout can be drawn on its tab")
    func renderable() {
        for tab in [TabRef.vehicle, .controls, .history, .info] {
            #expect(TabComposition.simple.visibleItems(for: tab) == TabComposition.simple.items(for: tab))
        }
    }
}
