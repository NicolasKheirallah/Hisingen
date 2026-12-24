import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Automation pause, conflicts and rehearsal")
@MainActor
struct AutomationRuleCheckTests {
    private let vin = "YSMRULECHECKTEST01"
    private let other = "YSMRULECHECKTEST02"
    private let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        return calendar
    }()

    private func at(_ month: Int, _ day: Int, _ hour: Int, _ minute: Int = 0) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: month, day: day, hour: hour, minute: minute))!
    }

    private func place(_ id: String, _ latitude: Double?, _ longitude: Double?) -> ChargeLocationSnapshot {
        ChargeLocationSnapshot(id: id, alias: id, latitude: latitude, longitude: longitude, ampLimit: 0, minimumSoc: 0,
                               optimisedChargingEnabled: false, optimisedChargingMode: 0, kind: 2)
    }

    private func rules(_ schedules: [ScheduledCommand] = [], _ locations: [LocationTrigger] = [],
                       _ conditions: [ConditionTrigger] = [], routines: [CommandRoutine] = []) -> [AutomationRule] {
        AutomationRule.all(schedules: schedules, locations: locations, conditions: conditions, routines: routines)
    }

    private func conflicts(_ rules: [AutomationRule], places: [ChargeLocationSnapshot] = [], now: Date? = nil) -> [AutomationConflict.Kind] {
        AutomationConflict.find(in: rules, places: places, knownVINs: [vin, other], now: now ?? at(11, 10, 12), calendar: calendar).map(\.kind)
    }

    // MARK: Pause

    @Test func aPausedOccurrenceStaysSkippedAfterThePauseEnds() async {
        let harness = PauseHarness(now: at(11, 18, 7, 40))
        harness.preferences.scheduledCommands = [ScheduledCommand(hour: 7, minute: 30, command: .lock, targetVIN: vin)]
        harness.pauses.vehicles[vin] = AutomationPause(from: at(11, 10, 0), until: at(11, 18, 7, 35))
        await harness.controller.evaluate()
        #expect(harness.sent.isEmpty)
        harness.pauses = AutomationPauses()
        await harness.controller.evaluate()
        #expect(harness.sent.isEmpty, "a skipped occurrence is not caught up")
        #expect(harness.preferences.scheduledCommands.first?.isEnabled == true)
    }

    @Test func aPauseHoldsOnlyTheCarItNames() {
        var pauses = AutomationPauses(vehicles: [vin: AutomationPause(from: at(11, 1, 0), until: at(11, 8, 0))])
        #expect(pauses.skips(vin: vin, due: at(11, 2, 8), now: at(11, 2, 8)))
        #expect(!pauses.skips(vin: other, due: at(11, 2, 8), now: at(11, 2, 8)))
        #expect(!pauses.skips(vin: vin, due: at(11, 8, 1), now: at(11, 8, 1)))
        pauses.all = AutomationPause(from: at(11, 1, 0), until: at(11, 20, 0))
        #expect(pauses.active(for: vin, at: at(11, 2, 0))?.until == at(11, 20, 0))
        #expect(pauses.skips(vin: other, due: at(11, 2, 8), now: at(11, 2, 8)))
    }

    @Test func pausesSurviveARelaunchAndAnEraseTakesOnlyThatCar() {
        let defaults = UserDefaults(suiteName: "pause-\(UUID().uuidString)")!
        let preferences = PreferencesStore(defaults: defaults)
        let now = Date(timeIntervalSince1970: Date().timeIntervalSince1970.rounded())
        let pause = AutomationPause(from: now, until: now.addingTimeInterval(3_600))
        preferences.automationPauses = AutomationPauses(all: pause, vehicles: [vin: pause, other: pause])
        #expect(PreferencesStore(defaults: defaults).automationPauses.vehicles.count == 2)
        preferences.clearLocalVehicleDefaults(for: vin)
        #expect(preferences.automationPauses == AutomationPauses(all: pause, vehicles: [other: pause]))
    }

    @Test func aReadingDuringAPauseDoesNotFireWhenItEnds() async {
        let preferences = PreferencesStore(defaults: UserDefaults(suiteName: "pause-\(UUID().uuidString)")!)
        preferences.conditionTriggers = [ConditionTrigger(event: .batteryBelow, batteryPercent: 50, command: .lock)]
        @MainActor final class Pause { var isOn = true }
        let pause = Pause()
        var sent = 0
        let controller = ConditionTriggerController(
            preferences: preferences, send: { _, _ in sent += 1; return .sent }, runRoutine: { _, _ in .sent },
            currentPrice: { nil }, isPaused: { _ in pause.isOn })
        for level in [60.0, 40.0] { await controller.vehicleStateDidUpdate(vehicle(battery: level)) }
        pause.isOn = false
        await controller.vehicleStateDidUpdate(vehicle(battery: 39))
        #expect(sent == 0)
        for level in [60.0, 40.0] { await controller.vehicleStateDidUpdate(vehicle(battery: level)) }
        #expect(sent == 1)
    }

    @Test func aCalendarEventWhoseStartFellInThePauseIsSkipped() {
        let event = CalendarPreconditioningEvent(identifier: "a", title: "Work", startDate: at(11, 18, 8), isAllDay: false)
        let skipped = CalendarPreconditioningPlanner.paused([event], leadTimeMinutes: 30) { $0 < at(11, 18, 7, 45) }
        #expect(skipped == [event])
        #expect(CalendarPreconditioningPlanner.paused([event], leadTimeMinutes: 30) { $0 < at(11, 18, 7) }.isEmpty)
    }

    // MARK: Conflicts

    @Test func oppositeSchedulesCloseTogetherAreFlagged() {
        func pair(_ minute: Int, days: Set<Int> = []) -> [AutomationRule] {
            rules([ScheduledCommand(hour: 22, minute: 0, command: .startChargingOverride, targetVIN: vin),
                   ScheduledCommand(hour: 22, minute: minute, weekdays: days, command: .stopChargingOverride, targetVIN: vin)])
        }
        #expect(conflicts(pair(10)) == [.certain(at: at(11, 10, 22))])
        #expect(conflicts(pair(40)).isEmpty)
        #expect(conflicts(pair(10, days: [2])) == [.certain(at: at(11, 16, 22))], "only the shared Monday counts")
    }

    @Test func midnightDoesNotHideAMeeting() {
        let found = conflicts(rules([ScheduledCommand(hour: 23, minute: 55, command: .startChargingOverride, targetVIN: vin),
                                     ScheduledCommand(hour: 0, minute: 5, command: .stopChargingOverride, targetVIN: vin)]))
        #expect(found == [.certain(at: at(11, 10, 23, 55))])
    }

    @Test func aClockChangeCanMoveTwoSchedulesTogether() {
        // On 28 March 2027 the hour from 02:00 to 03:00 does not exist, so 02:20 runs at 03:00.
        let found = conflicts(rules([ScheduledCommand(hour: 2, minute: 20, command: .startChargingOverride, targetVIN: vin),
                                     ScheduledCommand(hour: 3, minute: 5, command: .stopChargingOverride, targetVIN: vin)]))
        guard case .clockChange(let date)? = found.first else { Issue.record("not flagged: \(found)"); return }
        #expect(calendar.dateComponents([.year, .month, .day], from: date) == DateComponents(year: 2027, month: 3, day: 28))
    }

    @Test func otherCarsAlikeCommandsAndDisabledRulesDoNotCompete() {
        let start = ScheduledCommand(hour: 22, minute: 0, command: .startChargingOverride, targetVIN: vin)
        #expect(conflicts(rules([start, ScheduledCommand(hour: 22, minute: 0, command: .stopChargingOverride, targetVIN: other)])).isEmpty)
        #expect(conflicts(rules([start, ScheduledCommand(hour: 22, minute: 0, command: .lock, targetVIN: vin)])).isEmpty)
        #expect(conflicts(rules([start, ScheduledCommand(hour: 22, minute: 0, command: .stopChargingOverride, isEnabled: false, targetVIN: vin)])).isEmpty)
        let routine = CommandRoutine(name: "Off", steps: [.lock, .stopChargingOverride])
        #expect(conflicts(rules([start, ScheduledCommand(hour: 22, minute: 0, command: .lock, targetVIN: vin, routineID: routine.id)],
                                routines: [routine])).count == 1, "a routine's steps count")
    }

    @Test func placesThatCannotBeToldApartAreIndeterminate() {
        let pair = rules([], [LocationTrigger(event: .arrival, locationID: "a", command: .startChargingOverride),
                              LocationTrigger(event: .arrival, locationID: "b", command: .stopChargingOverride)])
        #expect(conflicts(pair, places: [place("a", 57.7089, 11.9746), place("b", 57.7100, 11.9746)]) == [.unclearPlace])
        #expect(conflicts(pair, places: [place("a", 57.7089, 11.9746), place("b", nil, nil)]) == [.unclearPlace])
        #expect(conflicts(pair, places: [place("a", 57.7089, 11.9746), place("b", 57.6400, 11.94)]).isEmpty)
        let any = rules([], [LocationTrigger(event: .arrival, command: .startChargingOverride),
                             LocationTrigger(event: .arrival, locationID: "b", command: .stopChargingOverride)])
        #expect(conflicts(any) == [.certain(at: nil)])
    }

    // MARK: Rehearsal

    private func rehearse(_ rules: [AutomationRule], _ car: AutomationRehearsal.Car, prices: [AutomationRehearsal.PriceSample] = [],
                          from start: Date, to end: Date) -> AutomationRehearsal.Result {
        AutomationRehearsal.run(rules, cars: [car], prices: prices, over: DateInterval(start: start, end: end), calendar: calendar)
    }

    @Test func aDayOfReadingsShowsRunsAndRepeats() {
        let trigger = ConditionTrigger(event: .batteryBelow, batteryPercent: 50, command: .lock, isEnabled: false)
        let levels = [60.0, 49, 48, 47, 70, 45]
        let car = AutomationRehearsal.Car(vin: vin, battery: levels.enumerated().map {
            .init(at: at(11, 10, 1 + $0.offset), percent: $0.element, isPluggedIn: false)
        })
        let result = rehearse(rules([], [], [trigger]), car, from: at(11, 10, 0), to: at(11, 11, 0))
        #expect(result.events.map(\.at) == [at(11, 10, 2), at(11, 10, 6)], "an off rule is tried too")
        #expect(result.repeats[trigger.id] == 2)
        #expect(result.gaps.isEmpty)
    }

    @Test func theSameCommandJustSentIsHeldBack() {
        let first = ScheduledCommand(hour: 8, minute: 0, command: .stopClimate, targetVIN: vin)
        let second = ScheduledCommand(hour: 8, minute: 1, command: .stopClimate, targetVIN: vin)
        let result = rehearse(rules([first, second]), .init(vin: vin), from: at(10, 1, 0), to: at(10, 31, 0))
        #expect(result.events.filter { $0.ruleID == first.id && !$0.isHeldBack }.count == 30)
        #expect(result.events.filter { $0.ruleID == second.id && $0.isHeldBack }.count == 30)
    }

    @Test func missingInputsAreNamed() {
        let battery = ConditionTrigger(event: .pluggedIn, command: .lock)
        let price = ConditionTrigger(event: .priceBelow, command: .lock)
        let arrival = LocationTrigger(event: .arrival, command: .lock)
        let unknown = ScheduledCommand(hour: 8, minute: 0, command: .lock, targetVIN: other)
        let result = rehearse(rules([unknown], [arrival], [battery, price]), .init(vin: vin), from: at(11, 10, 0), to: at(11, 11, 0))
        #expect(result.gaps == [battery.id: .noBatteryReadings, price.id: .noPrices, arrival.id: .noPositions, unknown.id: .noVehicle])
        #expect(result.events.isEmpty)
        let late = AutomationRehearsal.Car(vin: vin, battery: [.init(at: at(11, 9, 0), percent: 50, isPluggedIn: false)])
        #expect(rehearse(rules([], [], [battery]), late, from: at(11, 1, 0), to: at(11, 11, 0)).gaps[battery.id] == .startsLate(at(11, 9, 0)))
    }

    @Test func arrivalsAndPricesReplayAsChanges() {
        let arrival = LocationTrigger(event: .arrival, command: .lock)
        let cheap = ConditionTrigger(event: .priceBelow, pricePerKwh: 1, command: .stopClimate)
        let car = AutomationRehearsal.Car(vin: vin, positions: [
            .init(at: at(11, 10, 7), latitude: 59.3, longitude: 18), .init(at: at(11, 10, 8), latitude: 57.7089, longitude: 11.9746),
            .init(at: at(11, 10, 9), latitude: 57.7089, longitude: 11.9746),
        ], places: [place("home", 57.7089, 11.9746)])
        let prices = [2.0, 0.5, 0.4, 3, 0.9].enumerated().map {
            AutomationRehearsal.PriceSample(at: at(11, 10, $0.offset), perKwh: $0.element, currency: "SEK")
        }
        let result = rehearse(rules([], [arrival], [cheap]), car, prices: prices, from: at(11, 10, 0), to: at(11, 11, 0))
        #expect(result.events.filter { $0.ruleID == arrival.id }.map(\.at) == [at(11, 10, 8)])
        #expect(result.events.filter { $0.ruleID == cheap.id }.map(\.at) == [at(11, 10, 1), at(11, 10, 4)])
        #expect(result.repeats == [arrival.id: 1, cheap.id: 1])
    }
}

@MainActor
private final class PauseHarness {
    let preferences = PreferencesStore(defaults: UserDefaults(suiteName: "pause-\(UUID().uuidString)")!)
    var sent: [RemoteCommand] = []
    var pauses = AutomationPauses()
    private(set) var controller: ScheduledCommandController!

    init(now: Date) {
        controller = ScheduledCommandController(
            preferences: preferences,
            send: { [unowned self] command, _ in sent.append(command); return .sent },
            isPaused: { [unowned self] vin, due, now in pauses.skips(vin: vin, due: due, now: now) },
            now: { now })
    }
}
