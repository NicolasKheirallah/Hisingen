import Foundation
@testable import HisingenSupport

/// What the Home Assistant component reports about solar charging. Hisingen reads it and never
/// writes to the solar controller.
struct HomeSolarStatus: Equatable, Sendable {
    /// The component reports every minute, so five minutes means it has stopped.
    static let staleAfter: TimeInterval = 300

    var chargerID: String
    var state: String
    var controller: String?
    var limiter: String?
    var limiterTarget: String?
    var surplusWatts: Double?
    var acceptedAmps: Int?
    var requestedAmps: Int?
    var requestedAt: Date?
    var maximumAmps: Int?
    var meterReportedAt: Date?
    var updatedAt: Date?
    /// Home Assistant no longer lists the sensor; these are the last values it had.
    var isMissing = false

    init(entity: HAEntityState, chargerID: String) {
        let attributes = entity.attributes
        func amps(_ key: String) -> Int? { attributes[key]?.doubleValue.flatMap { Int(exactly: $0.rounded()) } }
        func date(_ key: String) -> Date? { attributes[key]?.stringValue.flatMap(HATimestamp.parse) }
        self.chargerID = chargerID
        state = entity.state
        controller = attributes["controller"]?.stringValue
        limiter = attributes["limiter"]?.stringValue
        limiterTarget = attributes["limiter_target"]?.stringValue
        surplusWatts = attributes["surplus_w"]?.doubleValue
        acceptedAmps = amps("limit_a")
        requestedAmps = amps("requested_a")
        requestedAt = date("requested_at")
        maximumAmps = amps("maximum_current")
        meterReportedAt = date("meter_reported_at")
        updatedAt = date("updated_at") ?? entity.freshestTimestamp
    }

    /// The status to keep after a read: a sensor that vanishes while solar charging was on is
    /// remembered, because the charger may still hold its limit.
    static func updated(_ previous: HomeSolarStatus?, entity: HAEntityState?, chargerID: String) -> HomeSolarStatus? {
        if let entity { return HomeSolarStatus(entity: entity, chargerID: chargerID) }
        guard var previous, previous.chargerID == chargerID, previous.isActive else { return nil }
        previous.isMissing = true
        return previous
    }

    var isActive: Bool { state != "off" && state != "unavailable" && state != "unknown" }

    func isStale(now: Date, isConnected: Bool) -> Bool {
        guard isConnected, !isMissing, let updatedAt else { return true }
        return now.timeIntervalSince(updatedAt) > Self.staleAfter
    }

    /// Whether the charger may be holding a current below its normal one.
    var mayRetainLimit: Bool {
        guard isActive, let maximumAmps else { return false }
        return [acceptedAmps, requestedAmps].contains { $0.map { $0 < maximumAmps } ?? false }
    }

    var stateText: String {
        switch state {
        case "plan_running": return L10n.text("A charging plan has the charger")
        case "waiting_for_car": return L10n.text("Waiting for the car")
        case "waiting_for_sun": return L10n.text("Waiting for spare solar power")
        case "starting": return L10n.text("Starting")
        case "charging": return L10n.text("Charging")
        case "holding_minimum": return L10n.text("Holding the lowest current")
        case "car_finished": return L10n.text("The car has finished")
        case "charger_unavailable": return L10n.text("The charger is unavailable in Home Assistant.")
        case "no_grid_reading": return L10n.text("No current meter reading")
        default: return state
        }
    }

    var controllerText: String {
        controller == "plan" ? L10n.text("Charging plan") : L10n.text("Solar charging in Home Assistant")
    }

    var recoveryText: String {
        let amps = maximumAmps.map(String.init) ?? "16"
        let target = limiterTarget ?? "?"
        if limiter == "easee" {
            return L10n.format("To lift the limit, run hisingen_home_charging.stop_solar_charging in Home Assistant. If that fails, run easee.set_charger_dynamic_limit for %@ with %@ A, or unplug the cable, which drops the temporary limit.", target, amps)
        }
        return L10n.format("To lift the limit, run hisingen_home_charging.stop_solar_charging in Home Assistant. If that fails, set %@ to %@ A and turn the charging switch on. The charger keeps this limit after Home Assistant stops.", target, amps)
    }
}

/// One failure the component worked through on a copy of its state, without sending anything.
struct HomeSolarRehearsal: Equatable, Sendable, Identifiable {
    var failure: String
    var fallback: String
    var afterSeconds: Int
    var limitAmps: Int?
    var limitMayRemain: Bool
    var id: String { failure }

    static func parse(_ response: HAJSONValue?) -> [HomeSolarRehearsal] {
        (response?.objectValue?["scenarios"]?.arrayValue ?? []).compactMap { entry in
            guard let object = entry.objectValue, let failure = object["failure"]?.stringValue,
                  let fallback = object["fallback"]?.stringValue else { return nil }
            return HomeSolarRehearsal(
                failure: failure, fallback: fallback,
                afterSeconds: object["after_s"]?.doubleValue.flatMap { Int(exactly: $0.rounded()) } ?? 0,
                limitAmps: object["limit_a"]?.doubleValue.flatMap { Int(exactly: $0.rounded()) },
                limitMayRemain: object["limit_may_remain"]?.boolValue ?? false)
        }
    }

    var failureText: String {
        switch failure {
        case "meter_loss": return L10n.text("The meter goes silent")
        case "home_assistant_restart": return L10n.text("Home Assistant restarts")
        case "charger_unavailable": return L10n.text("The charger is unavailable")
        default: return failure
        }
    }

    var fallbackText: String {
        switch fallback {
        case "pauses":
            // The component trusts a meter for five minutes after its last report.
            let minutes = (Int(HomeSolarStatus.staleAfter) + afterSeconds) / 60
            return L10n.format("Solar charging pauses the charger about %@ after the last meter report.",
                               Format.shortDuration(minutes: minutes))
        case "no_change": return L10n.text("Nothing changes.")
        case "keeps_limit": return L10n.text("No commands are sent while Home Assistant is down.")
        case "sends_nothing": return L10n.text("No commands are sent until the charger is back.")
        case "plan_unaffected": return L10n.text("The plan does not read the meter and carries on.")
        case "plan_resumes": return L10n.text("Home Assistant restores the plan after the restart.")
        case "plan_sends_nothing": return L10n.text("The plan sends nothing until the charger is back.")
        default: return fallback
        }
    }

    var limitText: String {
        guard limitMayRemain, let limitAmps else { return L10n.text("No lowered limit remains.") }
        return L10n.format("A limit of %@ A may remain.", String(limitAmps))
    }
}
