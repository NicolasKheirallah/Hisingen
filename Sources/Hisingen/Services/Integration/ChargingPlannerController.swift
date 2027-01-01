import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport

/// The notifier calls the planner makes. `Notifier` conforms in its own file; tests supply a fake.
@MainActor
protocol ChargingPlannerNotifying {
    func notifyPlanner(_ kind: AlertKind, title: String, body: String)
    /// For a plan that failed or runs out of time, so silencing the window alert does not hide it.
    func notifyCommandNotice(title: String, body: String, subtitle: String?)
}

/// The price series the planner reads. `PlannerPriceProvider` is the app's source (the connected
/// provider, Elpriser behind it); tests supply a fixed series so no evaluation touches the
/// network or the wall clock.
protocol ChargingPlannerPriceSource: Sendable {
    func prices(for zone: ElspotZone) async -> [ElectricityPricePoint]
    func fetchedAt(for zone: ElspotZone) async -> Date?
    /// The bare market series, for pricing past sessions. `prices(for:)` may be a provider's
    /// all-in series, which must not be stored as a spot cost.
    func marketPrices(for zone: ElspotZone) async -> [ElectricityPricePoint]
    /// The series already on this Mac, without asking the service.
    func storedPoints(for zone: ElspotZone) async -> [ElectricityPricePoint]
}

extension ChargingPlannerPriceSource {
    func storedPoints(for zone: ElspotZone) async -> [ElectricityPricePoint] { [] }

    func marketPrices(for zone: ElspotZone) async -> [ElectricityPricePoint] {
        await prices(for: zone)
    }
}

extension ElectricityPriceService: ChargingPlannerPriceSource {
    func storedPoints(for zone: ElspotZone) -> [ElectricityPricePoint] { cachedPoints(for: zone) }
}

/// The household power limit and the meter history it is judged by. Without that history nothing is
/// known to fit.
struct ChargingPowerLimit: Sendable {
    let capKw: Double
    let peaks: MonthlyDemandPeaks?

    func allows(_ window: DateInterval, chargerKw: Double) -> Bool {
        peaks?.fits(window, chargerKw: chargerKw, capKw: capKw) == true
    }
}

/// Background driver for the opt-in Smart Charging Planner. Runs a minute-cadence tick
/// that keeps the spot-price cache fresh (this is what performs the once-a-day fetch
/// after publication even when no panel is open), posts the window-start and
/// prices-published banners, starts charging inside the planned window when the user has
/// explicitly consented to auto-start, ends that override at the window's end so the car
/// does not keep charging into the next, more expensive hours, holds a sleep assertion
/// while a window waits or runs when the reader asked for it, and backfills market-price
/// costs onto completed charging sessions.
///
/// All branching logic lives in the pure `ChargingPlannerSupport`/`ChargingPlannerDecisions`
/// enums; this class owns only scheduling, state lookups, and side effects. The command
/// dispatch is closure-injected so the automation path is visible in the composition root
/// (mirrors `CalendarPreconditioningController`).
@MainActor
final class ChargingPlannerController {
    private let preferences: PreferencesStore
    private let notifier: any ChargingPlannerNotifying
    private let priceSource: any ChargingPlannerPriceSource
    private let chargingLedger: ChargingSessionLedger
    private let latestState: () -> VehicleState?
    private let stateForVIN: (String) -> VehicleState?
    private let activeVINs: () -> [String]
    private let startCharging: (String) async -> RemoteCommandDispatchOutcome
    private let stopCharging: (String) async -> RemoteCommandDispatchOutcome
    /// Sends a planner command to the charger the reader chose, by VIN and pairing identity.
    private let commandCharger: (HomeChargerCommandKind, String, String) async -> PlannerChargerOutcome
    private let sleepPrevention: any SleepPreventing
    /// True while Home Assistant runs a charging plan for the vehicle. The two planners must never
    /// drive the same car, so everything that would notify or send a command waits for this to clear.
    private let plannerOwnedByHomeAssistant: (String) -> Bool
    /// The household power limit for a car at home, or `nil` when none applies to it now.
    private let powerLimit: (VehicleState) async -> ChargingPowerLimit?
    /// What a monthly power-peak tariff would add, for a car at home on such a tariff.
    private let peakFee: (VehicleState, Double) async -> PeakFeeEstimate?
    /// Reads back the charger that is to take the plan over, by identity and VIN. `nil` when it has
    /// sent nothing current.
    private let readCharger: (String, String) async -> PlanHandover.Destination?
    /// Sends a car setting the plan depends on, by VIN.
    private let writeCar: (RemoteCommand, String) async -> RemoteCommandDispatchOutcome
    /// The end of the current run of negative total prices, when the total price is known.
    private let negativePriceEnd: (ElspotZone) async -> Date?
    /// VIN → the handover the reader has already been asked about.
    private var askedHandovers: [String: Date] = [:]
    private let recorder: ChargingPlanRecorder
    private let sleepIntervals: () -> [DateInterval]
    private let now: @Sendable () -> Date

    private let scheduler: AsyncTimerLoop
    private(set) var evaluationInProgress = false
    private var generation = 0
    /// Auto-start fires at most once per planned window start, in memory. The persisted
    /// committed window carries the same fact across a relaunch; this map is what a terminal
    /// refusal leaves behind so a window that will not start is not retried every minute.
    private var autoStartedWindowStarts: [String: Date] = [:]
    /// VIN → the window end whose stop command is in flight, so a minute tick cannot send it twice.
    private var stopInFlight: [String: Date] = [:]
    /// Refused sends of the start and of the stop, per VIN. `.refused` also covers a provider
    /// request that failed on the network, and both commands are safe to repeat, so one
    /// refusal does not end the window.
    private(set) var refusedStarts: [String: Int] = [:]
    private(set) var refusedStops: [String: Int] = [:]
    /// VIN → when a start that was refused `maxRefusedSends` times may be tried again. The plan
    /// is recomputed every tick, so the guard on the window start alone would not hold it back.
    private var gaveUpStartsUntil: [String: Date] = [:]

