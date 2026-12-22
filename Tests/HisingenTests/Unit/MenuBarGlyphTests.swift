import AppKit
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Which drawing the menu bar shows for a set of signals – the drawable half of
/// `MenuBarIconState`'s priority machine – and what each drawing must hold to.
@Suite
struct MenuBarGlyphTests {

    @Test
    func restingStateUsesTheNormalGlyph() {
        #expect(MenuBarGlyph.resolve(inputs: MenuBarIconInputs(), offline: false) == .normal)
    }

    @Test
    func offlineWinsOverEverythingElse() {
        // No data (or stale data) is the loudest statement the bar can make –
        // even a charging fault cannot be drawn on top of "not connected".
        let inputs = MenuBarIconInputs(
            isCharging: true, pluggedIn: true, climateActive: true, alarmTriggered: true
        )
        #expect(MenuBarGlyph.resolve(inputs: inputs, offline: true) == .offline)
    }

    @Test
    func criticalWarningUsesTheWarningGlyph() {
        #expect(MenuBarGlyph.resolve(inputs: MenuBarIconInputs(alarmTriggered: true), offline: false) == .warning)
        #expect(MenuBarGlyph.resolve(inputs: MenuBarIconInputs(chargingFault: true, pluggedIn: true), offline: false) == .warning)
    }

    @Test
    func chargingOutranksCompletionClimateAndConnected() {
        let inputs = MenuBarIconInputs(
            isCharging: true, chargingRecentlyCompleted: true,
            pluggedIn: true, climateActive: true
        )
        #expect(MenuBarGlyph.resolve(inputs: inputs, offline: false) == .charging)
    }

    @Test
    func completionShowsTheFullyChargedGlyphOnlyAfterChargingStops() {
        let done = MenuBarIconInputs(chargingRecentlyCompleted: true, pluggedIn: true)
        #expect(MenuBarGlyph.resolve(inputs: done, offline: false) == .fullyCharged)
    }

    @Test
    func climateOutranksConnectedButNotCharging() {
        let preconditioning = MenuBarIconInputs(pluggedIn: true, climateActive: true)
        #expect(MenuBarGlyph.resolve(inputs: preconditioning, offline: false) == .climateActive)

        let charging = MenuBarIconInputs(isCharging: true, pluggedIn: true, climateActive: true)
        #expect(MenuBarGlyph.resolve(inputs: charging, offline: false) == .charging)
    }

    @Test
    func pluggedInIdleUsesThePluggedInGlyph() {
        #expect(MenuBarGlyph.resolve(inputs: MenuBarIconInputs(pluggedIn: true), offline: false) == .pluggedIn)
    }

    @Test
    func aRemoteCommandShimmersTheCurrentGlyphInsteadOfReplacingIt() {
        let charging = MenuBarIconInputs(isCharging: true, pluggedIn: true)
        let busy = MenuBarIconInputs(isCharging: true, pluggedIn: true, remoteCommandInProgress: true)
        #expect(MenuBarGlyph.resolve(inputs: busy, offline: false) == MenuBarGlyph.resolve(inputs: charging, offline: false))
    }

    @Test
    func connectionGlyphsDisabledCollapseToTheRestingCar() {
        // Mirrors the legacy `includeConnection: false` gate: with "Charging
        // details" off, charging/plugged/completion artwork hides.
        let charging = MenuBarIconInputs(isCharging: true, pluggedIn: true)
        #expect(MenuBarGlyph.resolve(inputs: charging, offline: false, connectionGlyphsEnabled: false) == .normal)
        let completed = MenuBarIconInputs(chargingRecentlyCompleted: true, pluggedIn: true)
        #expect(MenuBarGlyph.resolve(inputs: completed, offline: false, connectionGlyphsEnabled: false) == .normal)

        // Climate and warnings are not connection details – they still surface.
        let preconditioning = MenuBarIconInputs(pluggedIn: true, climateActive: true)
        #expect(MenuBarGlyph.resolve(inputs: preconditioning, offline: false, connectionGlyphsEnabled: false) == .climateActive)
        #expect(MenuBarGlyph.resolve(inputs: MenuBarIconInputs(alarmTriggered: true), offline: false, connectionGlyphsEnabled: false) == .warning)
    }

    @Test
    func everyStateHasItsOwnDrawingInsideTheCanvas() {
        var drawings: [CGPath] = []
        for glyph in MenuBarGlyph.allCases {
            let outline = glyph.outline
            #expect(!outline.isEmpty, "\(glyph)")
            #expect(CGRect(origin: .zero, size: MenuBarGlyph.canvas).contains(outline.boundingBoxOfPath), "\(glyph)")
            #expect(!drawings.contains(outline), "\(glyph) repeats another state")
            drawings.append(outline)
        }
    }

    @Test
    func theChargeLineFillsWithTheLevelAndStaysEmptyWhenTheLevelIsUnknown() {
        let full = MenuBarGlyph.chargeLine
        #expect(MenuBarGlyph.normal.filledLine(level: 50).width == full.width / 2)
        #expect(MenuBarGlyph.charging.filledLine(level: 140) == full)
        #expect(MenuBarGlyph.normal.filledLine(level: nil).isEmpty)
        #expect(MenuBarGlyph.offline.filledLine(level: 80).isEmpty)
    }

    @MainActor
    @Test
    func aReadingThatDrawsTheSameLineReusesTheImage() {
        let provider = MenuBarGlyphImageProvider()
        let image = provider.image(for: .charging, level: 60)
        #expect(provider.image(for: .charging, level: 60.4) === image)
        #expect(provider.image(for: .charging, level: 65) !== image)
        #expect(image.isTemplate)
        #expect(!provider.image(for: .charging, level: 60, tint: .systemGreen).isTemplate)
    }
}
