import Foundation
import OSLog
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    /// Preferred display order of the Charging card's detail rows. Identifiers not present
    /// keep their natural position after the ordered ones – so a partial list is safe.
    var chargingStatOrder: [String] {
        get {
            guard let raw = d.array(forKey: "charging_stat_order") as? [String] else { return [] }
            return raw
        }
        set { d.set(newValue, forKey: "charging_stat_order") }
    }

    /// Floating always-on-top panel while charging.
    var floatingChargingPanelEnabled: Bool {
        get { d.bool(forKey: "floating_charging_panel") }
        set { d.set(newValue, forKey: "floating_charging_panel") }
    }

    var electricityPricePerKwh: Double { get { let value = d.double(forKey: "electricity_price_per_kwh"); return value > 0 ? value : 2.0 } set { d.set(newValue, forKey: "electricity_price_per_kwh") } }
    var currencySymbol: String { get { let value = d.string(forKey: "electricity_currency_symbol") ?? ""; return value.isEmpty ? (Locale.current.currencySymbol ?? "kr") : value } set { d.set(newValue, forKey: "electricity_currency_symbol") } }
    /// Off-peak/night tariff, disabled by default so charging-cost estimates match
    /// `electricityPricePerKwh` unchanged unless the user opts in to a two-rate schedule.
    var nightTariffEnabled: Bool { get { d.bool(forKey: "night_tariff_enabled") } set { d.set(newValue, forKey: "night_tariff_enabled") } }
    var nightElectricityPricePerKwh: Double { get { let value = d.double(forKey: "night_electricity_price_per_kwh"); return value > 0 ? value : electricityPricePerKwh } set { d.set(newValue, forKey: "night_electricity_price_per_kwh") } }
    var nightTariffStartHour: Int { get { let value = d.object(forKey: "night_tariff_start_hour") as? Int; return min(max(value ?? 22, 0), 23) } set { d.set(min(max(newValue, 0), 23), forKey: "night_tariff_start_hour") } }
    var nightTariffEndHour: Int { get { let value = d.object(forKey: "night_tariff_end_hour") as? Int; return min(max(value ?? 6, 0), 23) } set { d.set(min(max(newValue, 0), 23), forKey: "night_tariff_end_hour") } }
    /// Swedish spot-price zone for the Charging Planner. Defaults to SE3, the most
    /// populous zone, so a first-run pick is one tap away rather than a wrong guess.
    var electricityPriceZone: ElspotZone {
        get { ElspotZone(rawValue: d.string(forKey: "electricity_price_zone") ?? "") ?? .se3 }
        set { d.set(newValue.rawValue, forKey: "electricity_price_zone") }
    }
    /// The evcc instance the reader asked Hisingen to read. Empty means evcc is never contacted.
    var evccAddress: String { get { d.string(forKey: "evcc_address") ?? "" } set { d.set(newValue, forKey: "evcc_address") } }
    /// Country for electricity pricing. An explicit pick wins; otherwise the saved ENTSO-E
    /// zone, older planner and automatic-rate settings, then the Mac's region decide. The
    /// getter never writes: it runs during SwiftUI body evaluation, and pinning a guess there
    /// kept a removed zone from restoring the inferred market.
    var marketCountry: MarketCountry {
        get {
            MarketCountry(rawValue: d.string(forKey: "electricity_market_country") ?? "")
                ?? inferredMarketCountry
        }
        set { d.set(newValue.rawValue, forKey: "electricity_market_country") }
    }

    /// What an install that has never picked a country gets. A saved ENTSO-E zone is a
    /// non-Swedish market; the planner and automatic rates imply Sweden; the region decides
    /// the rest.
    private var inferredMarketCountry: MarketCountry {
        if europeanSpotZone != nil { return .other }
        if features.contains(.smartChargingPlanner) || d.string(forKey: "electricity_rate_mode") == ElectricityRateMode.automatic.rawValue {
            return .sweden
        }
        return Locale.current.region?.identifier == "SE" ? .sweden : .other
    }

    /// One-time pin of the inferred country for installations that predate the picker, so
    /// turning the planner off later cannot move an existing Swedish install to "Other
    /// country". A zone is deliberately not pinned: removing it must restore the inference.
    func migrateMarketCountryOnce() {
        let flagKey = "electricity_market_country_inferred_v1"
        guard !d.bool(forKey: flagKey) else { return }
        if MarketCountry(rawValue: d.string(forKey: "electricity_market_country") ?? "") == nil,
           inferredMarketCountry == .sweden {
            d.set(MarketCountry.sweden.rawValue, forKey: "electricity_market_country")
        }
        d.set(true, forKey: flagKey)
    }
    /// True when a Tibber home is connected. The home id is the non-secret marker; the token
    /// lives in the Keychain and `HomeChargingStore.clearTibber()` removes both together.
    var hasConnectedTibberHome: Bool {
        d.data(forKey: HomeChargingStore.tibberHomeKey) != nil
    }

    /// A price source for automatic rates, price alerts and planner automation.
    /// The selected Tibber home or Swedish spot series can supply one.
    var hasPriceSource: Bool {
        if electricityProvider == .tibber, hasConnectedTibberHome { return true }
        return marketCountry.offersMarketPricing
    }

    /// The planner needs a price series, so the feature switch alone is not enough.
    var europeanSpotZone: EuropeanSpotZone? {
        get { d.string(forKey: "european_spot_zone").flatMap(EuropeanSpotZone.init(rawValue:)) }
        set {
            if newValue != europeanSpotZone { d.removeObject(forKey: "planner_entsoe_consent") }
            d.set(newValue?.rawValue, forKey: "european_spot_zone")
        }
    }

    /// Taxes and fees on the market price, kept per zone because they differ by country and grid.
    func marketCharges(for zone: EuropeanSpotZone) -> MarketCharges {
        d.data(forKey: "market_charges_\(zone.rawValue)")
            .flatMap { try? JSONDecoder().decode(MarketCharges.self, from: $0) } ?? MarketCharges()
    }

    func setMarketCharges(_ charges: MarketCharges, for zone: EuropeanSpotZone) {
        let key = "market_charges_\(zone.rawValue)"
        if charges.isEmpty { d.removeObject(forKey: key) } else { d.set(try? JSONEncoder().encode(charges), forKey: key) }
    }

    var advisorySpotZone: EuropeanSpotZone? {
        hasPriceSource ? nil : europeanSpotZone
    }

    var canConfigureChargingPlanner: Bool { hasPriceSource || europeanSpotZone != nil }

    var chargingPlannerReadoutAvailable: Bool {
        canConfigureChargingPlanner && features.contains(.smartChargingPlanner)
    }

    var smartChargingPlannerAvailable: Bool {
        chargingPlannerReadoutAvailable && (hasPriceSource || plannerAutoStartEnabled)
    }
    /// Fixed rate (the typed-in price per kWh) or automatic (spot price plus provider markup).
    /// Fixed by default so existing installs keep their figures until the user opts in.
    var electricityRateMode: ElectricityRateMode {
        get { ElectricityRateMode(rawValue: d.string(forKey: "electricity_rate_mode") ?? "") ?? .fixed }
        set { d.set(newValue.rawValue, forKey: "electricity_rate_mode") }
    }
    var electricityProvider: ElectricityProvider {
        get { ElectricityProvider(rawValue: d.string(forKey: "electricity_provider") ?? "") ?? .other }
        set { d.set(newValue.rawValue, forKey: "electricity_provider") }
    }
    /// 15-minute is the market's own granularity since 2025-10-01, so it is the default.
    var electricityPriceContract: ElectricityPriceContract {
        get { ElectricityPriceContract(rawValue: d.string(forKey: "electricity_price_contract") ?? "") ?? .quarterHour }
        set { d.set(newValue.rawValue, forKey: "electricity_price_contract") }
    }
    /// The provider's markup (påslag) over spot, in öre/kWh excluding VAT.
    var electricityMarkupOrePerKwh: Double {
        get { max(0, d.double(forKey: "electricity_markup_ore_per_kwh")) }
        set { d.set(min(max(newValue, 0), 1_000), forKey: "electricity_markup_ore_per_kwh") }
    }
    /// Energy tax, grid fee and anything else the user wants counted, in öre/kWh excluding VAT.
    var electricityOtherChargesOrePerKwh: Double {
        get { max(0, d.double(forKey: "electricity_other_charges_ore_per_kwh")) }
        set { d.set(min(max(newValue, 0), 1_000), forKey: "electricity_other_charges_ore_per_kwh") }
    }
    var electricityIncludesVAT: Bool { get { boolDefaultTrue("electricity_includes_vat") } set { d.set(newValue, forKey: "electricity_includes_vat") } }
    var electricityRatePolicy: ElectricityRatePolicy {
        ElectricityRatePolicy(
            mode: hasPriceSource ? electricityRateMode : .fixed, provider: electricityProvider, contract: electricityPriceContract,
            markupOrePerKwh: electricityMarkupOrePerKwh, otherChargesOrePerKwh: electricityOtherChargesOrePerKwh,
            includesVAT: electricityIncludesVAT
        )
    }
    var demandPeakRule: MonthlyDemandPeaks.Rule {
        get { d.string(forKey: "demand_peak_rule").flatMap(MonthlyDemandPeaks.Rule.init(rawValue:)) ?? .distinctDays }
        set { d.set(newValue.rawValue, forKey: "demand_peak_rule") }
    }

    var demandPlanCapKw: Double {
        get { d.double(forKey: "demand_plan_cap_kw") }
        set { d.set(newValue.isFinite ? max(0, min(newValue, 100)) : 0, forKey: "demand_plan_cap_kw") }
    }

    /// Assumed charger output used to convert the energy still needed into whole
    /// charging hours when the vehicle is not reporting a live charging rate.
    var electricityChargerPowerKw: Double {
        get { let value = d.double(forKey: "electricity_charger_power_kw"); return value > 0 ? value : 7.4 }
        set { d.set(max(1, min(newValue, 250)), forKey: "electricity_charger_power_kw") }
    }

    /// The saved charge location the Charging Planner's solar forecast is drawn for. `nil` follows
    /// the car's reported position. The identifier is the backend's own, so a location that is
    /// later removed simply stops matching and the forecast falls back to the car.
    var solarForecastLocationID: String? {
        get {
            let value = d.string(forKey: "solar_forecast_location_id")
            return value?.isEmpty == false ? value : nil
        }
        set {
            if let newValue, !newValue.isEmpty {
                d.set(newValue, forKey: "solar_forecast_location_id")
            } else {
                d.removeObject(forKey: "solar_forecast_location_id")
            }
        }
    }

    /// The reader's own panel array, typed into Settings and kept on this Mac. The size stays
    /// local; only the tilt and direction go to Open-Meteo, to ask for the radiation on the panels.
    /// Zero means no array, and the forecast stays radiation only.
    var solarArrayKwp: Double {
        get { let value = d.double(forKey: "solar_array_kwp"); return value.isFinite ? max(0, value) : 0 }
        set { d.set(max(0, min(newValue, SolarArray.maximumKwp)), forKey: "solar_array_kwp") }
    }

    /// Panel tilt in degrees, 0 flat to 90 upright. 35 is a common roof pitch.
    var solarArrayTiltDegrees: Double {
        get { d.object(forKey: "solar_array_tilt_degrees") == nil ? 35 : d.double(forKey: "solar_array_tilt_degrees") }
        set { d.set(max(0, min(newValue, 90)), forKey: "solar_array_tilt_degrees") }
    }

    /// Panel direction in Open-Meteo's convention: 0 is south, -90 east, 90 west, ±180 north.
    var solarArrayAzimuthDegrees: Double {
        get { d.double(forKey: "solar_array_azimuth_degrees") }
        set { d.set(max(-180, min(newValue, 180)), forKey: "solar_array_azimuth_degrees") }
    }

    /// The array the forecast estimates output for, or nil while the size is zero.
    var solarArray: SolarArray? {
        SolarArray(kwp: solarArrayKwp, tiltDegrees: solarArrayTiltDegrees, azimuthDegrees: solarArrayAzimuthDegrees)
    }

    /// The consent that lets the planner send `startChargingOverride` on its own when the
    /// planned window opens and the vehicle is plugged in. Deliberately not transferable
    /// through settings archives and not part of any bulk-enable action.
    var plannerAutoStartEnabled: Bool {
        get {
            if let zone = advisorySpotZone {
                return d.string(forKey: "planner_entsoe_consent") == zone.rawValue
            }
            return d.bool(forKey: "planner_auto_start_enabled")
        }
        set {
            d.set(newValue && advisorySpotZone == nil, forKey: "planner_auto_start_enabled")
            d.set(newValue ? advisorySpotZone?.rawValue : nil, forKey: "planner_entsoe_consent")
        }
    }

    /// Opt-in sleep prevention. Off by default, and off unless auto-start is also on: with no
    /// command to send at the window, there is nothing to stay awake for. Not transferable
    /// with settings archives, like the auto-start consent it belongs to.
    var plannerKeepAwakeEnabled: Bool { get { d.bool(forKey: "planner_keep_awake_enabled") } set { d.set(newValue, forKey: "planner_keep_awake_enabled") } }

    /// Minutes after midnight when charging should be done, or `nil` when no time is set.
    var plannerReadyByMinute: Int? {
        get { (d.object(forKey: "planner_ready_by_minute") as? Int).flatMap { (0..<1_440).contains($0) ? $0 : nil } }
        set { d.set(newValue.map { min(max($0, 0), 1_439) }, forKey: "planner_ready_by_minute") }
    }

    /// Departure times that differ from the daily one, by weekday (1 is Sunday). A negative minute
    /// means no departure that day. Empty keeps the daily time every day.
    var plannerWeekdayReadyBy: [Int: Int] {
        get {
            let stored = d.dictionary(forKey: "planner_ready_by_weekdays") as? [String: Int] ?? [:]
            return Dictionary(uniqueKeysWithValues: stored.compactMap { key, minute in
                Int(key).flatMap { (1...7).contains($0) ? ($0, minute) : nil }
            })
        }
        set {
            d.set(Dictionary(uniqueKeysWithValues: newValue.map { (String($0.key), $0.value) }), forKey: "planner_ready_by_weekdays")
        }
    }

    /// The battery level the planner charges to at once, whatever the price. Zero is off.
    var plannerMinimumPercentage: Int {
        get { min(max(d.integer(forKey: "planner_minimum_percentage"), 0), 80) }
        set { d.set(min(max(newValue, 0), 80), forKey: "planner_minimum_percentage") }
    }

    var plannerSplitsWindows: Bool {
        get { d.bool(forKey: "planner_splits_windows") }
        set { d.set(newValue, forKey: "planner_splits_windows") }
    }

    /// The household cap wins over Ready By and the minimum charge. Off keeps the earlier behaviour.
    var plannerCapIsStrict: Bool {
        get { d.bool(forKey: "planner_cap_is_strict") }
        set { d.set(newValue, forKey: "planner_cap_is_strict") }
    }

    /// Zero means no budget.
    var monthlyChargingBudget: Double {
        get { d.double(forKey: "monthly_charging_budget") }
        set { d.set(newValue.isFinite ? max(0, newValue) : 0, forKey: "monthly_charging_budget") }
    }

    /// The crossings already told, so each is told once a month for one budget figure.
    var chargingBudgetAlerts: [String] {
        get { d.stringArray(forKey: "monthly_charging_budget_alerts") ?? [] }
        set { d.set(newValue, forKey: "monthly_charging_budget_alerts") }
    }

    /// Weekdays with a planned departure, 1 for Sunday. Empty when every day has one or none is set.
    var plannedDepartureWeekdays: Set<Int> {
        guard let daily = plannerReadyByMinute else { return [] }
        let overrides = plannerWeekdayReadyBy
        return Set((1...7).filter { (0..<1_440).contains(overrides[$0] ?? daily) })
    }

    /// Warns when the last start that still meets Ready By is near.
    var notifyPlannerLastStart: Bool {
        get { boolDefaultTrue("notify_planner_last_start") }
        set { d.set(newValue, forKey: "notify_planner_last_start") }
    }

    func chargingPlanRules(now: Date, vin: String? = nil) -> ChargingPlanRules {
        let trip = vin.flatMap { chargeLimitOverride(for: $0)?.readyBy(now: now) }
        // Winter storage pauses the minimum charge, which could otherwise fill above its limit.
        let stored = vin.flatMap { chargeLimitOverride(for: $0)?.kind } == .storage
        return ChargingPlanRules(readyBy: trip ?? ChargingPlanRules.nextReadyBy(daily: plannerReadyByMinute, weekdays: plannerWeekdayReadyBy, after: now),
                          minimumPercentage: stored ? 0 : plannerMinimumPercentage, splitsWindows: plannerSplitsWindows,
                          capIsStrict: plannerCapIsStrict)
    }

    /// Grid energy from the current level to the reader's minimum, never past the charge limit. Zero
    /// when the battery is already there.
    func plannerMinimumEnergyKwh(for state: VehicleState, capacityKwh: Double) -> Double {
        guard chargeLimitOverride(for: state.identity.vin)?.kind != .storage,
              plannerMinimumPercentage > 0, let limit = state.energy.targetPercentage else { return 0 }
        return ChargingPlannerSupport.neededEnergyKwh(
            batteryPercentage: state.energy.batteryPercentage,
            targetPercentage: min(plannerMinimumPercentage, limit), usableCapacityKwh: capacityKwh)
    }

    /// Explicit target vehicle for the charging planner; `nil` follows the active vehicle.
    var plannerTargetVIN: String? {
        get {
            guard let raw = d.string(forKey: "planner_target_vin")?.normalizedVIN, !raw.isEmpty else { return nil }
            return raw
        }
        set {
            let normalized = newValue?.normalizedVIN
            if let normalized, !normalized.isEmpty {
                d.set(normalized, forKey: "planner_target_vin")
            } else {
                d.removeObject(forKey: "planner_target_vin")
            }
        }
    }

    /// The window the planner's auto-start is running for a vehicle. Its end is fixed when the
    /// start command is acknowledged, so slower-than-planned charging stops there instead of
    /// extending the plan. Persisted so a relaunch inside the window still ends it.
    func plannerWindow(for vin: String) -> DateInterval? {
        let key = vin.normalizedVIN
        guard !key.isEmpty,
              let all = map("planner_windows_v1") as [String: [Double]]?,
              let pair = all[key], pair.count == 2 else { return nil }
        let start = Date(timeIntervalSince1970: pair[0])
        let end = Date(timeIntervalSince1970: pair[1])
        guard end > start else { return nil }
        return DateInterval(start: start, end: end)
    }

    /// The device that received the start for the running window. The stop goes to the same one,
    /// even when the reader has since chosen another.
    func plannerWindowExecutor(for vin: String) -> PlannerExecutor {
        storedExecutor("planner_window_executors_v1", for: vin) ?? .vehicle
    }

    /// The device the reader chose for future windows. The car until they pick a charger.
    func plannerExecutor(for vin: String) -> PlannerExecutor {
        storedExecutor("planner_executors_v1", for: vin) ?? .vehicle
    }

    func setPlannerExecutor(_ executor: PlannerExecutor, for vin: String) {
        storeExecutor(executor, key: "planner_executors_v1", for: vin)
    }

    private func storedExecutor(_ key: String, for vin: String) -> PlannerExecutor? {
        let all: [String: String]? = map(key)
        return all?[vin.normalizedVIN].flatMap(PlannerExecutor.init(storageValue:))
    }

    private func storeExecutor(_ executor: PlannerExecutor?, key: String, for vin: String) {
        let normalized = vin.normalizedVIN
        guard !normalized.isEmpty else { return }
        var all: [String: String] = map(key) ?? [:]
        all[normalized] = executor?.storageValue
        d.set(all, forKey: key)
    }

    func setPlannerWindow(_ window: DateInterval?, executor: PlannerExecutor = .vehicle, for vin: String) {
        storeExecutor(window == nil ? nil : executor, key: "planner_window_executors_v1", for: vin)
        let key = vin.normalizedVIN
        guard !key.isEmpty else { return }
        var all: [String: [Double]] = map("planner_windows_v1") ?? [:]
        if let window {
            all[key] = [window.start.timeIntervalSince1970, window.end.timeIntervalSince1970]
        } else {
            all.removeValue(forKey: key)
        }
        d.set(all, forKey: "planner_windows_v1")
    }

    /// A change of device that is waiting until it is safe.
    func plannerHandover(for vin: String) -> PlanHandover? {
        let all: [String: [String]]? = map("planner_handovers_v1")
        guard let pair = all?[vin.normalizedVIN], pair.count == 2,
              let target = PlannerExecutor(storageValue: pair[0]), let at = TimeInterval(pair[1]) else { return nil }
        return PlanHandover(target: target, requestedAt: Date(timeIntervalSince1970: at))
    }

    func setPlannerHandover(_ handover: PlanHandover?, for vin: String) {
        setPlannerEntry(handover.map { [$0.target.storageValue, String($0.requestedAt.timeIntervalSince1970)] },
                        key: "planner_handovers_v1", for: vin)
    }

    /// A window whose end was slept through. No new start goes out while one is open.
    func unconfirmedPlannerStop(for vin: String) -> UnconfirmedPlanStop? {
        let all: [String: [String]]? = map("planner_unconfirmed_stops_v1")
        guard let pair = all?[vin.normalizedVIN], pair.count == 2,
              let executor = PlannerExecutor(storageValue: pair[0]), let end = TimeInterval(pair[1]) else { return nil }
        return UnconfirmedPlanStop(executor: executor, windowEnd: Date(timeIntervalSince1970: end))
    }

    func setUnconfirmedPlannerStop(_ stop: UnconfirmedPlanStop?, for vin: String) {
        setPlannerEntry(stop.map { [$0.executor.storageValue, String($0.windowEnd.timeIntervalSince1970)] },
                        key: "planner_unconfirmed_stops_v1", for: vin)
    }

    /// The planned window held by the car's own timer, until the previous timer is back.
    func carPlanTimer(for vin: String) -> CarPlanTimer? {
        let all: [String: Data]? = map("planner_car_timers_v1")
        return all?[vin.normalizedVIN].flatMap { try? JSONDecoder().decode(CarPlanTimer.self, from: $0) }
    }

    func setCarPlanTimer(_ timer: CarPlanTimer?, for vin: String) {
        let normalized = vin.normalizedVIN
        guard !normalized.isEmpty else { return }
        var all: [String: Data] = map("planner_car_timers_v1") ?? [:]
        all[normalized] = timer.flatMap { try? JSONEncoder().encode($0) }
        d.set(all, forKey: "planner_car_timers_v1")
    }

    func chargeLimitOverride(for vin: String) -> ChargeLimitOverride? {
        let all: [String: Data]? = map("planner_limit_overrides_v1")
        return all?[vin.normalizedVIN].flatMap { try? JSONDecoder().decode(ChargeLimitOverride.self, from: $0) }
    }

    func setChargeLimitOverride(_ override: ChargeLimitOverride?, for vin: String) {
        let normalized = vin.normalizedVIN
        guard !normalized.isEmpty else { return }
        var all: [String: Data] = map("planner_limit_overrides_v1") ?? [:]
        all[normalized] = override.flatMap { try? JSONEncoder().encode($0) }
        d.set(all, forKey: "planner_limit_overrides_v1")
    }

    /// The limit the reader allows while the total price is below zero. Zero is off.
    var plannerNegativePriceTarget: Int {
        get { min(max(d.integer(forKey: "planner_negative_price_target"), 0), 100) }
        set { d.set(min(max(newValue, 0), 100), forKey: "planner_negative_price_target") }
    }

    /// Finish close to departure when the forecast there is below freezing.
    var plannerFinishLateWhenCold: Bool {
        get { d.bool(forKey: "planner_finish_late_when_cold") }
        set { d.set(newValue, forKey: "planner_finish_late_when_cold") }
    }

    private func setPlannerEntry(_ value: [String]?, key: String, for vin: String) {
        let normalized = vin.normalizedVIN
        guard !normalized.isEmpty else { return }
        var all: [String: [String]] = map(key) ?? [:]
        all[normalized] = value
        d.set(all, forKey: key)
    }

    func plannerLastStartWarning(for vin: String) -> LastViableStart.Warned? {
        let all: [String: [Double]]? = map("planner_last_start_v1")
        guard let v = all?[vin.normalizedVIN], v.count == 4 else { return nil }
        return LastViableStart.Warned(deadline: Date(timeIntervalSince1970: v[0]), targetPercentage: Int(v[1]),
                                      start: Date(timeIntervalSince1970: v[2]), tooLate: v[3] == 1)
    }

    func setPlannerLastStartWarning(_ warned: LastViableStart.Warned, for vin: String) {
        let normalized = vin.normalizedVIN
        guard !normalized.isEmpty else { return }
        var all: [String: [Double]] = map("planner_last_start_v1") ?? [:]
        all[normalized] = [warned.deadline.timeIntervalSince1970, Double(warned.targetPercentage),
                           warned.start.timeIntervalSince1970, warned.tooLate ? 1 : 0]
        d.set(all, forKey: "planner_last_start_v1")
    }

    /// Well-to-wheel grid carbon intensity used only for the History tab's indicative
    /// "emissions avoided vs petrol" figure. Defaults to a middle-of-the-road European blend;
    /// a Nordic grid is far cleaner, a coal-heavy one dirtier, hence it is user-adjustable.
    var gridCarbonIntensityGramsPerKwh: Double { get { let value = d.double(forKey: "grid_carbon_intensity_g_per_kwh"); return value > 0 ? value : 120 } set { d.set(min(max(newValue, 0), 1_200), forKey: "grid_carbon_intensity_g_per_kwh") } }

    /// The petrol car the reader compares against. Zero until entered; there is no default car.
    var petrolReferenceLitresPer100Km: Double {
        get { d.double(forKey: "petrol_reference_l_per_100km") }
        set { d.set(newValue, forKey: "petrol_reference_l_per_100km") }
    }

    var petrolReferencePricePerLitre: Double {
        get { d.double(forKey: "petrol_reference_price_per_litre") }
        set { d.set(newValue, forKey: "petrol_reference_price_per_litre") }
    }

    /// The optional Electricity Maps token behind the live grid-carbon line. The key itself is
    /// in the Keychain; this asks only whether one is saved. No key means no live line at all.
    var hasElectricityMapsKey: Bool { keychain.hasStoredElectricityMapsKey }
    func saveElectricityMapsKey(_ key: String) throws { try keychain.saveElectricityMapsKey(key) }
    func clearElectricityMapsKey() throws { try keychain.deleteElectricityMapsKey() }
}
