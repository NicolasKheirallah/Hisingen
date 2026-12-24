import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Dashboard card for the opt-in Smart Charging Planner. Reads (via the shared price
/// provider – cached, one fetch per day after publication) today's and tomorrow's prices
/// from the connected provider (Tibber), or the Swedish spot prices for the selected zone
/// when none is connected or it cannot answer, then shows the cheapest contiguous whole-hour
/// window that covers the energy still needed between the current battery level and the
/// set charge limit, with the price of charging right now as the baseline, a 48-hour
/// price outlook chart, and a freshness line.
@MainActor
struct ChargingPlannerCard: View {
    let state: VehicleState
    var showsHomePlan = true
    var scenarioDeparture: Binding<Date>?
    var onOpenPlanner: (() -> Void)? = nil

    static func isAvailable(state: VehicleState, preferences: PreferencesStore) -> Bool {
        TabItemAvailability.of(
            .controlsChargingPlanner,
            state: state,
            enabledFeatures: preferences.features.enabled,
            plannerAvailable: preferences.chargingPlannerReadoutAvailable
        ) == .drawable
    }

    @Environment(\.preferencesStore) private var preferences
    @Environment(\.homeCharging) private var homeCharging
    @Environment(\.historyWorkspace) private var history
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.dynamicTypeSize) private var typeSize
    @State private var points: [ElectricityPricePoint] = []
    @State private var hasLoaded = false
    @State private var fetchedAt: Date?
    @State private var resolved: PlannerPrices?
    @State private var solarOutcome: SolarForecastOutcome?
    @State private var forecastArray: SolarArray?
    /// Bumped when the reader picks another place, so the task below runs again for it.
    @State private var solarPlaceChange = 0
    @State private var gridCarbon: GridCarbonReading?
    @State private var demandPeaks: MonthlyDemandPeaks?
    @State private var peakFee: PeakFeeEstimate?
    @State private var speeds = ChargingSpeedHistory()
    @State private var confirmsCarTimer = false
    @State private var tripDeparture = Date().addingTimeInterval(24 * 3_600)
    @State private var tripTarget = 0
    @State private var storageTarget = 60
    /// Bumped when the request to save in the car changes, so the card redraws.
    @State private var carTimerChange = 0

    private let provider = PlannerPriceProvider.shared

    private var zone: ElspotZone { preferences.electricityPriceZone }

    private var demandCapKw: Double? {
        homeCharging?.plannerCapKw(for: state)
    }

    private var demandTaskID: String? {
        let cap = demandCapKw ?? 0
        guard cap > 0 || homeCharging?.gridTariff.capacityPeak(on: Date()) != nil, let homeCharging else { return nil }
        let hour = Int(state.freshness.fetchedAt.timeIntervalSince1970 / 3_600)
        return "\(state.identity.vin)|\(cap)|\(hour)|\(homeCharging.tibberHome?.id ?? "")|\(homeCharging.houseMeter.meter?.id ?? "")"
    }

    /// One localized sentence, not three concatenated fragments, so translators can reorder
    /// it. The zone code and the source name are data, not copy, and stay unlocalized.
    private var resolvedCurrencySymbol: String {
        guard basis != .fixed else { return preferences.currencySymbol }
        return resolved?.currencySymbol(fallback: preferences.currencySymbol) ?? preferences.currencySymbol
    }

    private var attributionLine: String {
        if resolved?.origin == .tibber {
            let basis = resolved?.includesNetworkFee == true
                ? L10n.text("Tibber prices include taxes and your network fee")
                : L10n.text("Tibber prices include taxes, not grid fees")
            guard let fetchedAt else { return basis }
            return L10n.format("%@ · fetched %@", basis, Format.shortTime(date: fetchedAt))
        }
        if let resolved, resolved.rawMarketPoints != nil {
            let source = L10n.format("%@ · %@", zone.rawValue, "elprisetjustnu.se")
            let basis = preferences.electricityRatePolicy.basisDescription
            var line = L10n.format("%@ · %@", basis, source)
            if resolved.includesNetworkFee {
                line = L10n.format("%@ · %@", line, L10n.text("Grid Tariff"))
            }
            if let fetchedAt {
                line = L10n.format("%@ · fetched %@", line, Format.shortTime(date: fetchedAt))
            }
            return line
        }
        let marketLine: String
        if let fetchedAt {
            marketLine = L10n.format("Spot prices exclude taxes and grid fees · %@ · elprisetjustnu.se, fetched %@",
                                     zone.rawValue, Format.shortTime(date: fetchedAt))
        } else {
            marketLine = L10n.format("Spot prices exclude taxes and grid fees · %@ · elprisetjustnu.se", zone.rawValue)
        }
        return marketLine
    }

    private var cardChangeAnimation: Animation? { reduceMotion ? nil : Motion.cardChange }
    /// Reduce Motion keeps the fade and drops the movement.
    private var plannerTransition: AnyTransition {
        .hisPop
    }

    /// Changes with the reader's panel settings, so the forecast is asked again for the new tilt.
    private var solarArrayKey: String {
        guard let array = preferences.solarArray else { return "" }
        return "\(array.kwp)/\(array.tiltDegrees)/\(array.azimuthDegrees)"
    }

    private var plannerTaskID: String {
        let place = preferences.solarForecastLocationID ?? ""
        let weather = preferences.features.contains(.vehicleWeather)
        return "\(zone.rawValue)|\(state.identity.vin)|\(state.freshness.fetchedAt.timeIntervalSince1970)|\(solarPlaceChange)|\(solarArrayKey)|\(place)|\(weather)"
    }

    var body: some View {
        if Self.isAvailable(state: state, preferences: preferences) {
            plannerContent
                .task(id: "speed|\(plannerTaskID)") {
                    guard let history else { return }
                    let measured = await history.chargingSpeeds(vin: state.identity.vin, capacityKwh: capacityKwh)
                    guard !Task.isCancelled else { return }
                    speeds = measured
                }
                .task(id: plannerTaskID) {
                    solarOutcome = nil
                    guard onOpenPlanner == nil else { return }
                    let array = preferences.solarArray
                    let outcome = await Self.solarOutcome(for: state, preferences: preferences, array: array)
                    guard !Task.isCancelled else { return }
                    forecastArray = array
                    solarOutcome = outcome
                }
        }
    }

    private var scenarioSolar: DepartureScenario.SolarInput? {
        guard preferences.features.contains(.vehicleWeather), let array = preferences.solarArray,
              case .forecast(let forecast, _) = advisorForecast(for: array) else { return nil }
        return .init(forecast: forecast, array: array)
    }

    private var forecastPoints: [SolarForecastPoint] {
        guard case .forecast(let forecast, _) = solarOutcome else { return [] }
        return forecast.upcoming(after: Date())
    }

    @ViewBuilder
    private func solarSection(plan: ChargingPlan?) -> some View {
        if case .forecast(let forecast, let place) = solarOutcome {
            SolarForecastLine(
                forecast: forecast, place: place, plan: plan, array: preferences.solarArray, chargerKw: plannerPowerKw,
                outlookEnd: Self.solarOutlookEnd(after: Date(), zone: forecast.timeZone),
                places: solarPlaces, onSelectPlace: selectSolarPlace
            )
            .transition(plannerTransition)
        } else if let solarOutcome {
            SolarForecastStatusLine(outcome: solarOutcome)
                .transition(plannerTransition)
        }
    }

    @ViewBuilder
    private var plannerContent: some View {
        if let zone = preferences.advisorySpotZone {
            EuropeanSpotPlannerCard(state: state, zone: zone, preferences: preferences,
                                    scenarioDeparture: scenarioDeparture, solar: scenarioSolar) { plan in
                if onOpenPlanner == nil {
                    solarSection(plan: plan)
                    ChargingSpeedRows(speeds: speeds, configuredKw: preferences.electricityChargerPowerKw,
                                      learnedKw: learnedPowerKw, capacityKwh: capacityKwh)
                    PlanningToolsView(
                        state: state, capacityKwh: capacityKwh, chargerKw: plannerPowerKw,
                        energyKwh: neededEnergyKwh, plan: plan, prices: [], solar: scenarioSolar,
                        currency: preferences.currencySymbol, zone: nil, onChange: { carTimerChange += 1 })
                }
            }
        } else {
            VStack(alignment: .leading, spacing: 10) {
                cardContent
                if let scenarioDeparture {
                    DepartureScenarioView(state: state, departure: scenarioDeparture,
                                          prices: priceSeries, currency: resolvedCurrencySymbol, solar: scenarioSolar,
                                          hasCap: demandCapKw != nil) { window, power in
                        guard let cap = demandCapKw else { return true }
                        return demandPeaks?.fits(window, chargerKw: power, capKw: cap) == true
                    }
                    .padding(.horizontal, HisingenTheme.cardPadding)
                }
            }
            // Crossing the charge threshold in either direction must animate
            // the card's own insertion/removal, not snap it.
            .animation(cardChangeAnimation, value: neededEnergyKwh > 0.5)
            .task(id: demandTaskID) {
                demandPeaks = nil
                peakFee = nil
                guard demandTaskID != nil, let homeCharging else { return }
                let fee = await homeCharging.plannerPeakFee(for: state, chargerKw: plannerPowerKw)
                let peaks = demandCapKw == nil ? nil
                    : await homeCharging.demandPeaks(rule: preferences.demandPeakRule, now: .now)
                guard !Task.isCancelled else { return }
                demandPeaks = peaks
                peakFee = fee
            }
            .task(id: plannerTaskID) {
                async let carbon = Self.gridCarbon(preferences: preferences, zone: zone)
                let answer = await provider.resolve(zone: zone)
                let reading = await carbon
                guard !Task.isCancelled else { return }
                points = answer.points
                fetchedAt = answer.fetchedAt
                resolved = answer
                gridCarbon = reading
                hasLoaded = true
            }
        }
    }

    /// Open-Meteo radiation at the chosen saved charge location, or at the car's coordinates. The
    /// forecast adds a line only; every way it can be missing is an outcome that says why. It
    /// sends a position to Open-Meteo, so it follows the Vehicle Weather setting.
    private static func solarOutcome(for state: VehicleState, preferences: PreferencesStore, array: SolarArray?) async -> SolarForecastOutcome {
        let place = SolarForecastLoader.place(
            vehicleLocation: state.location,
            savedLocations: state.savedChargeLocations,
            chosenID: preferences.solarForecastLocationID
        )
        return await SolarForecastLoader.load(
            vehicleWeatherEnabled: preferences.features.contains(.vehicleWeather),
            place: place,
            array: array,
            provider: SolarForecastClient()
        )
    }

    /// The saved charge locations the forecast can be drawn for: those with a name and a position.
    private var solarPlaces: [SolarForecastPlaceChoice] {
        state.savedChargeLocations.compactMap { spot in
            guard spot.latitude != nil, spot.longitude != nil, !spot.alias.isEmpty else { return nil }
            return SolarForecastPlaceChoice(id: spot.id, alias: spot.alias)
        }
    }

    private static func solarOutlookEnd(after now: Date, zone: TimeZone) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        return calendar.date(byAdding: .day, value: 2, to: calendar.startOfDay(for: now))
            ?? now.addingTimeInterval(2 * 86_400)
    }

    private func selectSolarPlace(_ id: String?) {
        preferences.solarForecastLocationID = id
        solarPlaceChange += 1
    }

    /// The live carbon line needs a saved Electricity Maps key. The key is read off the main
    /// thread; no key, a 401 and a malformed answer all return nil, so a guessed figure is not
    /// possible here. The manual grid intensity in Settings remains the emissions estimate's
    /// input and is never substituted for this line.
    private static func gridCarbon(preferences: PreferencesStore, zone: ElspotZone) async -> GridCarbonReading? {
        guard let zoneID = ElectricityMapsClient.zoneID(
            market: preferences.marketCountry,
            swedishZone: zone,
            europeanZone: preferences.europeanSpotZone
        ), preferences.hasElectricityMapsKey else { return nil }
        let keychain = preferences.keychain
        return await Task.detached(priority: .utility) {
            guard let key = try? keychain.readElectricityMapsKey(), !key.isEmpty else { return nil }
            return await ElectricityMapsClient().carbonIntensity(zoneID: zoneID, apiKey: key)
        }.value
    }

    /// The paired vehicle with a home charger: Home Assistant can run this car's plan.
    private var showsHome: Bool {
        guard showsHomePlan, onOpenPlanner == nil, let homeCharging, homeCharging.supportsPlans else { return false }
        return homeCharging.shouldShow(for: state)
    }

    @ViewBuilder
    private var cardContent: some View {
        if neededEnergyKwh > 0.5 || onOpenPlanner == nil {
            plannerBody
                .transition(plannerTransition)
        }
    }

    private var showsSolarAdvice: Bool {
        onOpenPlanner == nil && preferences.features.contains(.vehicleWeather)
            && preferences.solarArray != nil && homeCharging?.hasHouseMeterSource == true
    }

    @ViewBuilder
    private var solarAdvice: some View {
        if showsSolarAdvice, let array = preferences.solarArray, let homeCharging {
            SolarSurplusAdviceLine(
                state: state, array: array, forecast: advisorForecast(for: array),
                drawKw: plannerPowerKw, homeCharging: homeCharging
            )
        }
    }

    private func advisorForecast(for array: SolarArray) -> SolarForecastOutcome? {
        guard forecastArray == array, case .forecast(_, let place) = solarOutcome else { return nil }
        let currentPlace = SolarForecastLoader.place(
            vehicleLocation: state.location,
            savedLocations: state.savedChargeLocations,
            chosenID: preferences.solarForecastLocationID
        )
        return currentPlace == place ? solarOutcome : nil
    }

    /// Grid energy needed to reach the charge limit, including losses.
    private var neededEnergyKwh: Double {
        ChargingPlannerSupport.neededEnergyKwh(
            batteryPercentage: state.energy.batteryPercentage,
            targetPercentage: state.energy.targetPercentage,
            usableCapacityKwh: capacityKwh
        )
    }

    private var capacityKwh: Double {
        state.configuredCapacityReference(
            specification: preferences.vehicleSpecificationOverride(for: state.identity.vin)).kwh
    }

    private var learnedPowerKw: Double? {
        speeds.powerKw(battery: state.energy.batteryPercentage, target: state.energy.targetPercentage,
                       configuredKw: preferences.electricityChargerPowerKw)
    }

    private var plannerPowerKw: Double {
        ChargingPlannerSupport.powerKw(
            liveWatts: state.energy.powerWatts,
            isCharging: state.isCharging,
            configuredKw: learnedPowerKw ?? preferences.electricityChargerPowerKw
        )
    }

    private var plannerBody: some View {
        let model = planModel
        return Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "chart.bar", title: L10n.text("Charging Planner"), color: HisingenTheme.semanticWarning)

                if basis != .fixed, let resolved, !points.isEmpty { sourceRow(resolved) }
                if let cap = demandCapKw {
                    Text(L10n.format("Estimated household cap: %@", Format.powerKw(cap)))
                        .hisCaptionLeading()
                }
                if let shortfall = capShortfall {
                    Text(shortfallText(shortfall))
                        .hisType(.label, weight: .semibold)
                        .foregroundStyle(HisingenTheme.ink)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let fee = plan?.peakFee, fee > 0 {
                    Text(L10n.format("Adds about %@ to this month's power-peak fee.",
                                     Format.currency(fee, symbol: resolvedCurrencySymbol)))
                        .hisCaptionLeading()
                } else if peakFee == nil, homeCharging?.gridTariff.capacityPeak(on: Date()) != nil, demandTaskID != nil {
                    Text(L10n.text("The power-peak fee is not counted without meter readings for every hour of the day."))
                        .hisCaptionLeading()
                }

                if let model {
                    Group {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(model.timeRange)
                                .hisType(.display)
                                .foregroundStyle(HisingenTheme.ink)
                                .hisTelemetryValue(model.timeRange, reduceMotion: reduceMotion)
                                .fixedSize(horizontal: false, vertical: true)
                            Text(model.dayLabel)
                                .hisType(.label)
                                .foregroundStyle(HisingenTheme.inkMuted)
                            if onOpenPlanner == nil {
                                Text(model.detailLine)
                                .hisType(.label)
                                .foregroundStyle(HisingenTheme.inkMuted)
                                .hisCaptionLeading()
                                .fixedSize(horizontal: false, vertical: true)
                                    .hisTelemetryValue(model.detailLine, reduceMotion: reduceMotion)
                            }
                        }
                        if onOpenPlanner == nil {
                            if !isFlatRate { priceFigures(model) }
                        Text(model.savingsLine)
                            .hisType(.label, weight: .semibold)
                            .foregroundStyle(model.savings > 0 ? HisingenTheme.ink : HisingenTheme.inkMuted)
                            .hisTelemetryValue(model.savingsLine, reduceMotion: reduceMotion)
                        }
                    }
                    .transition(plannerTransition)
                } else if neededEnergyKwh <= 0.5, let current = ChargingPlanner.currentPrice(prices: priceSeries, at: Date()) {
                    KVRow(L10n.text("Current price"), L10n.format("%@/kWh",
                          Format.currency(current, symbol: resolvedCurrencySymbol, decimals: 3)))
                } else if !hasLoaded && points.isEmpty {
                    HStack(spacing: 6) {
                        Image(systemName: "arrow.triangle.2.circlepath")
                            .foregroundStyle(HisingenTheme.inkMuted)
                        Text(L10n.text("Loading prices…"))
                            .hisType(.label)
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                    .transition(plannerTransition)
                } else {
                    Text(statusMessage)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .transition(plannerTransition)
                }

                if onOpenPlanner == nil {
                    let calendar = basis == .fixed ? Calendar.current : resolved?.calendar ?? ElectricityPriceService.stockholmCalendar
                    if !isFlatRate {
                    PriceCurveView(points: priceSeries, plan: plan, currencySymbol: resolvedCurrencySymbol,
                                   granularity: basis.granularity, caption: basis.chartCaption,
                                   expectedEnd: ElectricityPriceService.requiredCoverageEnd(after: Date(), calendar: calendar),
                                   solar: forecastPoints, calendar: calendar)
                    }
                    solarSection(plan: plan)
                    solarAdvice
                    if let gridCarbon {
                        KVRow(
                            L10n.text("Grid carbon now"),
                            L10n.format("%@ g CO₂/kWh", Format.number(gridCarbon.gramsCO2PerKwh, decimals: 0)),
                            symbol: "leaf",
                            info: gridCarbon.observedAt.map { Format.shortTime(date: $0) }
                        )
                        Text(L10n.format("Source: %@", gridCarbon.source))
                            .hisType(.micro)
                            .foregroundStyle(HisingenTheme.inkMuted)
                        .transition(plannerTransition)
                    }
                }

                if onOpenPlanner == nil {
                    carTimerRow
                    tripRow
                    storageRow
                    if preferences.showsCardSection(.departureTimes) {
                        DepartureSuggestionView(vin: state.identity.vin)
                    }
                    if preferences.showsCardSection(.chargingSpeed) {
                        ChargingSpeedRows(speeds: speeds, configuredKw: preferences.electricityChargerPowerKw,
                                          learnedKw: learnedPowerKw, capacityKwh: capacityKwh)
                    }
                    PlanningToolsView(
                        state: state, capacityKwh: capacityKwh, chargerKw: plannerPowerKw,
                        energyKwh: neededEnergyKwh, plan: plan, prices: priceSeries,
                        solar: scenarioSolar, currency: resolvedCurrencySymbol, zone: basis == .fixed ? nil : zone,
                        onChange: { carTimerChange += 1 })
                    if preferences.marketCountry.offersMarketPricing, preferences.showsCardSection(.backTest) {
                        ChargingBackTestView(
                            vin: state.identity.vin,
                            usableCapacityKwh: state.configuredCapacityReference(
                                specification: preferences.vehicleSpecificationOverride(for: state.identity.vin)).kwh,
                            zone: zone, readyByMinute: preferences.plannerReadyByMinute ?? 7 * 60,
                            chargerPowerKw: preferences.electricityChargerPowerKw)
                    }
                }

                if let onOpenPlanner {
                    NavigationRow(
                        title: L10n.text("Open in Plan"),
                        accessibilityName: "\(L10n.text("Open in Plan")), \(L10n.text("Charging Planner"))",
                        action: onOpenPlanner
                    )
                }
                if onOpenPlanner == nil && !state.energy.schedules.isEmpty {
                    Label(L10n.text("The car has its own charging schedules. The planner does not use them"),
                          systemImage: "calendar.badge.exclamationmark")
                        .hisType(.micro)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }

                if onOpenPlanner == nil && basis != .fixed {
                    Text(attributionLine)
                        .hisType(.micro)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }

                if showsHome, let homeCharging {
                    PanelRule().padding(.vertical, 2)
                    HomePlannerSection(state: state, model: homeCharging)
                }
            }
            // Loading → loaded → status branch swaps key here; the persistent
            // VStack carries the animation because branches cannot animate
            // their own removal.
            .animation(cardChangeAnimation, value: hasLoaded)
            .animation(cardChangeAnimation, value: planModel?.timeRange)
        }
    }

    /// Offered where the car takes a charging timer. A request is sent by the planner within a minute.
    @ViewBuilder
    private var carTimerRow: some View {
        let _ = carTimerChange
        let vin = state.identity.vin
        if state.capabilityProfile.permits(.chargingSchedule), preferences.features.contains(.remoteSchedules),
           let smartPlan, neededEnergyKwh > 0.5 {
            if let saved = preferences.carPlanTimer(for: vin) {
                Text(carTimerText(saved))
                    .hisCaptionLeading()
                if saved.phase == .requested {
                    Button(L10n.text("Cancel")) {
                        var kept = saved
                        preferences.setCarPlanTimer(kept.keepHeld() ? kept : nil, for: vin)
                        carTimerChange += 1
                    }
                    .buttonStyle(.hisSecondary)
                }
            } else if homeCharging?.ownsPlan(for: vin) == true {
                Text(L10n.text("Home Assistant runs the plan for this car, so no window is saved in the car."))
                    .hisCaptionLeading()
            } else if smartPlan.plan.chargingWindows.count > 1 {
                Text(L10n.text("The car holds one charging window, so a split plan cannot be saved in it."))
                    .hisCaptionLeading()
            } else {
                Button(L10n.text("Save window in the car")) { confirmsCarTimer = true }
                    .buttonStyle(.hisSecondary)
                    .confirmationDialog(L10n.text("Replace the car's charging timer with this window?"),
                                        isPresented: $confirmsCarTimer, titleVisibility: .visible) {
                        Button(L10n.text("Save window in the car")) {
                            let current = state.energy.schedules.first { $0.kind == .globalCharging }
                            if var timer = CarPlanTimer.make(windows: smartPlan.plan.chargingWindows, current: current, now: Date()) {
                                timer.pricesThrough = ChargingPlanner.dataHorizonEnd(prices: points)
                                preferences.setCarPlanTimer(timer, for: vin)
                                carTimerChange += 1
                            }
                        }
                        Button(L10n.text("Cancel"), role: .cancel) {}
                    } message: {
                        Text(L10n.text("The car repeats its timer every day. Hisingen puts your previous timer back after the window, when this Mac is awake and you have not changed it."))
                    }
            }
        }
    }

    /// One departure that replaces Ready By once, with a higher limit if the car takes one.
    @ViewBuilder
    private var tripRow: some View {
        let _ = carTimerChange
        let vin = state.identity.vin
        let setsLimit = state.capabilityProfile.permits(.chargeTarget) && preferences.features.contains(.remoteCharging)
        if let override = preferences.chargeLimitOverride(for: vin) {
            Text(overrideText(override))
                .hisCaptionLeading()
            if override.kind != .negativePrice, override.until > Date() {
                Button(L10n.text(override.kind == .trip ? "Cancel trip" : "End winter storage")) {
                    var ended = override
                    ended.until = Date()
                    preferences.setChargeLimitOverride(ended.phase == .requested || ended.phase == .released ? nil : ended, for: vin)
                    carTimerChange += 1
                }
                .buttonStyle(.hisSecondary)
            }
        } else if preferences.showsCardSection(.trip) {
            DisclosureGroup(L10n.text("Plan a trip")) {
                VStack(alignment: .leading, spacing: 6) {
                    DatePicker(L10n.text("Departure"), selection: $tripDeparture, in: Date()...,
                               displayedComponents: [.date, .hourAndMinute])
                    if setsLimit {
                        Picker(L10n.text("Charge to"), selection: $tripTarget) {
                            Text(L10n.text("Usual limit")).tag(0)
                            ForEach([80, 90, 100], id: \.self) { Text(Format.percent(Double($0))).tag($0) }
                        }
                    }
                    Text(L10n.text("Replaces Ready By for this departure. Your usual charge limit returns afterwards."))
                        .hisCaptionLeading()
                    Button(L10n.text("Save trip")) {
                        guard tripDeparture > Date() else { return }
                        preferences.setChargeLimitOverride(
                            ChargeLimitOverride(kind: .trip, until: tripDeparture, target: setsLimit && tripTarget > 0 ? tripTarget : nil),
                            for: vin)
                        carTimerChange += 1
                    }
                    .buttonStyle(.hisSecondary)
                }
                .padding(.top, 4)
            }
            .hisType(.caption)
        }
    }

    /// A lower limit for a car left standing, until the reader ends it.
    @ViewBuilder
    private var storageRow: some View {
        let _ = carTimerChange
        let vin = state.identity.vin
        if state.capabilityProfile.permits(.chargeTarget), preferences.features.contains(.remoteCharging),
           preferences.chargeLimitOverride(for: vin) == nil, preferences.showsCardSection(.winterStorage) {
            DisclosureGroup(L10n.text("Winter storage")) {
                VStack(alignment: .leading, spacing: 6) {
                    Picker(L10n.text("Charge limit"), selection: $storageTarget) {
                        ForEach([50, 60, 70], id: \.self) { Text(Format.percent(Double($0))).tag($0) }
                    }
                    Text(L10n.text("Lowers the limit until you end it, then puts your usual limit back. Your minimum charge is paused."))
                        .hisCaptionLeading()
                    Button(L10n.text("Start winter storage")) {
                        preferences.setChargeLimitOverride(
                            ChargeLimitOverride(kind: .storage, until: .distantFuture, target: storageTarget), for: vin)
                        carTimerChange += 1
                    }
                    .buttonStyle(.hisSecondary)
                }
                .padding(.top, 4)
            }
            .hisType(.caption)
        }
    }

    private func overrideText(_ override: ChargeLimitOverride) -> String {
        if override.phase == .restoring { return L10n.text("Putting your usual charge limit back.") }
        let time = override.until.formatted(date: .abbreviated, time: .shortened)
        let limit = override.target.map { Format.percent(Double($0)) }
        switch override.kind {
        case .storage:
            return L10n.format("Winter storage: charge limit %@. Your minimum charge is paused.", limit ?? "")
        case .negativePrice:
            return L10n.format("Charge limit %@ while the price is below zero, until %@.", limit ?? "", time)
        case .trip:
            guard let limit else { return L10n.format("Trip: ready by %@.", time) }
            return L10n.format("Trip: ready by %@ with a charge limit of %@.", time, limit)
        }
    }

    private func carTimerText(_ timer: CarPlanTimer) -> String {
        let hours = L10n.format("%@ to %@", Format.clockTime(hour: timer.written.startHour, minute: timer.written.startMinute),
                                Format.clockTime(hour: timer.written.endHour, minute: timer.written.endMinute))
        switch timer.phase {
        case .requested: return L10n.format("Waiting to save %@ in the car.", hours)
        case .sent: return L10n.format("Sent %@ to the car. Waiting for it to report the timer.", hours)
        case .saved: return L10n.format("The car holds %@. Your previous timer returns after the window.", hours)
        case .restoring: return L10n.text("Putting your previous charging timer back.")
        }
    }

    /// The two prices the plan is judged by, as figures over labels: what the window costs per
    /// kWh and what charging this minute would cost.
    private func priceFigures(_ model: PlannerModel) -> some View {
        let layout = typeSize.isAccessibilitySize
            ? AnyLayout(VStackLayout(alignment: .leading, spacing: 10))
            : AnyLayout(HStackLayout(alignment: .top, spacing: 28))
        return layout {
            priceFigure(value: model.averagePrice, label: L10n.text("Planned average"), level: model.plannedLevel)
            priceFigure(value: model.currentPrice, label: L10n.text("Now"), level: model.currentLevel)
        }
        .accessibilityElement(children: .combine)
    }

    private func priceFigure(value: Double, label: String, level: TibberPriceLevel?) -> some View {
        PlannerPriceFigure(value: value, label: label, level: level, currencySymbol: resolvedCurrencySymbol)
    }

    /// Which prices the plan below is built from. A fallback names itself in the warning colour, and
    /// the reason Tibber could not be used sits in the row's information button.
    private func sourceRow(_ prices: PlannerPrices) -> some View {
        let fellBack = prices.isFallback
        let value: String
        if prices.origin == .tibber {
            value = "Tibber"
        } else {
            value = fellBack ? L10n.text("Elpriser, Tibber unavailable") : "Elpriser"
        }
        let reason = fellBack
            ? L10n.format("Tibber did not answer, so the planner uses market prices. %@", prices.tibberProblem ?? "")
                .trimmingCharacters(in: .whitespaces)
            : nil
        return KVRow(L10n.text("Prices"), value, valueWarning: fellBack, info: reason)
    }

    /// How the planner prices a slot, read from the electricity setting. There is no choice here:
    /// Settings → Electricity owns the contract, and this card follows it.
    private var basis: PlannerPriceBasis {
        PlannerPriceBasis(mode: preferences.electricityRateMode,
                          contract: preferences.electricityPriceContract)
    }

    /// The prices the plan is built from. A flat rate has no market file behind it, so it gets a
    /// series of its own and the fetched market prices stay out of the decision.
    private var priceSeries: [ElectricityPricePoint] {
        guard basis == .fixed else { return points }
        return ChargingPlanner.fixedSeries(
            dayPricePerKwh: preferences.electricityPricePerKwh,
            nightPricePerKwh: preferences.nightTariffEnabled ? preferences.nightElectricityPricePerKwh : nil,
            nightStartHour: preferences.nightTariffStartHour,
            nightEndHour: preferences.nightTariffEndHour,
            from: Date()
        )
    }

    /// One price around the clock: there is no cheaper hour to show, so a chart would be a flat line.
    private var isFlatRate: Bool { basis == .fixed && !preferences.nightTariffEnabled }

    private var plan: ChargingPlan? { smartPlan?.plan }

    private var smartPlan: SmartChargingPlan? {
        let now = Date()
        return ChargingPlanner.smartPlan(
            prices: priceSeries,
            now: now,
            energyKwh: neededEnergyKwh,
            minimumEnergyKwh: preferences.plannerMinimumEnergyKwh(
                for: state, capacityKwh: state.configuredCapacityReference(
                    specification: preferences.vehicleSpecificationOverride(for: state.identity.vin)).kwh),
            chargerPowerKw: plannerPowerKw,
            rules: preferences.chargingPlanRules(now: now, vin: state.identity.vin)
                .preferringLateFinish(if: preferences.plannerFinishLateWhenCold, weather: state.weather),
            granularity: basis.granularity,
            canSchedule: fitsCap,
            addedFee: peakFee.map { fee in { fee.added(by: $0) } }
        )
    }

    private func fitsCap(_ window: DateInterval) -> Bool {
        guard let cap = demandCapKw else { return true }
        return demandPeaks?.fits(window, chargerKw: plannerPowerKw, capKw: cap) == true
    }

    private var capShortfall: CapShortfall? {
        let now = Date()
        guard demandCapKw != nil, demandPeaks != nil else { return nil }
        return ChargingPlanner.capShortfall(
            now: now, energyKwh: neededEnergyKwh, chargerPowerKw: plannerPowerKw,
            rules: preferences.chargingPlanRules(now: now, vin: state.identity.vin)
                .preferringLateFinish(if: preferences.plannerFinishLateWhenCold, weather: state.weather), canSchedule: fitsCap)
    }

    private func shortfallText(_ shortfall: CapShortfall) -> String {
        let missing = L10n.format("Your household cap leaves %@ short at Ready By.", Format.energyKwh(shortfall.shortfallKwh))
        guard let finish = shortfall.earliestFinish else {
            return missing + " " + L10n.text("No time under the cap fits the whole charge.")
        }
        return missing + " " + L10n.format("Earliest finish under the cap: %@.", Format.dateTimeFormatter.string(from: finish))
    }

    /// "2 h" at hourly prices, "1 h 15 min" at quarter-hourly ones.
    private func durationText(_ hours: Double) -> String {
        let total = Int((hours * 60).rounded())
        if total < 60 { return L10n.format("%d min", total) }
        return L10n.format("%d h %d min", total / 60, total % 60)
    }

    private var statusMessage: String {
        if demandCapKw != nil, !priceSeries.isEmpty {
            return L10n.text("No window fits the cap with available meter data.")
        }
        guard let horizon = ChargingPlanner.dataHorizonEnd(prices: points) else {
            return L10n.text("Prices unavailable right now")
        }
        // Distinguish "tomorrow's file has not landed yet" from "the outlook can never
        // fit this charge" – a 54 h charge on a weak outlet will not fit into even a
        // complete two-day outlook, and blaming the publication time would be a lie.
        let now = Date()
        let step = basis.granularity
        let planSeconds = max(step, ((neededEnergyKwh / plannerPowerKw) / step).rounded(.up) * step)
        let calendar = resolved?.calendar ?? ElectricityPriceService.stockholmCalendar
        let dataComplete = horizon >= ElectricityPriceService.requiredCoverageEnd(after: now, calendar: calendar)
        if dataComplete && horizon.timeIntervalSince(now) < planSeconds {
            let minutes = Int((planSeconds / 60).rounded())
            return minutes % 60 == 0
                ? L10n.format("A %d h charge is longer than the price outlook", minutes / 60)
                : L10n.format("A %@ charge is longer than the price outlook", durationText(planSeconds / 3_600))
        }
        return L10n.format("Tomorrow's prices arrive after %@", Format.clockTime(hour: 14, minute: 15))
    }

    private struct PlannerModel {
        var timeRange: String
        var dayLabel: String
        var detailLine: String
        var averagePrice: Double
        var currentPrice: Double
        var savingsLine: String
        var savings: Double
        /// Tibber's own level for the planned window and for this minute, when Tibber is the source.
        var plannedLevel: TibberPriceLevel?
        var currentLevel: TibberPriceLevel?
    }

    private var planModel: PlannerModel? {
        guard neededEnergyKwh > 0.5,
              let target = state.energy.targetPercentage else { return nil }

        let now = Date()
        guard let smart = smartPlan else { return nil }
        let plan = smart.plan

        let calendar = resolved?.calendar ?? ElectricityPriceService.stockholmCalendar
        let startDay = calendar.startOfDay(for: plan.start)
        let today = calendar.startOfDay(for: now)
        let tomorrow = calendar.date(byAdding: .day, value: 1, to: today)
        let dayLabel: String
        if startDay == today {
            dayLabel = L10n.text("Today")
        } else if startDay == tomorrow {
            dayLabel = L10n.text("Tomorrow")
        } else {
            dayLabel = Format.shortDate(date: plan.start)
        }
        let timeRange = plan.chargingWindows.map {
            "\(Format.shortTime(date: $0.start, timeZone: calendar.timeZone))–\(Format.shortTime(date: $0.end, timeZone: calendar.timeZone))"
        }.joined(separator: ", ")

        let minutes = Int((plan.hours * 60).rounded())
        let level = smart.reason == .minimumCharge ? min(target, preferences.plannerMinimumPercentage) : target
        let detailLine = smart.reason == .capLimited
            ? L10n.format("Charge %@ over %@ under your household cap", Format.energyKwh(plan.energyKwh), durationText(plan.hours))
            : minutes % 60 == 0
            ? L10n.format("Charge %@ over %d h to reach %d%%", Format.energyKwh(plan.energyKwh), minutes / 60, level)
            : L10n.format("Charge %@ over %@ to reach %d%%", Format.energyKwh(plan.energyKwh), durationText(plan.hours), level)

        let savingsLine: String
        switch smart.reason {
        case .minimumCharge: savingsLine = L10n.text("Charges to your minimum first, then waits for a cheap window")
        case .readyBy: savingsLine = L10n.text("Timed for your ready-by time, because no cheaper window finishes before it")
        case .capLimited: savingsLine = L10n.text("Charges as much as your household cap allows before Ready By")
        case .coldMorning:
            savingsLine = L10n.format("Finishes near departure because the forecast is below freezing, for %@ more",
                                      Format.currency(smart.extraCost, symbol: resolvedCurrencySymbol))
        case .cheapest:
            savingsLine = plan.savings > 0.5
                ? L10n.format("Saves %@", Format.currency(plan.savings, symbol: resolvedCurrencySymbol))
                : (isFlatRate ? L10n.text("The price is the same all day, so charging can start now.") : L10n.text("Charging now is cheapest"))
        }

        return PlannerModel(
            timeRange: timeRange,
            dayLabel: dayLabel,
            detailLine: detailLine,
            averagePrice: plan.averagePrice,
            currentPrice: plan.currentPrice,
            savingsLine: savingsLine,
            savings: plan.savings,
            plannedLevel: resolved?.level(from: plan.start, to: plan.end),
            currentLevel: resolved?.level(at: now)
        )
    }
}

/// One price the plan is judged by: the figure over its label. With Tibber as the source the label
/// carries Tibber's own level for that price.
struct PlannerPriceFigure: View {
    let value: Double
    let label: String
    var level: TibberPriceLevel?
    var currencySymbol: String = "kr"

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let text = Format.number(value, decimals: 2)
        let caption = level.map { L10n.format("%@ · %@", label, $0.title.lowercased()) } ?? label
        return VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                Text(text)
                    .hisType(size: 22, relativeTo: .title)
                    .foregroundStyle(HisingenTheme.ink)
                    .hisTelemetryValue(text, reduceMotion: reduceMotion)
                Text(L10n.format("%@/kWh", currencySymbol))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            Text(caption)
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
        }
    }
}