    /// How many refused sends of one planner command end the attempt. At the minute tick this is
    /// about five minutes of trying, then the window is given up and the failure banner stands.
    static let maxRefusedSends = 5

    /// How often the planner re-evaluates. Cheap: the common path is two guards and one
    /// actor hop onto a warm price cache.
    static let tickInterval: TimeInterval = 60

    /// `priceSource` overrides `priceService` when given; the composition root passes only
    /// `priceService`. `now` and `wait` default to the wall clock and `Task.sleep`.
    init(
        preferences: PreferencesStore,
        notifier: any ChargingPlannerNotifying,
        priceService: ElectricityPriceService = .shared,
        priceSource: (any ChargingPlannerPriceSource)? = nil,
        database: VehicleDatabase,
        latestState: @escaping () -> VehicleState?,
        stateForVIN: @escaping (String) -> VehicleState? = { _ in nil },
        plannerOwnedByHomeAssistant: @escaping (String) -> Bool = { _ in false },
        activeVINs: @escaping () -> [String],
        startCharging: @escaping (String) async -> RemoteCommandDispatchOutcome,
        stopCharging: @escaping (String) async -> RemoteCommandDispatchOutcome,
        commandCharger: @escaping (HomeChargerCommandKind, String, String) async -> PlannerChargerOutcome
            = { _, _, _ in .deferred },
        sleepPrevention: any SleepPreventing = SleepPrevention(),
        powerLimit: @escaping (VehicleState) async -> ChargingPowerLimit? = { _ in nil },
        sleepIntervals: @escaping () -> [DateInterval] = { [] },
        peakFee: @escaping (VehicleState, Double) async -> PeakFeeEstimate? = { _, _ in nil },
        readCharger: @escaping (String, String) async -> PlanHandover.Destination? = { _, _ in nil },
        writeCar: @escaping (RemoteCommand, String) async -> RemoteCommandDispatchOutcome
            = { _, _ in .deferred(reason: "") },
        negativePriceEnd: @escaping (ElspotZone) async -> Date? = { _ in nil },
        now: @escaping @Sendable () -> Date = { Date() },
        wait: @escaping AsyncTimerLoop.Wait = AsyncTimerLoop.realWait
    ) {
        self.preferences = preferences
        self.notifier = notifier
        self.priceSource = priceSource ?? priceService
        self.chargingLedger = database.charging
        self.latestState = latestState
        self.stateForVIN = stateForVIN
        self.activeVINs = activeVINs
        self.startCharging = startCharging
        self.stopCharging = stopCharging
        self.commandCharger = commandCharger
        self.sleepPrevention = sleepPrevention
        self.powerLimit = powerLimit
        self.peakFee = peakFee
        self.readCharger = readCharger
        self.writeCar = writeCar
        self.negativePriceEnd = negativePriceEnd
        self.plannerOwnedByHomeAssistant = plannerOwnedByHomeAssistant
        self.recorder = ChargingPlanRecorder(ledger: database.chargingPlans) { preferences.storeChargingHistory }
        self.sleepIntervals = sleepIntervals
        self.now = now
        self.scheduler = AsyncTimerLoop(wait: wait)
    }

    /// Whether the minute tick is armed. Read by tests checking start, stop and reload.
    var isArmed: Bool { scheduler.isArmed }

    func start() {
        guard !scheduler.isArmed else { return }
        scheduler.scheduleRepeating(after: Self.tickInterval) { [weak self] in
            await self?.evaluate()
        }
        Task { @MainActor in
            await self.evaluate()
        }
    }

    func stop() {
        generation &+= 1
        scheduler.cancel()
        // A disarmed planner does not need the Mac awake for a window it cannot act on.
        sleepPrevention.release()
    }

    /// Re-evaluated whenever feature selection changes.
    func reload() {
        stop()
        if preferences.smartChargingPlannerAvailable {
            start()
        } else {
            recorder.cancelAll()
            // Ticks on until the car has its own timer and limit back.
            if hasCarChanges { start() }
        }
    }

    /// Fresh vehicle data arrived: re-run the plan ahead of the next tick.
    func vehicleStateDidUpdate() {
        guard preferences.smartChargingPlannerAvailable, scheduler.isArmed else { return }
        Task { @MainActor in
            await self.evaluate()
        }
    }

    // MARK: - Evaluation

