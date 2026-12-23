import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// Fires the reader's battery, plug and price triggers.
///
/// Like the location triggers these react to a change, so the first reading after launch, or after
/// an edit, only records the state. Vehicle triggers ride on every snapshot; price triggers need
/// their own minute tick, which runs only while one is switched on.
@MainActor
final class ConditionTriggerController {
    struct Price: Equatable, Sendable {
        var perKwh: Double
        var currency: String
    }

    static let tickInterval: TimeInterval = 60

    private struct Reading {
        var battery: Double?
        var pluggedIn: Bool?
        var charging: Bool?
        var locked: Bool?
    }

    private let logger = AppLog.logger("automation")
    private let preferences: PreferencesStore
    private let send: @MainActor (RemoteCommand, String?) async -> AutomationSendResult
    private let runRoutine: @MainActor (UUID, String?) async -> AutomationSendResult
    private let currentPrice: @MainActor () async -> Price?
    private let isPaused: @MainActor (String?) -> Bool
    private let namedPlaces: @MainActor () -> [NamedPlace]
    private let now: @MainActor () -> Date
    private let perform: @MainActor (RuleEffect, UUID, String) async -> Void
    private var states: [String: VehicleState] = [:]
    private let scheduler: AsyncTimerLoop
    private var readings: [String: Reading] = [:]
    private var priceMet: [UUID: Bool] = [:]
    private var generation = 0

    init(preferences: PreferencesStore,
         send: @escaping @MainActor (RemoteCommand, String?) async -> AutomationSendResult,
         runRoutine: @escaping @MainActor (UUID, String?) async -> AutomationSendResult,
         currentPrice: @escaping @MainActor () async -> Price?,
         isPaused: @escaping @MainActor (String?) -> Bool = { _ in false },
         namedPlaces: @escaping @MainActor () -> [NamedPlace] = { [] },
         now: @escaping @MainActor () -> Date = { Date() },
         perform: @escaping @MainActor (RuleEffect, UUID, String) async -> Void = { _, _, _ in },
         wait: @escaping AsyncTimerLoop.Wait = AsyncTimerLoop.realWait) {
        self.preferences = preferences
        self.send = send
        self.runRoutine = runRoutine
        self.currentPrice = currentPrice
        self.isPaused = isPaused
        self.namedPlaces = namedPlaces
        self.now = now
        self.perform = perform
        scheduler = AsyncTimerLoop(wait: wait)
    }

    var isArmed: Bool { scheduler.isArmed }

    /// Starts over from the saved triggers. Called at launch and after every edit.
    func reload() {
        stop()
        readings.removeAll()
        priceMet.removeAll()
        guard preferences.conditionTriggers.contains(where: { $0.isRunnable && $0.event.watchesPrice }) else { return }
        scheduler.scheduleRepeating(after: Self.tickInterval) { [weak self] in await self?.evaluatePrice() }
        Task { @MainActor [weak self] in await self?.evaluatePrice() }
    }

    func stop() {
        generation &+= 1
        scheduler.cancel()
    }

    func vehicleStateDidUpdate(_ state: VehicleState) async {
        let vin = state.identity.vin.normalizedVIN
        guard !vin.isEmpty else { return }
        let previous = readings[vin]
        // A reading the service left out keeps the last known one, so a gap does not hide a change.
        let current = Reading(battery: state.energy.batteryPercentage ?? previous?.battery,
                              pluggedIn: state.isPluggedIn ?? previous?.pluggedIn,
                              charging: (state.chargingState.isRecognised ? state.isCharging : nil) ?? previous?.charging,
                              locked: state.exteriorStatus?.isLocked ?? previous?.locked)
        readings[vin] = current
        states[vin] = state
        guard let previous else { return }
        for trigger in preferences.conditionTriggers where trigger.isRunnable && trigger.applies(to: vin) {
            guard trigger.fires(battery: previous.battery, to: current.battery)
                    || trigger.fires(pluggedIn: previous.pluggedIn, to: current.pluggedIn)
                    || trigger.fires(charging: previous.charging, to: current.charging)
                    || trigger.fires(locked: previous.locked, to: current.locked) else { continue }
            await run(trigger, vin: vin)
        }
    }

    /// One price pass. Internal so tests can drive it without a tick.
    func evaluatePrice() async {
        let started = generation
        guard let price = await currentPrice(), started == generation else { return }
        for trigger in preferences.conditionTriggers where trigger.isRunnable && trigger.currency == price.currency {
            guard let met = trigger.isMet(price: price.perKwh) else { continue }
            let before = priceMet.updateValue(met, forKey: trigger.id)
            if met, before == false { await run(trigger, vin: trigger.targetVIN) }
        }
    }

    /// The reading is recorded during a pause as well, so its end does not look like a change.
    private func run(_ trigger: ConditionTrigger, vin: String?) async {
        guard !isPaused(vin) else { return }
        if let requirements = trigger.requirements, !requirements.isEmpty {
            let state = vin.flatMap { states[$0.normalizedVIN] } ?? (states.count == 1 ? states.values.first : nil)
            let obstacle = ConditionRequirement.obstacle(
                requirements, state: state, places: namedPlaces(),
                locationAllowed: preferences.features.contains(.vehicleLocation), now: now())
            preferences.setConditionTriggerBlock(obstacle?.reason, for: trigger.id)
            guard obstacle == nil else { return }
        }
        logger.info("Condition trigger \(trigger.event.rawValue, privacy: .public) firing")
        if let effect = preferences.ruleEffect(for: trigger.id) {
            await perform(effect, trigger.id, trigger.event.title)
        } else if let routineID = trigger.routineID {
            _ = await runRoutine(routineID, vin)
        } else {
            _ = await send(trigger.command, vin)
        }
    }
}
