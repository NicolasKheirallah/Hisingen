import Foundation

/// Plays stored readings against the saved rules and says what would have run. It is a calculation
/// on this Mac: it has no way to send a command.
///
/// Rules that are switched off are included, because trying a rule before switching it on is the
/// point.
enum AutomationRehearsal {
    struct BatterySample: Equatable, Sendable {
        let at: Date
        let percent: Double?
        let isPluggedIn: Bool?
    }

    struct PositionSample: Equatable, Sendable {
        let at: Date
        let latitude: Double
        let longitude: Double
    }

    struct PriceSample: Equatable, Sendable {
        let at: Date
        let perKwh: Double
        let currency: String
    }

    struct Car: Sendable {
        let vin: String
        var battery: [BatterySample] = []
        var positions: [PositionSample] = []
        var places: [ChargeLocationSnapshot] = []
        var namedPlaces: [NamedPlace] = []
    }

    struct Event: Equatable, Identifiable, Sendable {
        let ruleID: UUID
        let vin: String?
        let at: Date
        /// The same command had just been sent to the car, so this one would have been held back.
        var isHeldBack = false

        var id: String { "\(ruleID)-\(vin ?? "")-\(at.timeIntervalSince1970)" }
    }

    enum Gap: Equatable, Sendable {
        case noBatteryReadings, noPositions, noPrices, noVehicle
        /// The extra requirements depend on readings that are not stored over time.
        case requirementsNotReplayed
        case notReplayed
        /// The stored readings begin more than a day into the period.
        case startsLate(Date)
    }

    struct Result: Equatable, Sendable {
        /// Oldest first.
        var events: [Event] = []
        /// Later readings that still met a condition and did not run it again.
        var repeats: [UUID: Int] = [:]
        var gaps: [UUID: Gap] = [:]
    }

    static func run(_ rules: [AutomationRule], cars: [Car], prices: [PriceSample],
                    over interval: DateInterval, calendar: Calendar) -> Result {
        var result = Result()
        func noteStart(_ dates: [Date], for rule: UUID) {
            guard let first = dates.min(), first.timeIntervalSince(interval.start) > 86_400 else { return }
            result.gaps[rule] = .startsLate(first)
        }
        for rule in rules {
            switch rule.trigger {
            case .schedule(let schedule):
                guard let vin = AutomationCommandPolicy.targetVIN(schedule.targetVIN, knownVINs: cars.map(\.vin)) else {
                    result.gaps[rule.id] = .noVehicle
                    continue
                }
                var day = calendar.startOfDay(for: interval.start)
                while day < interval.end {
                    if let date = schedule.fireDate(on: day, calendar: calendar), interval.contains(date) {
                        result.events.append(Event(ruleID: rule.id, vin: vin, at: date))
                    }
                    guard let next = calendar.date(byAdding: .day, value: 1, to: day) else { break }
                    day = next
                }
            case .location(let trigger):
                let watched = cars.filter { trigger.applies(to: $0.vin) }
                let usable = watched.filter {
                    !$0.positions.isEmpty && !(trigger.watchesNamedPlace ? $0.namedPlaces.isEmpty : $0.places.isEmpty)
                }
                if usable.isEmpty { result.gaps[rule.id] = .noPositions }
                noteStart(usable.compactMap(\.positions.first?.at), for: rule.id)
                for car in usable { replay(trigger, rule: rule.id, car: car, into: &result) }
            case .condition(let trigger) where trigger.event.watchesPrice:
                noteStart(prices.filter { $0.currency == trigger.currency }.prefix(1).map(\.at), for: rule.id)
                replay(trigger, rule: rule.id, prices: prices, cars: cars, into: &result)
            case .condition(let trigger) where !trigger.event.isReplayable:
                result.gaps[rule.id] = .notReplayed
            case .condition(let trigger):
                let watched = cars.filter { trigger.applies(to: $0.vin) }
                let usable = watched.filter { car in
                    trigger.event.watchesBattery ? car.battery.contains { $0.percent != nil } : car.battery.contains { $0.isPluggedIn != nil }
                }
                if usable.isEmpty { result.gaps[rule.id] = .noBatteryReadings }
                noteStart(usable.compactMap(\.battery.first?.at), for: rule.id)
                for car in usable { replay(trigger, rule: rule.id, car: car, into: &result) }
            }
        }
        for rule in rules {
            if case .condition(let trigger) = rule.trigger, trigger.requirements?.isEmpty == false, result.gaps[rule.id] == nil {
                result.gaps[rule.id] = .requirementsNotReplayed
            }
        }
        result.events = holdingBackRepeats(result.events.sorted { $0.at < $1.at }, rules: rules)
            .filter { interval.contains($0.at) }
        return result
    }

