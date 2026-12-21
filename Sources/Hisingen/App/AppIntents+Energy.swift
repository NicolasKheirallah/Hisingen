import AppIntents
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

struct GetElectricityPriceIntent: AppIntent {
    static let title: LocalizedStringResource = "Get Electricity Price"
    static let description = IntentDescription("Returns what a kWh costs you now, in the currency of your price source.")
    static let openAppWhenRun = false

    @MainActor
    func perform() async throws -> some ProvidesDialog & ReturnsValue<Double> {
        let preferences = PreferencesStore.shared
        let price = try await EnergyShortcuts.price(preferences: preferences, at: Date())
        let text = L10n.format("%@/kWh", Format.currency(price.perKwh, symbol: chargingCurrency(price.currency) ?? price.currency))
        return .result(value: price.perKwh, dialog: IntentDialog(stringLiteral: L10n.format("Electricity costs %@ now.", text)))
    }
}

struct GetCheapestChargingWindowIntent: AppIntent {
    static let title: LocalizedStringResource = "Get Cheapest Charging Window"
    static let description = IntentDescription("Returns the start of the cheapest stretch of hours in the published prices.")
    static let openAppWhenRun = false

    @Parameter(title: "Hours", description: "How long to charge, in whole hours.", default: 3, inclusiveRange: (1, 12))
    var hours: Int

    @Parameter(title: "Finish By", description: "The latest time charging may end (optional)")
    var finishBy: Date?

    @MainActor
    func perform() async throws -> some ProvidesDialog & ReturnsValue<Date> {
        let window = try await EnergyShortcuts.cheapestWindow(preferences: .shared, hours: hours, finishBy: finishBy, now: Date())
        let response = L10n.format("The cheapest %d h start at %@.", hours, Format.dateTimeFormatter.string(from: window.start))
        return .result(value: window.start, dialog: IntentDialog(stringLiteral: response))
    }
}

struct GetHomeChargerStatusIntent: AppIntent {
    static let title: LocalizedStringResource = "Get Home Charger Status"
    static let description = IntentDescription("Returns what the paired home charger last reported.")
    static let openAppWhenRun = false

    @MainActor
    func perform() async throws -> some ProvidesDialog & ReturnsValue<String> {
        let response = try EnergyShortcuts.chargerStatus(try EnergyShortcuts.charger(), now: Date())
        return .result(value: response, dialog: IntentDialog(stringLiteral: response))
    }
}

struct StartHomeChargerIntent: AppIntent {
    static let title: LocalizedStringResource = "Start Home Charger"
    static let description = IntentDescription("Starts or resumes charging on the paired home charger.")
    static let openAppWhenRun = false

    @MainActor
    func perform() async throws -> some ProvidesDialog & ReturnsValue<String> {
        let response = try await EnergyShortcuts.send(.start)
        return .result(value: response, dialog: IntentDialog(stringLiteral: response))
    }
}

struct PauseHomeChargerIntent: AppIntent {
    static let title: LocalizedStringResource = "Pause Home Charger"
    static let description = IntentDescription("Pauses charging on the paired home charger.")
    static let openAppWhenRun = false

    @MainActor
    func perform() async throws -> some ProvidesDialog & ReturnsValue<String> {
        let response = try await EnergyShortcuts.send(.pause)
        return .result(value: response, dialog: IntentDialog(stringLiteral: response))
    }
}

/// Why an energy shortcut has no answer. Thrown, so a shortcut stops instead of carrying on with a
/// made-up price or time.
enum EnergyShortcutError: Error, Equatable, CustomLocalizedStringResourceConvertible {
    case noPrices, noWindow, noCharger, noReading, rejected(String)

    var message: String {
        switch self {
        case .noPrices: return L10n.text("Hisingen has no electricity prices right now.")
        case .noWindow: return L10n.text("No stretch that long fits in the published prices.")
        case .noCharger: return L10n.text("No home charger is paired with Hisingen.")
        case .noReading: return L10n.text("The charger has not reported recently")
        case .rejected(let reason): return reason
        }
    }

    var localizedStringResource: LocalizedStringResource { "\(message)" }
}

@MainActor
enum EnergyShortcuts {
    static func price(preferences: PreferencesStore, at date: Date) async throws -> (perKwh: Double, currency: String) {
        let resolved = await PlannerPriceProvider.shared.resolve(zone: preferences.electricityPriceZone)
        guard let price = resolved.readerPrice(policy: preferences.electricityRatePolicy, at: date) else { throw EnergyShortcutError.noPrices }
        return (price, resolved.readerCurrency)
    }

    static func cheapestWindow(preferences: PreferencesStore, hours: Int, finishBy: Date?, now: Date) async throws -> DateInterval {
        let prices = await PlannerPriceProvider.shared.resolve(zone: preferences.electricityPriceZone).points
        return try cheapestWindow(prices: prices, hours: hours, finishBy: finishBy, now: now)
    }

    static func cheapestWindow(prices: [ElectricityPricePoint], hours: Int, finishBy: Date?, now: Date) throws -> DateInterval {
        guard prices.contains(where: { $0.endDate > now }) else { throw EnergyShortcutError.noPrices }
        // One kW for as many kWh as there are hours is a window of that length.
        guard let plan = ChargingPlanner.cheapestWindow(prices: prices, now: now, energyKwh: Double(hours), chargerPowerKw: 1,
                                                        canSchedule: { window in finishBy.map { window.end <= $0 } ?? true }) else {
            throw EnergyShortcutError.noWindow
        }
        return DateInterval(start: plan.start, end: plan.end)
    }

    static func charger() throws -> HomeChargingModel {
        guard let model = AutomationHandoff.homeCharging, model.pairing != nil else { throw EnergyShortcutError.noCharger }
        return model
    }

    static func chargerStatus(_ model: HomeChargingModel, now: Date) throws -> String {
        guard let status = model.telemetry.status, model.telemetry.isFresh(status, now: now) else { throw EnergyShortcutError.noReading }
        var parts = [label(status.value)]
        if status.value == .charging, let power = model.telemetry.powerKw, model.telemetry.isFresh(power, now: now) {
            parts.append(Format.powerKw(power.value))
        }
        if status.value.cableState == true, let energy = model.telemetry.sessionEnergyKwh, model.telemetry.isFresh(energy, now: now) {
            parts.append(Format.energyKwh(energy.value))
        }
        return parts.joined(separator: ", ")
    }

    static func send(_ kind: HomeChargerCommandKind) async throws -> String {
        let model = try charger()
        guard !model.command.isPending else {
            throw EnergyShortcutError.rejected(L10n.text("The charger is still answering the last command."))
        }
        await model.send(kind)
        switch model.command.phase {
        case .rejected(_, let reason, _): throw EnergyShortcutError.rejected(reason)
        case .confirmed: return kind == .start ? L10n.text("The charger is already on.") : L10n.text("The charger is already paused.")
        default: return L10n.text("Sent. The charger has not confirmed it yet.")
        }
    }

    private static func label(_ status: HomeChargerStatus) -> String {
        switch status {
        case .unplugged: return L10n.text("Unplugged")
        case .pluggedIn: return L10n.text("Plugged in")
        case .charging: return L10n.text("Charging")
        case .finished: return L10n.text("Complete")
        case .error: return L10n.text("The charger reports an error")
        case .waitingForPower: return L10n.text("Waiting for available power")
        case .delayedStart: return L10n.text("Held by a delayed start")
        case .waitingForVehicle: return L10n.text("Waiting for the car to start drawing power")
        case .unavailable: return L10n.text("Charger is offline")
        case .unrecognised(let code): return code
        }
    }
}
