import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// What the panel states about the car: nothing it was not told, nothing past its time, and nothing
/// that identifies the car while redaction is on.
@Suite(.serialized)
@MainActor
struct PanelTruthTests {
    private func store() -> PreferencesStore {
        let suite = TestDefaults.suite("io.kheirallah.hisingen.tests.truth.\(UUID())")
        return PreferencesStore(defaults: UserDefaults(suiteName: suite)!, keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID())"))
    }

    private func climate(minutes: Int?) -> VehicleClimateStatus {
        VehicleClimateStatus(activity: .heating, timeRemainingMinutes: minutes, timerTriggered: false,
                             interiorTemperatureCelsius: nil, requestedTemperatureCelsius: nil,
                             driverSeatHeatingLevel: nil, passengerSeatHeatingLevel: nil,
                             steeringWheelHeatingLevel: nil)
    }

    // MARK: Readings

    @Test func startingClimateInventsNoTimeLeft() {
        let start = RemoteCommand.startClimate(temperatureCelsius: 21, frontLeftSeat: .off, frontRightSeat: .off,
                                               rearLeftSeat: .off, rearRightSeat: .off, steeringWheel: .off)
        var state = vehicle()
        start.descriptor.optimisticPatch(&state, Date(), .polestar)
        #expect(state.climateStatus?.timeRemainingMinutes == nil)
    }

    @Test func climateTimeCountsDownFromTheCarsReport() throws {
        let reported = Date(timeIntervalSince1970: 1_800_000_000)
        var state = vehicle(climateStatus: climate(minutes: 30), fetchedAt: reported, reportedAt: reported)
        state.freshness.readingDates[.climateStatus] = reported
        #expect(state.climateMinutesRemaining(now: reported) == 30)
        #expect(state.climateMinutesRemaining(now: reported.addingTimeInterval(600)) == 20)
        #expect((state.climateMinutesRemaining(now: reported.addingTimeInterval(3_600)) ?? 0) == 0)
    }

