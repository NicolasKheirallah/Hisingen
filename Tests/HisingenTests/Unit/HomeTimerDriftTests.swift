import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Stored charger timer drift")
@MainActor
struct HomeTimerDriftTests {
    private let stockholm = TimeZone(identifier: "Europe/Stockholm")!
    private let now = Date(timeIntervalSince1970: 1_800_000_000)
    private let night = HomeTimerIntent.Window(startMinute: 23 * 60, stopMinute: 6 * 60)

    private func compare(_ stored: [HomeTimerIntent.Window]?, zone: String? = "Europe/Stockholm",
                         home: String = "Europe/Stockholm") -> HomeTimerDrift {
        HomeTimerDrift.compare(
            HomeTimerIntent(chargerID: "A", windows: [night], timeZoneIdentifier: stockholm.identifier),
            stored: stored, storedZone: zone.flatMap(TimeZone.init(identifier:)),
            homeZone: TimeZone(identifier: home)!, now: now)
    }

    @Test func theSameHoursOnTheSameClockMatchUnderAnyName() {
        #expect(compare([night]) == .matches)
        #expect(compare([night], zone: "Europe/Oslo") == .matches)
    }

    @Test func changedOrSwitchedOffHoursAreDrift() {
        let shifted = HomeTimerIntent.Window(startMinute: 22 * 60, stopMinute: 5 * 60)
        #expect(compare([shifted]) == .hoursDiffer(stored: [shifted]))
        #expect(compare([]) == .hoursDiffer(stored: []))
    }

    @Test func anotherClockIsDriftIncludingOneThatOnlyDiffersAfterAClockChange() {
        #expect(compare([night], zone: "UTC") == .zoneDiffers(stored: "GMT"))
        #expect(compare([night], home: "Europe/London") == .zoneDiffers(stored: "Europe/Stockholm"))
        // Lagos keeps winter time all year, so it agrees with Stockholm only in winter.
        #expect(compare([night], zone: "Africa/Lagos") == .zoneDiffers(stored: "Africa/Lagos"))
    }

    @Test func anUnreadableTimerIsUnverified() {
        #expect(compare(nil) == .unverified)
        #expect(compare([night], zone: nil) == .unverified)
    }

    @Test func savedHoursSurviveARestartAndAreErased() {
        let scoped = ScopedPreferences(label: "TimerIntent")
        let store = HomeChargingStore(defaults: scoped.defaults, keychain: scoped.keychain)
        let intent = HomeTimerIntent(chargerID: "A", windows: [night], timeZoneIdentifier: stockholm.identifier)
        store.setTimerIntent(intent, chargerID: "A")
        #expect(store.timerIntent(chargerID: "A") == intent)
        _ = store.eraseAll()
        #expect(store.timerIntent(chargerID: "A") == nil)
    }
}