    /// One planning pass. Internal rather than private so tests can drive a pass without
    /// waiting for the tick.
    func evaluate() async {
        guard preferences.smartChargingPlannerAvailable else {
            await unwindCarChanges()
            sleepPrevention.release()
            return
        }

        settlePlanRecords()
        let evaluationGeneration = generation
        let initialVIN = targetVehicleState()?.identity.vin ?? preferences.plannerTargetVIN
        reconcileCommittedWindows(now: now(), generation: evaluationGeneration, extraVIN: initialVIN)
        let selectedHasCommittedWindow = initialVIN.flatMap { preferences.plannerWindow(for: $0) } != nil
        settleUnconfirmedStops(extraVIN: initialVIN)
        warnLastStartIfDue()
        let activeWindow = firstActiveCommittedWindow(now: now(), extraVIN: initialVIN)
        if let activeWindow { updateSleepPrevention(window: activeWindow) }

        guard !evaluationInProgress else { return }
        evaluationInProgress = true
        defer { evaluationInProgress = false }

        await resolveHandovers(extraVIN: initialVIN)
        await followCarTimers(extraVIN: initialVIN)
        await startNegativePriceLimit(zone: preferences.electricityPriceZone)
        await followLimitOverrides(extraVIN: initialVIN)
        guard isCurrentForWindowEnd(evaluationGeneration) else { return }

        let zone = preferences.electricityPriceZone
        let prices = await priceSource.prices(for: zone)
        guard isCurrentForWindowEnd(evaluationGeneration) else { return }
        if prices.isEmpty, let initialVIN { recorder.note(.noPrices, vin: initialVIN, now: now()) }
        guard !prices.isEmpty, isCurrent(evaluationGeneration, zone: zone, vin: initialVIN) else {
            updateSleepPrevention(window: firstActiveCommittedWindow(now: now(), extraVIN: initialVIN))
            return
        }
        await notifyPricesPublishedIfDue(
            zone: zone,
            prices: prices,
            plannerPowerKw: preferences.electricityChargerPowerKw,
            generation: evaluationGeneration, vin: initialVIN
        )
        guard isCurrent(evaluationGeneration, zone: zone, vin: initialVIN) else { return }
        await backfillSpotCosts(zone: zone)
        guard isCurrent(evaluationGeneration, zone: zone, vin: initialVIN) else { return }

        let currentDate = now()
        let committed = firstActiveCommittedWindow(now: currentDate, extraVIN: initialVIN)
        if let initialVIN {
            if plannerOwnedByHomeAssistant(initialVIN) {
                recorder.handOver(vin: initialVIN)
            } else if targetVehicleState() == nil {
                recorder.note(.noReading, vin: initialVIN, now: currentDate)
            }
        }
        guard let state = targetVehicleState(),
              !plannerOwnedByHomeAssistant(state.identity.vin) else {
            updateSleepPrevention(window: committed)
            return
        }
        let vin = state.identity.vin
        if selectedHasCommittedWindow || preferences.plannerWindow(for: vin) != nil {
            updateSleepPrevention(window: committed)
            return
        }

        let capacity = state.configuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: state.identity.vin)).kwh
        let energyKwh = ChargingPlannerSupport.neededEnergyKwh(
            batteryPercentage: state.energy.batteryPercentage,
            targetPercentage: state.energy.targetPercentage,
            usableCapacityKwh: capacity
        )
        guard energyKwh > 0.5 else {
            recorder.note(state.energy.batteryPercentage == nil || state.energy.targetPercentage == nil ? .noReading : .targetReached,
                          vin: vin, now: currentDate)
            autoStartedWindowStarts[vin] = nil
            refusedStarts[vin] = nil
            refusedStops[vin] = nil
            gaveUpStartsUntil[vin] = nil
            updateSleepPrevention(window: committed)
            return
        }

        let learnedKw = chargingLedger.chargingSpeeds(vin: vin, capacityKwh: capacity).powerKw(
            battery: state.energy.batteryPercentage, target: state.energy.targetPercentage,
            configuredKw: preferences.electricityChargerPowerKw)
        let powerKw = ChargingPlannerSupport.powerKw(
            liveWatts: state.energy.powerWatts,
            isCharging: state.isCharging,
            configuredKw: learnedKw ?? preferences.electricityChargerPowerKw
        )
        let limit = await powerLimit(state)
        let fee = await peakFee(state, powerKw)
        guard isCurrent(evaluationGeneration, zone: zone, vin: initialVIN) else { return }
        // A split plan is acted on one window at a time: the next pass after a window ends plans the rest.
        let rules = preferences.chargingPlanRules(now: currentDate, vin: state.identity.vin)
            .preferringLateFinish(if: preferences.plannerFinishLateWhenCold, weather: state.weather)
        guard let smart = ChargingPlanner.smartPlan(
            prices: prices, now: currentDate, energyKwh: energyKwh,
            minimumEnergyKwh: preferences.plannerMinimumEnergyKwh(for: state, capacityKwh: capacity),
            chargerPowerKw: powerKw, rules: rules,
            granularity: PlannerPriceBasis(mode: preferences.electricityRateMode,
                                           contract: preferences.electricityPriceContract).granularity,
            canSchedule: { limit?.allows($0, chargerKw: powerKw) ?? true },
            addedFee: fee.map { fee in { fee.added(by: $0) } }
        ) else {
            updateSleepPrevention(window: committed)
            return
        }
        let plan = smart.next
        recordPlan(smart, rules: rules, powerKw: powerKw, state: state, now: currentDate)
        await replanCarTimer(smart, prices: prices, state: state)
        if smart.reason == .capLimited { recorder.noteCapped(vin: vin, now: currentDate) }

        notifyWindowStartIfDue(plan: plan, state: state)
        autoStartIfDue(plan: plan, state: state, generation: evaluationGeneration, zone: zone)
        updateSleepPrevention(window: committed ?? DateInterval(start: plan.start, end: plan.end))
    }

    // MARK: - Plan records

    private func settlePlanRecords() {
        if !preferences.plannerAutoStartEnabled { recorder.cancelAll() }
        let missed = recorder.settle(sleep: sleepIntervals(), now: now(), state: { self.windowState(for: $0) })
        for (_, window) in missed where window.status.missedOnMac || window.status == .noReading {
            guard let reason = ChargingPlanRecord.text(for: window.status) else { continue }
            let span = "\(Format.shortTime(date: window.start)) – \(Format.shortTime(date: window.end))"
            notifyPlannerProblem(L10n.format("Missed charging window %@.", span) + " " + reason)
        }
    }

    private func recordPlan(_ smart: SmartChargingPlan, rules: ChargingPlanRules, powerKw: Double, state: VehicleState,
                            now currentDate: Date) {
        guard preferences.plannerAutoStartEnabled, let limit = state.energy.targetPercentage else { return }
        let vin = state.identity.vin
        let windows = smart.plan.chargingWindows
        let readyBy = rules.readyBy.flatMap { $0 > currentDate ? $0 : nil }
        recorder.observe(ChargingPlanRecord(
            vin: vin.normalizedVIN, createdAt: currentDate, revision: 1,
            targetPercentage: smart.reason == .minimumCharge ? min(rules.minimumPercentage, limit) : limit,
            deadline: readyBy ?? windows.last?.end ?? currentDate, hasReadyBy: readyBy != nil,
            executor: preferences.plannerExecutor(for: vin).storageValue,
            windows: windows.map { ChargingPlanRecord.Window(start: $0.start, end: $0.end) },
            startPercentage: state.energy.batteryPercentage, powerKw: powerKw), now: currentDate)

        let obstacle: ChargingPlanRecord.WindowStatus?
        if state.energy.chargingState.isActivelyCharging {
            obstacle = .alreadyCharging
        } else if state.energy.connection == .disconnected {
            obstacle = .notPluggedIn
        } else if state.energy.connection != .connected || !state.energy.chargingState.isRecognised {
            obstacle = .noReading
        } else {
            // Plugged in and idle: a start is due, and stays failed until one goes out.
            obstacle = .commandFailed
        }
        recorder.note(obstacle, vin: vin, now: currentDate)
    }

    // MARK: - Window-start banner

    private func notifyWindowStartIfDue(plan: ChargingPlan, state: VehicleState) {
        guard preferences.features.contains(.notifications),
              preferences.notifyPlannerWindowStart else { return }
        let vin = state.identity.vin
        guard ChargingPlannerDecisions.shouldNotifyWindowStart(
            plan: plan,
            now: now(),
            leadMinutes: preferences.plannerWindowLeadMinutes,
            announcedWindowEnd: preferences.plannerNotifiedWindowEnd(for: vin)
        ) else { return }
        preferences.setPlannerNotifiedWindowEnd(plan.end, for: vin)

        let window = "\(Format.shortTime(date: plan.start)) – \(Format.shortTime(date: plan.end))"
        let body: String
        switch (state.energy.connection, preferences.plannerAutoStartEnabled) {
        case (.connected, _):
            body = L10n.format("The cheap charging window runs %@.", window)
        case (_, true):
            body = L10n.format("Plug in the vehicle. The cheap charging window runs %@.", window)
        default:
            body = L10n.format("Cheap charging window: %@.", window)
        }
        notifier.notifyPlanner(.plannerWindow, title: L10n.text("Charging Planner"), body: body)
    }

    // MARK: - Prices-published banner

    private func notifyPricesPublishedIfDue(zone: ElspotZone, prices: [ElectricityPricePoint], plannerPowerKw: Double, generation: Int, vin: String?) async {
        guard preferences.hasPriceSource, preferences.features.contains(.notifications),
              preferences.notifyPlannerPricesPublished else { return }
        let currentDate = now()
        guard let horizon = ChargingPlanner.dataHorizonEnd(prices: prices),
              horizon >= ElectricityPriceService.requiredCoverageEnd(after: currentDate) else { return }
        // Only announce on the day the fetch actually brought tomorrow's file in; the
        // persisted day marker keeps it to one banner per zone per day across relaunches.
        let calendar = ElectricityPriceService.stockholmCalendar
        let today = calendar.startOfDay(for: currentDate)
        guard let fetchedAt = await priceSource.fetchedAt(for: zone),
              calendar.startOfDay(for: fetchedAt) == today,
              isCurrent(generation, zone: zone, vin: vin),
              preferences.features.contains(.notifications), preferences.notifyPlannerPricesPublished else { return }
        let day = Int(today.timeIntervalSince1970 / 86_400)
        guard preferences.plannerPricesNotifiedDay(for: zone) != day else { return }
        preferences.setPlannerPricesNotifiedDay(day, for: zone)

        let tomorrowStart = calendar.date(byAdding: .day, value: 1, to: today) ?? today
        let tomorrowPrices = prices.filter { $0.startDate >= tomorrowStart }
        // One charging-hour at the planner's power is the honest "cheapest hour" unit.
        let cheapestHour = ChargingPlanner.cheapestWindow(
            prices: tomorrowPrices,
            now: tomorrowStart,
            energyKwh: max(1, plannerPowerKw),
            chargerPowerKw: plannerPowerKw
        )
        let body: String
        if let cheapestHour {
            body = L10n.format(
                "Cheapest hour tomorrow: %@ – %@ at %@ /kWh.",
                Format.shortTime(date: cheapestHour.start),
                Format.shortTime(date: cheapestHour.end),
                Format.currency(cheapestHour.averagePrice, symbol: preferences.currencySymbol)
            )
        } else {
            body = L10n.text("Tomorrow's spot prices have arrived.")
        }
        notifier.notifyPlanner(.plannerPrices, title: L10n.text("Tomorrow's electricity prices are in"), body: body)
    }

    // MARK: - Auto-start

    private func autoStartIfDue(plan: ChargingPlan, state: VehicleState, generation: Int, zone: ElspotZone) {
        guard preferences.plannerAutoStartEnabled,
              let battery = state.energy.batteryPercentage,
              let target = state.energy.targetPercentage,
              target > Int(battery) else { return }
        let vin = state.identity.vin
        guard ChargingPlannerDecisions.shouldAutoStartCharging(
            plan: plan,
            now: now(),
            connection: state.energy.connection,
            chargingState: state.energy.chargingState
        ) else { return }
        // The car's own timer holds this plan, so the Mac sends no start of its own.
        guard preferences.carPlanTimer(for: vin) == nil else { return }
        // Nothing starts while an earlier window may still be charging.
        guard preferences.unconfirmedPlannerStop(for: vin) == nil else { return }
        guard autoStartedWindowStarts[vin] != plan.start else { return }
        if let until = gaveUpStartsUntil[vin], now() < until { return }
        // Held while the dispatch is in flight so an intervening tick cannot double-send;
        // released below when the outcome is retryable.
        autoStartedWindowStarts[vin] = plan.start
        Task { @MainActor [weak self] in
            guard let self else { return }
            guard self.isCurrent(generation, zone: zone, vin: vin), self.preferences.plannerAutoStartEnabled,
                  !self.plannerOwnedByHomeAssistant(vin) else {
                self.autoStartedWindowStarts[vin] = nil
                return
            }
            let executor = self.preferences.plannerExecutor(for: vin)
            let outcome: RemoteCommandDispatchOutcome
            switch executor {
            case .vehicle:
                outcome = await self.startCharging(vin)
            case .charger(let identity):
                let answer = await self.commandCharger(.start, vin, identity)
                AppLog.logger("elpriser").notice("Planner charger start: \(Self.logKind(answer), privacy: .public)")
                self.finishChargerStart(answer, plan: plan, executor: executor, vin: vin)
                return
            }
            AppLog.logger("elpriser").notice("Planner auto-start outcome: \(String(describing: outcome), privacy: .public)")
            // .deferred (command pipeline busy, vehicle context changed mid-flight, shell still
            // loading) stays retryable: the next 60 s tick re-evaluates while `now < plan.end`
            // holds. .refused is retried too, up to `maxRefusedSends`, because a network failure
            // arrives as a refusal.
            switch outcome {
            case .sent:
                self.recorder.markStart(.started, vin: vin, now: self.now())
                self.refusedStarts[vin] = nil
                self.gaveUpStartsUntil[vin] = nil
                // The window's end is now fixed: the stop command is due there even if the
                // remaining energy pushes the recomputed plan past it.
                self.preferences.setPlannerWindow(
                    DateInterval(start: plan.start, end: plan.end), for: vin
                )
            case .refused, .uncertain:
                self.recordRefusedStart(vin: vin, plan: plan)
            case .deferred:
                self.autoStartedWindowStarts[vin] = nil
            }
        }
    }

    /// Returns true when this refusal was the last try for the window.
    @discardableResult
    private func recordRefusedStart(vin: String, plan: ChargingPlan) -> Bool {
        let refused = (refusedStarts[vin] ?? 0) + 1
        guard refused >= Self.maxRefusedSends else {
            refusedStarts[vin] = refused
            autoStartedWindowStarts[vin] = nil
            return false
        }
        refusedStarts[vin] = nil
        gaveUpStartsUntil[vin] = plan.end
        preferences.setPlannerWindow(nil, for: vin)
        return true
    }

    private func finishChargerStart(_ answer: PlannerChargerOutcome, plan: ChargingPlan,
                                    executor: PlannerExecutor, vin: String) {
        switch answer {
        case .confirmed, .uncertain:
            // An unanswered start may be charging, so the window is recorded and its end still
            // pauses the charger. No second start goes out, to the charger or to the car.
            recorder.markStart(answer == .confirmed ? .started : .startUnconfirmed, vin: vin, now: now())
            refusedStarts[vin] = nil
            gaveUpStartsUntil[vin] = nil
            preferences.setPlannerWindow(DateInterval(start: plan.start, end: plan.end), executor: executor, for: vin)
            if case .uncertain = answer {
                notifyPlannerProblem(L10n.text("The charger did not confirm the planned start. Check whether the car is charging."))
            }
        case .deferred:
            autoStartedWindowStarts[vin] = nil
        case .notSent(let reason):
            if recordRefusedStart(vin: vin, plan: plan) {
                notifyPlannerProblem(L10n.format("The planned charge did not start. %@", reason))
            }
        }
    }

    private func notifyPlannerProblem(_ body: String) {
        guard preferences.features.contains(.notifications) else { return }
        notifier.notifyCommandNotice(title: L10n.text("Charging Planner"), body: body, subtitle: nil)
    }

    private static func logKind(_ answer: PlannerChargerOutcome) -> String {
        switch answer {
        case .confirmed: return "confirmed"
        case .deferred: return "deferred"
        case .notSent: return "notSent"
        case .uncertain: return "uncertain"
        }
    }

    // MARK: - Window-end stop

    private func stopChargingAtWindowEnd(vin: String, generation: Int) {
        guard stopInFlight[vin] == nil else { return }
        guard let window = preferences.plannerWindow(for: vin) else { return }
        stopInFlight[vin] = window.end
        Task { @MainActor [weak self] in
            guard let self else { return }
            defer { self.stopInFlight[vin] = nil }
            guard self.isCurrentForWindowEnd(generation),
                  !self.plannerOwnedByHomeAssistant(vin) else { return }
            if case .charger(let identity) = self.preferences.plannerWindowExecutor(for: vin) {
                let answer = await self.commandCharger(.pause, vin, identity)
                AppLog.logger("elpriser").notice("Planner charger pause: \(Self.logKind(answer), privacy: .public)")
                self.finishChargerStop(answer, vin: vin)
                return
            }
            let outcome = await self.stopCharging(vin)
            AppLog.logger("elpriser").notice("Planner window-end stop outcome: \(String(describing: outcome), privacy: .public)")
            // A stop that never lands leaves the car charging into the dearer hours, so a refusal
            // is retried on the next ticks before the window is given up. A deferred send is
            // retried without a limit while the window is still fresh.
            switch outcome {
            case .refused, .uncertain:
                let refused = (self.refusedStops[vin] ?? 0) + 1
                if refused < Self.maxRefusedSends {
                    self.refusedStops[vin] = refused
                    return
                }
            case .sent, .deferred: break
            }
            if CalendarPreconditioningDispatchDecision.consumesOccurrence(outcome) {
                self.refusedStops[vin] = nil
                self.preferences.setPlannerWindow(nil, for: vin)
                self.autoStartedWindowStarts[vin] = nil
            }
        }
    }

    /// Pausing twice is harmless, so an unanswered pause is tried again a few times.
    private func finishChargerStop(_ answer: PlannerChargerOutcome, vin: String) {
        switch answer {
        case .deferred:
            return
        case .confirmed:
            break
        case .notSent, .uncertain:
            let failed = (refusedStops[vin] ?? 0) + 1
            if failed < Self.maxRefusedSends {
                refusedStops[vin] = failed
                return
            }
            notifyPlannerProblem(L10n.text("The charger did not confirm the pause at the end of the window. Charging may continue."))
        }
        refusedStops[vin] = nil
        preferences.setPlannerWindow(nil, for: vin)
        autoStartedWindowStarts[vin] = nil
    }

    // MARK: - Sleep prevention

    /// Hold one assertion while a window is ahead or running, and drop it as soon as there is
    /// nothing left to act on. The system cannot be asked to wake a sleeping Mac, so the
    /// assertion only covers the case where this Mac is still awake when the window is planned.
    private func updateSleepPrevention(window: DateInterval?) {
        guard ChargingPlannerDecisions.shouldPreventSleep(
            window: window,
            now: now(),
            autoStartEnabled: preferences.plannerAutoStartEnabled,
            keepAwakeEnabled: preferences.plannerKeepAwakeEnabled
        ) else {
            sleepPrevention.release()
            return
        }
        sleepPrevention.hold(reason: SleepPrevention.assertionReason)
    }

    private func targetVehicleState() -> VehicleState? {
        if let target = preferences.plannerTargetVIN, !target.isEmpty {
            if let direct = stateForVIN(target) { return direct }
            if let latest = latestState(), latest.identity.vin.normalizedVIN == target {
                return latest
            }
            return nil
        }
        return latestState()
    }

    private func windowState(for vin: String) -> VehicleState? {
        let normalized = vin.normalizedVIN
        if let latest = latestState(), latest.identity.vin.normalizedVIN == normalized {
            return latest
        }
        return stateForVIN(normalized)
    }

    private func committedWindows(extraVIN: String?) -> [(vin: String, window: DateInterval)] {
        let candidates = Set(activeVINs().map(\.normalizedVIN) + [extraVIN?.normalizedVIN].compactMap { $0 })
        return candidates.compactMap { vin in
            guard !vin.isEmpty, !plannerOwnedByHomeAssistant(vin),
                  let window = preferences.plannerWindow(for: vin) else { return nil }
            return (vin, window)
        }
    }

    private func reconcileCommittedWindows(now currentDate: Date, generation: Int, extraVIN: String?) {
        for (vin, window) in committedWindows(extraVIN: extraVIN) where currentDate >= window.end {
            let expired = currentDate >= window.end.addingTimeInterval(ChargingPlannerDecisions.stopWindowGrace)
            // The charger's own reading decides whether there is anything to pause.
            if case .charger = preferences.plannerWindowExecutor(for: vin), !expired {
                stopChargingAtWindowEnd(vin: vin, generation: generation)
                continue
            }
            let state = windowState(for: vin)
            if let state, ChargingPlannerDecisions.shouldStopChargingAtWindowEnd(
                window: window,
                now: currentDate,
                connection: state.energy.connection,
                chargingState: state.energy.chargingState
            ) {
                stopChargingAtWindowEnd(vin: vin, generation: generation)
            } else if expired || state?.energy.connection == .disconnected
                        || (state?.energy.chargingState.isRecognised == true && state?.isCharging == false) {
                if expired, sleptThrough(window.end), !confirmsStopped(state, after: window.end) {
                    preferences.setUnconfirmedPlannerStop(
                        UnconfirmedPlanStop(executor: preferences.plannerWindowExecutor(for: vin), windowEnd: window.end), for: vin)
                    notifyPlannerProblem(L10n.text("This Mac slept past the end of a charging window. Check whether the car is still charging."))
                }
                preferences.setPlannerWindow(nil, for: vin)
                autoStartedWindowStarts[vin] = nil
                refusedStops[vin] = nil
            }
        }
    }

    private func sleptThrough(_ date: Date) -> Bool {
        sleepIntervals().contains {
            $0.start < date.addingTimeInterval(ChargingPlannerDecisions.stopWindowGrace) && $0.end > date
        }
    }

    /// A reading made after `date` shows the car unplugged or not charging.
    private func confirmsStopped(_ state: VehicleState?, after date: Date) -> Bool {
        guard let state, let at = state.reportedDate(for: .charging), at >= date else { return false }
        return state.energy.connection == .disconnected
            || (state.energy.chargingState.isRecognised && !state.energy.chargingState.isActivelyCharging)
    }

    private func settleUnconfirmedStops(extraVIN: String?) {
        for vin in plannerVINs(extraVIN: extraVIN) {
            guard let stop = preferences.unconfirmedPlannerStop(for: vin),
                  confirmsStopped(windowState(for: vin), after: stop.windowEnd) else { continue }
            preferences.setUnconfirmedPlannerStop(nil, for: vin)
        }
    }

    private func plannerVINs(extraVIN: String?) -> [String] {
        Set(activeVINs().map(\.normalizedVIN) + [extraVIN?.normalizedVIN].compactMap { $0 }).filter { !$0.isEmpty }.sorted()
    }

    // MARK: - Moving the plan to another device

    private func resolveHandovers(extraVIN: String?) async {
        for vin in plannerVINs(extraVIN: extraVIN) {
            guard let handover = preferences.plannerHandover(for: vin), !plannerOwnedByHomeAssistant(vin) else { continue }
            let previousOwns = preferences.plannerWindow(for: vin) != nil || stopInFlight[vin] != nil
                || preferences.unconfirmedPlannerStop(for: vin) != nil
            var destination: PlanHandover.Destination?
            if !previousOwns {
                switch handover.target {
                case .vehicle: destination = carDestination(vin)
                case .charger(let identity): destination = await readCharger(identity, vin)
                }
            }
            // The reader may have cancelled or changed the choice while the device was read.
            guard preferences.plannerHandover(for: vin) == handover else { continue }
            switch handover.decide(previousOwns: previousOwns, destination: destination, now: now()) {
            case .complete:
                preferences.setPlannerExecutor(handover.target, for: vin)
                preferences.setPlannerHandover(nil, for: vin)
            case .wait:
                continue
            case .needsReader(let blocker):
                guard askedHandovers[vin] != handover.requestedAt else { continue }
                askedHandovers[vin] = handover.requestedAt
                notifyPlannerProblem(L10n.format("The planner has not moved to the new device. %@", PlanHandover.text(for: blocker)))
            }
        }
    }

    private func carDestination(_ vin: String) -> PlanHandover.Destination? {
        guard let state = windowState(for: vin), state.hasFreshReading(.charging, now: now()) else { return nil }
        let scheduled = state.energy.schedules.contains {
            $0.isActive && ($0.kind == .globalCharging || $0.kind == .locationCharging)
        }
        return PlanHandover.Destination(hasOwnSchedule: scheduled)
    }

    // MARK: - The plan saved in the car

    /// New prices can move a window the car holds; the new hours are sent once.
    private func replanCarTimer(_ smart: SmartChargingPlan, prices: [ElectricityPricePoint], state: VehicleState) async {
        let vin = state.identity.vin
        guard let timer = preferences.carPlanTimer(for: vin),
              let horizon = ChargingPlanner.dataHorizonEnd(prices: prices),
              let next = timer.replanned(
                  windows: smart.plan.chargingWindows,
                  current: state.energy.schedules.first { $0.kind == .globalCharging }.flatMap(CarPlanTimer.Times.init),
                  pricesThrough: horizon, now: now()) else { return }
        preferences.setCarPlanTimer(next, for: vin)
        if next.phase == .requested { await followCarTimers(extraVIN: vin) }
    }

    private var hasCarChanges: Bool {
        plannerVINs(extraVIN: preferences.plannerTargetVIN).contains {
            preferences.carPlanTimer(for: $0) != nil || preferences.chargeLimitOverride(for: $0) != nil
        }
    }

    /// The planner was turned off: drop what was never sent and end what was, so it is restored.
    private func unwindCarChanges() async {
        guard hasCarChanges else {
            scheduler.cancel()
            return
        }
        let currentDate = now()
        for vin in plannerVINs(extraVIN: preferences.plannerTargetVIN) {
            if var timer = preferences.carPlanTimer(for: vin) {
                if timer.phase == .requested, !timer.keepHeld() {
                    preferences.setCarPlanTimer(nil, for: vin)
                } else {
                    timer.windowEnd = min(timer.windowEnd, currentDate)
                    preferences.setCarPlanTimer(timer, for: vin)
                }
            }
            if var override = preferences.chargeLimitOverride(for: vin) {
                if override.phase == .requested || override.phase == .released {
                    preferences.setChargeLimitOverride(nil, for: vin)
                } else {
                    override.until = min(override.until, currentDate)
                    preferences.setChargeLimitOverride(override, for: vin)
                }
            }
        }
        await followCarTimers(extraVIN: preferences.plannerTargetVIN)
        await followLimitOverrides(extraVIN: preferences.plannerTargetVIN)
    }

    private func followCarTimers(extraVIN: String?) async {
        for vin in plannerVINs(extraVIN: extraVIN) {
            guard var timer = preferences.carPlanTimer(for: vin) else { continue }
            // A timer counts as read back only in a reading made after the write.
            // While a command's optimistic value is showing, the state says what was sent, not what the car holds.
            var current: CarPlanTimer.Times??
            var readAt: Date?
            if let state = windowState(for: vin), state.optimisticCommandLockUntil == nil,
               let sentAt = timer.sentAt, state.freshness.fetchedAt > sentAt {
                readAt = state.freshness.fetchedAt
                current = .some(state.energy.schedules.first { $0.kind == .globalCharging }.flatMap(CarPlanTimer.Times.init))
            }
            switch timer.step(current: current, readAt: readAt, now: now()) {
            case .send(let times):
                let restoring = timer.phase == .saved
                switch await writeCar(.setGlobalChargeTimer(times.schedule), vin) {
                case .sent, .uncertain:
                    timer.phase = restoring ? .restoring : .sent
                    timer.sentAt = now()
                    preferences.setCarPlanTimer(timer, for: vin)
                case .refused(let reason):
                    if restoring {
                        let first = timer.noteRestoreFailure(now: now())
                        preferences.setCarPlanTimer(timer, for: vin)
                        if first {
                            notifyPlannerProblem(L10n.format("Your previous charging timer could not be restored. %@", reason))
                        }
                    } else {
                        preferences.setCarPlanTimer(timer.keepHeld() ? timer : nil, for: vin)
                        notifyPlannerProblem(L10n.format("The plan was not saved in the car. %@", reason))
                    }
                case .deferred:
                    break
                }
            case .markSaved:
                timer.phase = .saved
                timer.held = nil
                preferences.setCarPlanTimer(timer, for: vin)
            case .wait:
                break
            case .finished:
                preferences.setCarPlanTimer(timer.keepHeld() ? timer : nil, for: vin)
            case .keptOwnersChange:
                preferences.setCarPlanTimer(nil, for: vin)
                notifyPlannerProblem(L10n.text("The car's charging timer was changed, so Hisingen left it as it is."))
            case .notSaved:
                let keptEarlierHours = current == .some(timer.held) && timer.keepHeld()
                preferences.setCarPlanTimer(keptEarlierHours ? timer : nil, for: vin)
                notifyPlannerProblem(L10n.text("The car did not report the planned timer. Check the charging schedule in the car."))
            case .restoreUnconfirmed:
                preferences.setCarPlanTimer(nil, for: vin)
                notifyPlannerProblem(L10n.text("Your previous charging timer could not be confirmed. Check the charging schedule in the car."))
            }
        }
    }

    // MARK: - Temporary charge limits

    private func startNegativePriceLimit(zone: ElspotZone) async {
        let ceiling = preferences.plannerNegativePriceTarget
        guard ceiling > 0, let state = targetVehicleState(), !plannerOwnedByHomeAssistant(state.identity.vin),
              state.capabilityProfile.permits(.chargeTarget), preferences.features.contains(.remoteCharging),
              preferences.chargeLimitOverride(for: state.identity.vin) == nil,
              let current = state.energy.targetPercentage, current < ceiling,
              let end = await negativePriceEnd(zone), end > now() else { return }
        preferences.setChargeLimitOverride(ChargeLimitOverride(kind: .negativePrice, until: end, target: ceiling),
                                           for: state.identity.vin)
    }

    private func followLimitOverrides(extraVIN: String?) async {
        for vin in plannerVINs(extraVIN: extraVIN) {
            guard var override = preferences.chargeLimitOverride(for: vin), let state = windowState(for: vin) else { continue }
            let confirmed = state.optimisticCommandLockUntil == nil
            let isNewer = confirmed && (override.sentAt.map { state.freshness.fetchedAt > $0 } ?? false)
            // The limit to put back is taken from a current reading, never an old or patched one.
            let usable = override.phase != .requested || (confirmed && state.hasFreshReading(.battery, now: now()))
            switch override.step(current: usable ? state.energy.targetPercentage : nil, isNewer: isNewer,
                                 readAt: state.freshness.fetchedAt, now: now()) {
            case .send(let target, let usual):
                let restoring = override.phase == .applied
                switch await writeCar(.setChargeTarget(target), vin) {
                case .sent, .uncertain:
                    override.phase = restoring ? .restoring : .sent
                    override.usual = usual ?? override.usual
                    override.sentAt = now()
                    preferences.setChargeLimitOverride(override, for: vin)
                case .refused(let reason):
                    if restoring {
                        let first = override.noteRestoreFailure(now: now())
                        preferences.setChargeLimitOverride(override, for: vin)
                        if first {
                            notifyPlannerProblem(L10n.format("Your usual charge limit could not be restored. %@", reason))
                        }
                    } else {
                        release(override, vin: vin)
                        notifyPlannerProblem(L10n.format("The charge limit could not be changed. %@", reason))
                    }
                case .deferred:
                    break
                }
            case .markApplied:
                override.phase = .applied
                preferences.setChargeLimitOverride(override, for: vin)
            case .wait:
                break
            case .finished:
                preferences.setChargeLimitOverride(nil, for: vin)
            case .keptOwnersChange:
                release(override, vin: vin)
                notifyPlannerProblem(L10n.text("The charge limit was changed, so Hisingen left it as it is."))
            case .notApplied:
                release(override, vin: vin)
                notifyPlannerProblem(L10n.text("The car did not report the new charge limit. Check it in the car."))
            case .restoreUnconfirmed:
                preferences.setChargeLimitOverride(nil, for: vin)
                notifyPlannerProblem(L10n.text("Your usual charge limit could not be confirmed. Check it in the car."))
            }
        }
    }

    private func release(_ override: ChargeLimitOverride, vin: String) {
        var released = override
        released.phase = .released
        preferences.setChargeLimitOverride(released, for: vin)
    }

    // MARK: - Last viable start

    /// One warning when the last start that still meets Ready By is near, and another only when that
    /// moment changes materially. It sends nothing to the car and changes no limit.
    private func warnLastStartIfDue() {
        guard preferences.notifyPlannerLastStart, preferences.features.contains(.notifications) else { return }
        let currentDate = now()
        guard let state = targetVehicleState(), !plannerOwnedByHomeAssistant(state.identity.vin),
              !state.energy.chargingState.isActivelyCharging,
              state.hasFreshReading(.battery, now: currentDate),
              let target = state.energy.targetPercentage,
              let deadline = preferences.chargingPlanRules(now: currentDate, vin: state.identity.vin).readyBy else { return }
        let vin = state.identity.vin
        let capacity = state.configuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: vin)).kwh
        let energy = ChargingPlannerSupport.neededEnergyKwh(
            batteryPercentage: state.energy.batteryPercentage, targetPercentage: target, usableCapacityKwh: capacity)
        guard energy > 0.5 else { return }
        let measured = LastViableStart.measuredPowerKw(
            chargingLedger.recentChargingSessions(for: vin, limit: 20).filter { $0.place == .home }.map(\.averagePowerKw))
        guard let last = LastViableStart(now: currentDate, deadline: deadline, energyKwh: energy,
                                         powerKw: measured ?? preferences.electricityChargerPowerKw,
                                         targetPercentage: target),
              last.shouldWarn(at: currentDate, after: preferences.plannerLastStartWarning(for: vin)) else { return }
        preferences.setPlannerLastStartWarning(last.record(at: currentDate), for: vin)
        let basis = measured == nil
            ? L10n.format("Based on the %@ set in Settings.", Format.powerKw(last.powerKw))
            : L10n.format("Based on %@ measured in recent home charging.", Format.powerKw(last.powerKw))
        let message = currentDate > last.start
            ? L10n.format("%@ can no longer be reached by %@.", Format.percent(Double(target)), Format.shortTime(date: deadline))
            : L10n.format("Start charging by %@ to reach %@ by %@.", Format.shortTime(date: last.start),
                          Format.percent(Double(target)), Format.shortTime(date: deadline))
        notifier.notifyCommandNotice(title: L10n.text("Charging Planner"), body: message + " " + basis, subtitle: nil)
    }

    private func firstActiveCommittedWindow(now currentDate: Date, extraVIN: String?) -> DateInterval? {
        committedWindows(extraVIN: extraVIN).first { $0.window.end > currentDate }?.window
    }

    private func isCurrentForWindowEnd(_ generation: Int) -> Bool {
        !Task.isCancelled && self.generation == generation && preferences.smartChargingPlannerAvailable
    }

    private func isCurrent(_ generation: Int, zone: ElspotZone, vin: String?) -> Bool {
        guard !Task.isCancelled && self.generation == generation && preferences.smartChargingPlannerAvailable
            && preferences.electricityPriceZone == zone else {
            return false
        }
        if let configured = preferences.plannerTargetVIN, !configured.isEmpty {
            return configured == vin?.normalizedVIN
        }
        return latestState()?.identity.vin == vin
    }

    // MARK: - Market-price backfill

    /// Prices freshly fetched sessions that predate the series' coverage back in time.
    /// Sessions outside coverage stay untouched so a later pass can price them.
    private func backfillSpotCosts(zone: ElspotZone) async {
        // Swedish Elpriser spot backfill produces SEK/kWh amounts; never write SEK spot totals
        // into sessions belonging to non-Swedish markets (e.g. German/Dutch/Norwegian Tibber).
        guard preferences.marketCountry.offersMarketPricing else { return }
        let vins = activeVINs().filter { !$0.isEmpty }
        guard !vins.isEmpty else { return }
        // Always the market series: the stored spot cost is raw, and the rate policy adds the
        // user's markup and VAT on display. A provider's all-in price would count them twice.
        let prices = await priceSource.marketPrices(for: zone)
        let contract = preferences.electricityPriceContract
        for vin in vins {
            chargingLedger.backfillSpotEstimatedCosts(vin: vin, prices: contract.settle(prices))
        }
    }
}