    @Test func warningKindDoesNotDependOnTheLanguage() {
        for language in ["en", "sv", "zh"] {
            L10n.withInterfaceLanguageOverride(language) {
                #expect(vehicle(battery: 4).stateSummary.kind == .lowBattery)
                #expect(vehicle(exteriorStatus: ExteriorSnapshot(openings: [], isLocked: false, alarmTriggered: false))
                    .stateSummary.kind == .unlocked)
            }
        }
    }

    @Test func climateFaultsReadAsWords() {
        #expect(VehicleClimateStatus.climateErrorName("ERROR_TYPE_NO_START_NEEDED") == nil)
        #expect(VehicleClimateStatus.climateErrorName("ERROR_TYPE_BATTERY_LOW") == L10n.text("Battery too low"))
        #expect(VehicleClimateStatus.climateErrorName("ERROR_TYPE_NEW")?.contains("ERROR_TYPE_NEW") == true)
    }

    // MARK: Charging window

    private var stockholm: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        return calendar
    }

    private func at(_ day: Int, _ hour: Int) -> Date {
        stockholm.date(from: DateComponents(year: 2026, month: 12, day: day, hour: hour))!
    }

    @Test func aWindowOpenSinceLastNightIsStillOnTheDayLine() {
        let night = VehicleSchedule(kind: .globalCharging, startHour: 22, startMinute: 0, endHour: 6, endMinute: 0, isActive: true)
        #expect(PlanTimeline.openWindowEnd(of: night, at: at(10, 2), calendar: stockholm) == at(10, 6))
        #expect(PlanTimeline.openWindowEnd(of: night, at: at(10, 23), calendar: stockholm) == at(11, 6))
        #expect(PlanTimeline.openWindowEnd(of: night, at: at(10, 12), calendar: stockholm) == nil)
        let off = VehicleSchedule(kind: .globalCharging, startHour: 22, startMinute: 0, endHour: 6, endMinute: 0, isActive: false)
        #expect(PlanTimeline.openWindowEnd(of: off, at: at(10, 2), calendar: stockholm) == nil)
    }

    /// A saved location carries its own timers. The day line showed the next one and not the one running.
    @Test func anOpenWindowAtASavedLocationIsOnTheDayLine() {
        let night = VehicleSchedule(kind: .locationCharging, startHour: 22, startMinute: 0, endHour: 6, endMinute: 0,
                                    weekdays: [.wednesday, .thursday], isActive: true)
        let once = VehicleSchedule(kind: .locationCharging, startHour: 1, startMinute: 0, endHour: 4, endMinute: 0,
                                   isActive: true, oneShotDate: at(10, 1))
        var state = vehicle()
        state.energy.locations = [ChargeLocationSnapshot(
            id: "home", alias: "Home", latitude: nil, longitude: nil, ampLimit: nil, minimumSoc: nil,
            optimisedChargingEnabled: nil, optimisedChargingMode: 0, kind: 2, chargeTimers: [night, once])]
        #expect(PlanTimeline.openWindowEnds(for: state, at: at(10, 2), calendar: stockholm) == [at(10, 4), at(10, 6)])
        #expect(PlanTimeline.openWindowEnds(for: state, at: at(10, 12), calendar: stockholm).isEmpty)
    }

    @Test func aLimitTheLocationDidNotReportIsNotCalledTheVehicleDefault() {
        func location(_ amps: Int?) -> ChargeLocationSnapshot {
            ChargeLocationSnapshot(id: "a", alias: "", latitude: nil, longitude: nil, ampLimit: amps, minimumSoc: nil,
                                   optimisedChargingEnabled: nil, optimisedChargingMode: 1, kind: 2)
        }
        #expect(location(nil).ampLimitText == L10n.text("Not reported"))
        #expect(location(0).ampLimitText == L10n.text("Vehicle default"))
        #expect(location(16).ampLimitText == Format.amps(16))
        #expect(location(0).setAmpLimit == nil)
    }

    @Test func aClimateTimerHasNoWindow() {
        let timer = VehicleSchedule(kind: .climate, startHour: 7, startMinute: 0, endHour: nil, endMinute: nil,
                                    weekdays: [.thursday], isActive: true)
        #expect(PlanTimeline.openWindowEnd(of: timer, at: at(10, 7), calendar: stockholm) == nil)
    }

    // MARK: Car switcher

    @Test func menuNumbersAreTheOnesTheShortcutOpens() {
        let preferences = store()
        let fleet = FleetSnapshot(cars: [CarSummary(vin: "ZZZ", title: "Zulu"), CarSummary(vin: "AAA", title: "Alpha")],
                                  configuredVINs: ["MMM"], snapshots: ["AAA": vehicle(vin: "AAA")])
        let entries = VehicleMenuEntry.entries(fleet: fleet, activeVin: "AAA", preferences: preferences)
        #expect(entries.map(\.vin) == fleet.vehicles)
        #expect(entries.map(\.shortcutDigit) == [1, 2, 3])
        #expect(entries.filter(\.isActive).map(\.vin) == ["AAA"])
    }

    @Test func theTenthCarHasNoShortcut() {
        let vins = (0..<11).map { "CAR\($0)" }
        let entries = VehicleMenuEntry.entries(fleet: FleetSnapshot(configuredVINs: vins), activeVin: nil, preferences: store())
        #expect(entries.last?.shortcutDigit == nil)
        #expect(entries[8].shortcutDigit == 9)
    }

    @Test func batteryIsRoundedAsOnNow() {
        #expect(VehicleMenuEntry.level(of: vehicle(battery: 72.6)) == Format.percent(73))
    }

    // MARK: Redaction

    @Test func redactionHidesThePlateTheVinAndTheReportName() {
        let vin = "YSMPLATETEST12345"
        #expect(InfoTabView.heroPlate("ABC123", beside: "Polestar 2", redacted: true) == nil)
        #expect(InfoTabView.heroPlate("ABC123", beside: "Polestar 2", redacted: false) == "ABC123")
        let preferences = store()
        preferences.privacyRedactionEnabled = true
        #expect(!preferences.exportVINComponent(vin).contains(vin.prefix(3)))
        #expect(!ChargingHistoryExport.filename(vin: vin, extension: "csv", preferences: preferences).contains(vin.prefix(3)))
        let fleet = FleetSnapshot(configuredVINs: [vin], activeState: vehicle(vin: vin, registrationNo: "ABC123"))
        for entry in VehicleMenuEntry.entries(fleet: fleet, activeVin: vin, preferences: preferences) {
            #expect(!entry.label.contains(vin) && !entry.label.contains("ABC123"))
        }
        #expect(!VehicleMenuEntry.name(vin: vin, fleet: FleetSnapshot(configuredVINs: [vin]), preferences: preferences).contains(vin))
    }
}