    private static func replay(_ trigger: LocationTrigger, rule: UUID, car: Car, into result: inout Result) {
        if trigger.watchesNamedPlace { return replayNamedPlace(trigger, rule: rule, car: car, into: &result) }
        var previous: ChargeLocationPresence?
        for (index, sample) in car.positions.enumerated() {
            let current = ChargeLocationPresence.resolve(
                location: VehicleLocation(latitude: sample.latitude, longitude: sample.longitude, timestamp: sample.at),
                locations: car.places, previous: previous)
            defer { previous = current }
            guard index > 0 else { continue }
            let change = ChargeLocationTransition.between(previous: previous, current: current)
            let place = trigger.event == .arrival ? change.arrival : change.departure
            if let place, trigger.watches(locationID: place.locationID) {
                result.events.append(Event(ruleID: rule, vin: car.vin, at: sample.at))
            } else if trigger.event == .arrival, change == .none, let current, trigger.watches(locationID: current.locationID) {
                result.repeats[rule, default: 0] += 1
            }
        }
    }

    private static func replayNamedPlace(_ trigger: LocationTrigger, rule: UUID, car: Car, into result: inout Result) {
        var previous: String?
        var lastRun: Date?
        for (index, sample) in car.positions.enumerated() {
            let current = NamedPlace.presence(latitude: sample.latitude, longitude: sample.longitude,
                                              in: car.namedPlaces, previous: previous)
            defer { previous = current }
            guard index > 0, current != previous,
                  (trigger.event == .arrival ? current : previous) == trigger.locationID else { continue }
            if let lastRun, sample.at.timeIntervalSince(lastRun) < NamedPlace.ruleCooldown { continue }
            lastRun = sample.at
            result.events.append(Event(ruleID: rule, vin: car.vin, at: sample.at))
        }
    }

    private static func replay(_ trigger: ConditionTrigger, rule: UUID, car: Car, into result: inout Result) {
        var battery: Double?
        var pluggedIn: Bool?
        for sample in car.battery {
            let newBattery = sample.percent ?? battery
            let newPlugged = sample.isPluggedIn ?? pluggedIn
            if trigger.fires(battery: battery, to: newBattery) || trigger.fires(pluggedIn: pluggedIn, to: newPlugged) {
                result.events.append(Event(ruleID: rule, vin: car.vin, at: sample.at))
            } else if battery != nil || pluggedIn != nil, trigger.holds(battery: newBattery, pluggedIn: newPlugged) {
                result.repeats[rule, default: 0] += 1
            }
            battery = newBattery
            pluggedIn = newPlugged
        }
    }

    private static func replay(_ trigger: ConditionTrigger, rule: UUID, prices: [PriceSample], cars: [Car],
                               into result: inout Result) {
        let usable = prices.filter { $0.currency == trigger.currency }
        guard !usable.isEmpty else { result.gaps[rule] = .noPrices; return }
        guard let vin = AutomationCommandPolicy.targetVIN(trigger.targetVIN, knownVINs: cars.map(\.vin)) else {
            result.gaps[rule] = .noVehicle
            return
        }
        var before: Bool?
        for price in usable {
            guard let met = trigger.isMet(price: price.perKwh) else { continue }
            if met, before == false {
                result.events.append(Event(ruleID: rule, vin: vin, at: price.at))
            } else if met, before == true {
                result.repeats[rule, default: 0] += 1
            }
            before = met
        }
    }

    /// The live app refuses the same single command to the same car within its cooldown. Routines
    /// pass their own checks and are not held back here.
    private static func holdingBackRepeats(_ events: [Event], rules: [AutomationRule]) -> [Event] {
        let commands = Dictionary(rules.filter { $0.commands.count == 1 }.map { ($0.id, $0.commands[0]) }, uniquingKeysWith: { first, _ in first })
        var sent: [String: Date] = [:]
        return events.map { event in
            guard let command = commands[event.ruleID], let vin = event.vin else { return event }
            let key = "\(vin)|\(command.identifier)"
            guard CommandCooldown.evaluate(command: command, lastSentAt: sent[key], now: event.at).isAllowed else {
                var held = event
                held.isHeldBack = true
                return held
            }
            sent[key] = event.at
            return event
        }
    }
}

private extension ConditionTrigger {
    /// Whether the readings meet the condition, regardless of how they got there.
    func holds(battery: Double?, pluggedIn: Bool?) -> Bool {
        switch event {
        case .batteryBelow: battery.map { $0 < Double(batteryPercent) } ?? false
        case .batteryAbove: battery.map { $0 >= Double(batteryPercent) } ?? false
        case .pluggedIn: pluggedIn == true
        case .unplugged: pluggedIn == false
        case .priceBelow, .priceAbove, .chargingStarted, .chargingStopped, .unlocked: false
        }
    }
}
