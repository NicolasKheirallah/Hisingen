import AppKit
import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Characterization for the status-item quick-controls submenu: the brand branches had no
/// test coverage, so a dropped or reordered entry would ship silently. Asserted through the
/// static builder the presenter calls, with a stand-in target in place of the controller.
@MainActor
struct ContextMenuQuickControlsTests {

    private final class TargetProbe: NSObject {}

    @Test
    func volvoMenuListsLockClimateFlashAndHonkInOrder() {
        let scoped = ScopedPreferences(label: "context-menu-volvo")
        let probe = TargetProbe()
        var state = makeState(modelName: "EX90", isLocked: true)

        let menu = StatusItemController.quickControlsMenu(
            for: state, isVolvo: true, preferences: scoped.store, target: probe)

        #expect(titles(of: menu) == ["Unlock Doors", "<climate>", "Flash Lights", "Honk Horn", "Honk & Flash"])
        #expect(menu.items[1].title.hasPrefix("Start Climate ("))
        #expect(actions(of: menu) == [
            Selector("contextToggleLock"), Selector("contextToggleClimate"),
            Selector("contextFlashLights"), Selector("contextHonkHorn"), Selector("contextHonkAndFlash"),
        ])
        #expect(menu.items.allSatisfy { $0.target === probe })

        state = makeState(modelName: "EX90", isLocked: false)
        let unlocked = StatusItemController.quickControlsMenu(
            for: state, isVolvo: true, preferences: scoped.store, target: probe)
        #expect(unlocked.items.first?.title == "Lock Doors")
    }

    @Test
    func polestarMenuListsBrandExtrasInOrder() {
        let scoped = ScopedPreferences(label: "context-menu-polestar")
        let probe = TargetProbe()
        var state = makeState(modelName: "Polestar 2", isLocked: false)
        state.otaCapabilities = VehicleOTACapabilities(
            supportsTrunkControl: true, supportsTrunkUnlock: true, supportsWindowsControl: true)
        state.exteriorStatus = ExteriorSnapshot(
            openings: [OpeningReading(opening: .frontLeftWindow, state: .closed)],
            isLocked: false, alarmTriggered: false)
        state.airQuality = VehicleAirQuality(cleaningState: .off)
        state.energy.chargeNowActive = true

        let menu = StatusItemController.quickControlsMenu(
            for: state, isVolvo: false, preferences: scoped.store, target: probe)

        #expect(titles(of: menu) == [
            "Lock Doors", "Open Tailgate", "Unlock Trunk", "<separator>",
            "Vent Windows", "Resume Schedule", "Start Pre-cleaning", "<climate>",
            "Flash Lights", "Honk & Flash",
        ])
        #expect(menu.items[7].title.hasPrefix("Start Climate ("))
        #expect(actions(of: menu) == [
            Selector("contextToggleLock"), Selector("contextToggleTailgate"), Selector("contextUnlockTrunk"),
            nil, Selector("contextToggleWindows"), Selector("contextToggleChargingOverride"),
            Selector("contextTogglePreCleaning"), Selector("contextToggleClimate"),
            Selector("contextFlashLights"), Selector("contextHonkAndFlash"),
        ])
        #expect(menu.items.filter { !$0.isSeparatorItem }.allSatisfy { $0.target === probe })
    }

    @Test
    func polestarMenuWithoutOtaOrAirQualitySkipsThoseRows() {
        let scoped = ScopedPreferences(label: "context-menu-polestar-minimal")
        let probe = TargetProbe()
        let state = makeState(modelName: "Polestar 2", isLocked: true)

        let menu = StatusItemController.quickControlsMenu(
            for: state, isVolvo: false, preferences: scoped.store, target: probe)

        // No trunk rows without the OTA flags and no pre-cleaning row without an air-quality
        // reading; the windows row stays because the Polestar 2 baseline permits it.
        #expect(titles(of: menu) == [
            "Unlock Doors", "<separator>", "Vent Windows", "Charge Now", "<climate>",
            "Flash Lights", "Honk & Flash",
        ])
        #expect(menu.items.allSatisfy { $0.isSeparatorItem || $0.target === probe })
    }

    private func titles(of menu: NSMenu) -> [String] {
        menu.items.map { item in
            if item.isSeparatorItem { return "<separator>" }
            if item.title.hasPrefix("Start Climate (") { return "<climate>" }
            return item.title
        }
    }

    private func actions(of menu: NSMenu) -> [Selector?] {
        menu.items.map { $0.isSeparatorItem ? nil : $0.action }
    }

    private func makeState(modelName: String, isLocked: Bool) -> VehicleState {
        var state = VehicleState(
            energy: EnergyAndChargingSnapshot(batteryPercentage: 80),
            identity: VehicleIdentitySnapshot(
                availability: .unknown, modelName: modelName, vin: "YVCONTEXTMENU001"),
            freshness: SnapshotFreshness(fetchedAt: Date(timeIntervalSince1970: 0), readingObservations: [:]))
        state.exteriorStatus = ExteriorSnapshot(
            openings: [], isLocked: isLocked, alarmTriggered: false)
        return state
    }
}
