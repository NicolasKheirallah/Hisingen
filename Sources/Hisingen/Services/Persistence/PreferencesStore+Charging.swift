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

    /// The battery level the planner charges to at once, whatever the price. Zero is off.
    var plannerMinimumPercentage: Int {
        get { min(max(d.integer(forKey: "planner_minimum_percentage"), 0), 80) }
        set { d.set(min(max(newValue, 0), 80), forKey: "planner_minimum_percentage") }
    }

    var plannerSplitsWindows: Bool {
        get { d.bool(forKey: "planner_splits_windows") }
        set { d.set(newValue, forKey: "planner_splits_windows") }
    }

    func chargingPlanRules(now: Date) -> ChargingPlanRules {
        ChargingPlanRules(readyBy: plannerReadyByMinute.flatMap { ChargingPlanRules.nextReadyBy(minuteOfDay: $0, after: now) },
                          minimumPercentage: plannerMinimumPercentage, splitsWindows: plannerSplitsWindows)
    }

    /// Grid energy from the current level to the reader's minimum, never past the charge limit. Zero
    /// when the battery is already there.
    func plannerMinimumEnergyKwh(for state: VehicleState, capacityKwh: Double) -> Double {
        guard plannerMinimumPercentage > 0, let limit = state.energy.targetPercentage else { return 0 }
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

    func setPlannerWindow(_ window: DateInterval?, for vin: String) {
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

    /// Well-to-wheel grid carbon intensity used only for the History tab's indicative
    /// "emissions avoided vs petrol" figure. Defaults to a middle-of-the-road European blend;
    /// a Nordic grid is far cleaner, a coal-heavy one dirtier, hence it is user-adjustable.
    var gridCarbonIntensityGramsPerKwh: Double { get { let value = d.double(forKey: "grid_carbon_intensity_g_per_kwh"); return value > 0 ? value : 120 } set { d.set(min(max(newValue, 0), 1_200), forKey: "grid_carbon_intensity_g_per_kwh") } }

    /// The optional Electricity Maps token behind the live grid-carbon line. The key itself is
    /// in the Keychain; this asks only whether one is saved. No key means no live line at all.
    var hasElectricityMapsKey: Bool { keychain.hasStoredElectricityMapsKey }
    func saveElectricityMapsKey(_ key: String) throws { try keychain.saveElectricityMapsKey(key) }
    func clearElectricityMapsKey() throws { try keychain.deleteElectricityMapsKey() }
}
