import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.serialized)
@MainActor
struct CommandPaletteCommandsTests {
    private func palette(locked: Bool?, features: Set<AppFeature>, age: TimeInterval = 0, busy: Bool = false) -> CommandPaletteCommands {
        let suite = TestDefaults.suite("io.kheirallah.hisingen.tests.palette.\(UUID())")
        let preferences = PreferencesStore(defaults: UserDefaults(suiteName: suite)!, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
        preferences.features = FeatureSelection(enabled: preferences.features.enabled.union(features))
        let date = Date().addingTimeInterval(-age)
        var state = vehicle(target: 80, brand: .polestar,
                            exteriorStatus: ExteriorSnapshot(openings: [], isLocked: locked, alarmTriggered: false),
                            fetchedAt: date, reportedAt: date)
        state.freshness.readingDates[.locks] = date
        return CommandPaletteCommands(gate: ControlsCommandGate(
            state: state, brand: .polestar, preferences: preferences, remoteCommandInProgress: busy,
            inFlightCommandID: busy ? "lock" : nil, onRemoteCommand: { _ in }
        ))
    }

    private func ids(_ palette: CommandPaletteCommands) -> Set<String> { Set(palette.offers().map(\.item.id)) }

    @Test func aCurrentReadingOffersTheVerbThatFits() {
        let locked = ids(palette(locked: true, features: [.remoteLocks]))
        #expect(locked.contains("cmd:unlock") && !locked.contains("cmd:lock"))
    }

    @Test func anOldReadingOffersBoth() {
        let stale = ids(palette(locked: true, features: [.remoteLocks], age: 7_200))
        #expect(stale.isSuperset(of: ["cmd:lock", "cmd:unlock"]))
    }

    @Test func aSwitchedOffFeatureIsNotListed() {
        #expect(palette(locked: true, features: []).offers().isEmpty)
    }

    @Test func aBusyCarDimsTheCommandAndSaysWhy() throws {
        let item = try #require(palette(locked: true, features: [.remoteLocks], busy: true)
            .offers().first { $0.item.id == "cmd:unlock" }?.item)
        #expect(!item.isEnabled)
        #expect(item.subtitle == CommandAvailability.unavailableWhileBusy.shortReason)
    }

    @Test func limitValuesWaitForAQueryAndSkipTheCurrentOne() throws {
        let commands = palette(locked: true, features: [.remoteCharging])
        let items = commands.offers().map(\.item)
        let limits = items.filter { $0.id.hasPrefix("cmd:set-charge-target:") }
        #expect(!limits.isEmpty)
        #expect(!limits.contains { $0.id == "cmd:set-charge-target:80" })
        #expect(CommandPaletteSearch.filter(items, query: "").allSatisfy { !$0.searchOnly })
        #expect(CommandPaletteSearch.filter(items, query: "90").contains { $0.id == "cmd:set-charge-target:90" })
        #expect(commands.command(for: "cmd:set-charge-target:90") == .setChargeTarget(90))
    }
}
