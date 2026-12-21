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
    }

    private let logger = AppLog.logger("automation")
    private let preferences: PreferencesStore
    private let send: @MainActor (RemoteCommand, String?) async -> AutomationSendResult
    private let runRoutine: @MainActor (UUID, String?) async -> AutomationSendResult
    private let currentPrice: @MainActor () async -> Price?
    private let scheduler: AsyncTimerLoop
    private var readings: [String: Reading] = [:]
    private var priceMet: [UUID: Bool] = [:]
    private var generation = 0

    init(preferences: PreferencesStore,
         send: @escaping @MainActor (RemoteCommand, String?) async -> AutomationSendResult,
         runRoutine: @escaping @MainActor (UUID, String?) async -> AutomationSendResult,
         currentPrice: @escaping @MainActor () async -> Price?,
         wait: @escaping AsyncTimerLoop.Wait = AsyncTimerLoop.realWait) {
        self.preferences = preferences
        self.send = send
        self.runRoutine = runRoutine
        self.currentPrice = currentPrice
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
                              pluggedIn: state.isPluggedIn ?? previous?.pluggedIn)
        readings[vin] = current
        guard let previous else { return }
        for trigger in preferences.conditionTriggers where trigger.isRunnable && trigger.applies(to: vin) {
            guard trigger.fires(battery: previous.battery, to: current.battery)
                    || trigger.fires(pluggedIn: previous.pluggedIn, to: current.pluggedIn) else { continue }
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

    private func run(_ trigger: ConditionTrigger, vin: String?) async {
        logger.info("Condition trigger \(trigger.event.rawValue, privacy: .public) firing")
        if let routineID = trigger.routineID {
            _ = await runRoutine(routineID, vin)
        } else {
            _ = await send(trigger.command, vin)
        }
    }
}
