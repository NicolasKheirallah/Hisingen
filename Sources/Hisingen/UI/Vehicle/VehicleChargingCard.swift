import Combine
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct VehicleChargingCard: View {
    let state: VehicleState
    let history: HistoryWorkspace
    var repeatsDisconnectedStatus = true
    var onOpenSession: ((String) -> Void)? = nil
    var onOpenBattery: (() -> Void)? = nil

    @Environment(\.preferencesStore) private var preferences
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// The optional home charger. `nil` outside the app shell and for installs that never set it up.
    /// Its readings feed the bottleneck explanation, and its history revision refreshes sessions.
    @Environment(\.homeCharging) private var homeCharging
    @State private var homeHistoryRevision = 0
    @State private var persistentSessions: [ChargingSession] = []
    /// Volvo supplies no since-charge energy figure of its own; this holds the locally
    /// derived estimate for the row that would otherwise stay Polestar-only.
    @State private var estimatedEnergyUsedSinceChargeWh: Double?
    /// Price per kWh in effect right now, settled the way the user's contract bills it and
    /// including the markup. Only loaded in automatic rate mode; nil until the first fetch lands
    /// or when none exists.
    @State private var currentMarketRate: Double?

    private var features: FeatureSelection { preferences.features }
    private var chargeReadout: VehicleChargingReadout { VehicleChargingReadout(state: state) }
    private var hasLastKnownChargingReadings: Bool { chargeReadout.isLastKnown }
    private var loadIdentifier: String {
        "\(state.identity.vin)|\(state.freshness.fetchedAt.timeIntervalSinceReferenceDate)|\(homeHistoryRevision)"
    }
    private var eligible: Bool {
        (state.powertrain.hasElectricRange || state.isCharging || state.energy.connection != .disconnected)
            && (features.contains(.chargingDetails) || features.contains(.batteryDiagnostics))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if eligible && state.powertrain.hasElectricRange && hasContent {
                if isIdle {
                    idleCard
                } else {
                    card
                }
            } else if eligible && state.powertrain.hasElectricRange {
                // The card was simply not built when it had nothing to show, so a charging section
                // that failed to load was indistinguishable from a vehicle that has no charging
                // section at all. The Doors and Location cards explain themselves in this position.
                Card {
                    VStack(alignment: .leading, spacing: 8) {
                        CardHeader(symbol: "bolt", title: L10n.text("Charging"), color: HisingenTheme.semanticGood, isSemantic: true)
                        HisingenEmptyState(
                            symbol: "questionmark.circle",
                            title: L10n.text("Temporarily unavailable"),
                            message: L10n.text("No charging telemetry has been reported for this vehicle yet.")
                        )
                    }
                }
            }
        }
        .onReceive(homeCharging?.$historyRevision.eraseToAnyPublisher() ?? Empty<Int, Never>().eraseToAnyPublisher()) {
            homeHistoryRevision = $0
        }
        .task(id: loadIdentifier) {
            await loadPersistentSessions()
            await loadEnergyUsedEstimate()
        }
        .task(id: "\(preferences.electricityRateMode.rawValue)|\(preferences.electricityPriceZone.rawValue)|\(preferences.electricityPriceContract.rawValue)|\(loadIdentifier)") {
            await loadCurrentSpotPrice()
        }
    }

    private func loadCurrentSpotPrice() async {
        guard eligible, preferences.electricityRateMode == .automatic else { currentMarketRate = nil; return }
        let prices = await PlannerPriceProvider.shared.resolve(zone: preferences.electricityPriceZone)
        currentMarketRate = prices.currentRate(policy: preferences.electricityRatePolicy, at: Date())
    }

    /// The per-kWh price the charge-to-target estimate uses: the connected provider's price, or the
    /// live market price plus the user's markup, in automatic mode; the typed-in rate otherwise or
    /// while no price is known.
    private var estimateRatePerKwh: Double {
        guard preferences.electricityRatePolicy.isAutomatic, let rate = currentMarketRate else {
            return preferences.electricityPricePerKwh
        }
        return rate
    }

    private var headline: String? {
        guard features.contains(.chargingDetails) else { return nil }
        if state.isCharging {
            var parts = [state.energy.chargingState.displayName]
            if let draw = state.liveChargingDraw() {
                parts.append(draw)
            } else if let watts = state.energy.powerWatts, watts > 0 {
                parts.append(Format.kilowatts(watts: watts))
            }
            if state.energy.type != .unknown, state.energy.type != .none { parts.append(state.energy.type.displayName) }
            return parts.joined(separator: " · ")
        }
        switch state.energy.connection {
        case .connected:
            return state.isComplete ? L10n.text("Charging complete") : L10n.text("Connected · Not charging")
        case .fault: return L10n.text("Charger fault")
        case .disconnected: return L10n.text("Cable disconnected")
        case .unknown: return nil
        }
    }

    private var readyLine: String? {
        let readout = chargeReadout
        guard let completion = readout.completionTime, let minutes = readout.minutesRemaining else { return nil }
        // Marked as an estimate in the line itself. It sits one weight step below the measured
        // headline and the card already calls this a "Vehicle Dynamic Calculation" in its
        // detail rows, but at a glance it read as a reading.
        return state.chargingEstimateDestination + " · " + L10n.format("Est. ready %@ · about %@", completion, Format.shortDuration(minutes: minutes))
    }

    private var secondaryLine: String? {
        guard !hasLastKnownChargingReadings, state.isCharging else { return nil }
        var parts: [String] = []
        if let rate = state.formattedChargingRate(unit: preferences.distanceUnit) { parts.append(rate) }
        if let battery = state.energy.batteryPercentage, let target = state.energy.targetPercentage, battery < Double(target) {
            let capacity = preferences.vehicleSpecificationOverride(for: state.identity.vin)?.usableBatteryCapacityKwh ?? state.factoryUsableBatteryCapacityKwh
            let cost = ((Double(target) - battery) / 100) * capacity * estimateRatePerKwh
            if cost > 0 {
                // Whole units: the inputs are an assumed usable capacity and a static price, so
                // hundredths implied precision the calculation does not have. The basis is
                // stated because every detail row below this line names its own.
                let isMarketRate = preferences.electricityRatePolicy.isAutomatic && currentMarketRate != nil
                parts.append(L10n.format(isMarketRate ? "≈%@ to target at the current %@/kWh" : "≈%@ to target at your %@/kWh setting",
                                          Format.currency(cost.rounded(), symbol: preferences.currencySymbol),
                                          String(format: "%.2f", locale: L10n.displayLocale, estimateRatePerKwh)))
            }
        }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }

    private var details: [(id: String, row: KVRow)] {
        taggedDetails.enumerated().sorted { lhs, rhs in
            let left = preferences.chargingStatOrder.firstIndex(of: lhs.element.id) ?? .max
            let right = preferences.chargingStatOrder.firstIndex(of: rhs.element.id) ?? .max
            return left == right ? lhs.offset < rhs.offset : left < right
        }.map(\.element)
    }

    private func detailRow(_ index: Int) -> some View {
        let detail = details[index]
        return VStack(alignment: .leading, spacing: 0) {
            detail.row
            if let note = trailingNote(forDetail: detail.id) {
                Text(note)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                    .padding(.top, 2)
            }
        }
    }

    /// The "Last changed" note shared by every surface that shows a charge target or current
    /// limit: a setting the car itself has not touched for over 30 days says so, with the date.
    /// One threshold and one wording everywhere, so the same number cannot read as fresh on
    /// one surface and dated on another.
    static func staleSettingNote(reportedAt: Date?, now: Date = Date()) -> String? {
        guard let reportedAt, reportedAt < now.addingTimeInterval(-30 * 86_400) else { return nil }
        return L10n.format("Last changed %@", Format.dateFormatter.string(from: reportedAt))
    }

    /// The trailing note under one charging detail row. The charge target carries the car's
    /// own mode (Daily, Long trip or Custom) beside its value, and both settings carry the
    /// "Last changed" note once the car has not touched them for a month.
    private func trailingNote(forDetail id: String) -> String? {
        switch id {
        case "target":
            let parts = [state.energy.chargeTargetSettingMode?.displayName,
                         Self.staleSettingNote(reportedAt: state.energy.targetPercentageReportedAt)]
            let joined = parts.compactMap { $0 }.joined(separator: " · ")
            return joined.isEmpty ? nil : joined
        case "limit":
            return Self.staleSettingNote(reportedAt: state.energy.currentLimitReportedAt)
        default:
            return nil
        }
    }

    /// False only when the car itself has said it cannot report the field. Volvo's
    /// energy-capability flags are a per-VIN backend answer, so they outrank a merged
    /// last-known value: a field the car does not report must not resurface as a stale
    /// number. `nil` (no probe yet, other brands) leaves the row exactly as it was.
    private func reports(_ capability: VehicleCapability) -> Bool {
        state.probedCapabilities?.support(for: capability) != .unavailable
    }

    private var taggedDetails: [(id: String, row: KVRow)] {
        var rows: [(id: String, row: KVRow)] = []
        if features.contains(.chargingDetails) {
            if state.energy.connection != .unknown, reports(.chargerConnectionStatus) { rows.append(("connection", KVRow(L10n.text("Charger Connection"), state.energy.connection.displayName, symbol: "powerplug", valueWarning: state.energy.connection == .fault))) }
            if state.energy.type != .unknown, state.energy.type != .none, reports(.chargingType) { rows.append(("type", KVRow(L10n.text("Charging Type"), state.energy.type.displayName, symbol: "bolt.circle"))) }
            if let amps = state.energy.currentAmps, amps > 0 { rows.append(("draw", KVRow(L10n.text("Current Draw"), "\(amps) A", symbol: "waveform.path.ecg", info: L10n.text("Live Telematics. Active AC or DC current drawn from the EVSE charger.")))) }
            if let amps = state.energy.currentLimitAmps, amps > 0, reports(.chargingCurrentLimit) {
                var value = "\(amps) A"
                if let suffix = Self.chargingSourceSuffix(state.energy.diagnostics?.limitSource) { value += " (\(suffix))" }
                rows.append(("limit", KVRow(L10n.text("Current Limit"), value, symbol: "gauge.with.dots.needle.bottom.100percent", info: L10n.text("User Setting. Max AC charging current limit configured in vehicle charging settings."))))
            }
            if let volts = state.energy.voltageVolts, volts > 0 { rows.append(("voltage", KVRow(L10n.text("Voltage"), "\(volts) V", symbol: "bolt", info: L10n.text("Live Telematics. Active AC input voltage or DC bus voltage measured by onboard charger.")))) }
            if let target = state.energy.targetPercentage, reports(.chargeTarget) {
                var value = "\(target)%"
                if let suffix = Self.chargingSourceSuffix(state.energy.diagnostics?.targetSource) { value += " (\(suffix))" }
                rows.append(("target", KVRow(L10n.text("Target Limit"), value, symbol: "target", info: L10n.text("User Setting. Selected high-voltage battery charge limit target."))))
            }
            if let outcome = state.energy.scheduleOutcome {
                rows.append(("scheduleVerdict", KVRow(
                    L10n.text("Charge Plan"),
                    outcome.displayName,
                    symbol: "calendar.badge.clock",
                    valueWarning: outcome.isWarning
                )))
            }
            // The energy-snapshot slot for the same estimate the diagnostics block renders as
            // "Time to Target". Shown only when that diagnostics row is not already present, so
            // one figure never appears twice in one card.
            let timeToTargetShownInDiagnostics = features.contains(.batteryDiagnostics)
                && state.energy.diagnostics?.timeToTargetMinutes != nil
            if let minutes = state.energy.estimatedTimeToTargetMinutes, !timeToTargetShownInDiagnostics, reports(.estimatedChargingTimeToTarget) {
                rows.append(("timeToTargetEstimate", KVRow(L10n.text("Time to Target"), Format.shortDuration(minutes: minutes), symbol: "timer", info: L10n.text("Vehicle Dynamic Calculation. Estimated time remaining until the high-voltage battery reaches the configured charge target."))))
            }
            if let minutes = state.energy.diagnostics?.timeToTargetDistanceMinutes {
                rows.append(("timeToTargetDistance", KVRow(L10n.text("Time to Target Distance"), Format.shortDuration(minutes: minutes), symbol: "flag.checkered", info: L10n.text("Vehicle Estimate. Time needed to charge enough to reach the distance goal configured in the car."))))
            }
            if let minutes = state.energy.estimatedTimeToFullMinutes, minutes > 0 {
                rows.append(("timeToFull", KVRow(L10n.text("Time to Full"), Format.shortDuration(minutes: minutes), symbol: "battery.100.bolt", info: L10n.text("Vehicle Estimate. Time until the high-voltage battery reaches a full charge."))))
            }
        }
        if features.contains(.batteryDiagnostics), let diagnostics = state.energy.diagnostics {
            if diagnostics.chargerPowerState != .unknown, reports(.chargerPowerStatus) { rows.append(("powerModule", KVRow(L10n.text("Power Module"), diagnostics.chargerPowerState.displayName, symbol: "batteryblock", valueWarning: diagnostics.chargerPowerState == .fault))) }
            if let minutes = diagnostics.timeToTargetMinutes, reports(.estimatedChargingTimeToTarget) { rows.append(("timeToTarget", KVRow(L10n.text("Time to Target"), Format.shortDuration(minutes: minutes), symbol: "timer", info: L10n.text("Vehicle Dynamic Calculation. Estimated time remaining until the high-voltage battery reaches the configured charge target.")))) }
            if let minutes = diagnostics.timeToMinimumSOCMinutes { rows.append(("timeToMinSoc", KVRow(L10n.text("Time to Min SOC"), Format.shortDuration(minutes: minutes), symbol: "battery.50percent", info: L10n.text("Vehicle Dynamic Calculation. Estimated time to reach minimum operating state of charge.")))) }
            if let value = diagnostics.averageConsumption { rows.append(("avgConsumption", KVRow(L10n.text("Avg Consumption"), Format.energyConsumption(kwhPer100Km: value, unit: preferences.energyConsumptionUnit), symbol: "chart.line.uptrend.xyaxis", info: L10n.text("Vehicle Calculation. Lifetime or long-term average energy consumption from trip computer.")))) }
            if let value = diagnostics.averageConsumptionSinceCharge { rows.append(("avgSinceCharge", KVRow(L10n.text("Avg Since Last Charge"), Format.energyConsumption(kwhPer100Km: value, unit: preferences.energyConsumptionUnit), symbol: "chart.line.uptrend.xyaxis", info: L10n.text("Vehicle Calculation. Average electric consumption recorded since the vehicle was last unplugged.")))) }
            if let value = diagnostics.averageConsumptionAutomatic { rows.append(("avgAutoTrip", KVRow(L10n.text("Avg (Automatic Trip)"), Format.energyConsumption(kwhPer100Km: value, unit: preferences.energyConsumptionUnit), symbol: "chart.line.uptrend.xyaxis", info: L10n.text("Vehicle Calculation. Average electric consumption over the automatic trip-meter period.")))) }
            if let wattHours = diagnostics.energyUsedSinceChargeWh { rows.append(("energySinceCharge", KVRow(L10n.text("Energy Since Charge"), Format.energyKwh(wattHours / 1_000), symbol: "leaf", info: L10n.text("Vehicle Calculation. Total high-voltage energy consumed by powertrain and HVAC since the last charge.")))) }
            else if let wattHours = estimatedEnergyUsedSinceChargeWh {
                rows.append(("energySinceCharge", KVRow(L10n.text("Energy Since Charge"),
                    Format.energyKwh(wattHours / 1_000) + " · " + L10n.text("estimated"),
                    symbol: "leaf",
                    info: L10n.text("Estimate. The car's own since-charge consumption figure over the distance driven since its last completed charging session, from Hisingen's local records."))))
            }
            if let powerLimit = diagnostics.powerLimitKw, powerLimit > 0 {
                rows.append(("powerLimit", KVRow(L10n.text("Power Limit"), String(format: "%.0f kW", locale: L10n.displayLocale, powerLimit), symbol: "gauge.with.needle", info: L10n.text("Instantaneous drivetrain output power ceiling."))))
            }
            if let available = diagnostics.energyAvailableKwh, available > 0 {
                rows.append(("energyAvailable", KVRow(L10n.text("Discharge Energy"), Format.energyKwh(available), symbol: "battery.100", info: L10n.text("Energy the high-voltage battery can discharge to external loads right now."))))
            }
            if let increase = diagnostics.energyAvailableIncreaseKwh, increase > 0 {
                rows.append(("energyAvailableIncrease", KVRow(L10n.text("After Conditioning"), L10n.format("+%@", Format.energyKwh(increase)), symbol: "battery.100", info: L10n.text("Additional discharge energy expected once battery conditioning completes."))))
            }
            if let preconditioning = preconditioningRow(diagnostics) { rows.append(("preconditioning", preconditioning)) }
            if diagnostics.isBidirectionalChargingEnabled == true {
                rows.append(("bidirectional", KVRow(L10n.text("Bidirectional Charging"), L10n.text("Enabled"), symbol: "arrow.left.arrow.right", info: L10n.text("User Setting. When enabled the vehicle can discharge its battery to power a home or the grid (V2H/V2G)."))))
            }
            if diagnostics.isOptimizedChargingEnabled == true {
                let modeText: String = {
                    if diagnostics.availableOptimizedCharging == "PRICED_OPTIMIZED_CHARGING" {
                        return L10n.text("Spot-Price Optimised")
                    } else if diagnostics.availableOptimizedCharging == "INTELLIGENT_TIMER" {
                        return L10n.text("Intelligent timer")
                    }
                    return L10n.text("Active")
                }()
                rows.append(("smartCharging", KVRow(L10n.text("Smart charging"), modeText, symbol: "bolt.badge.clock", info: L10n.text("Vehicle Dynamic Charging. Ingests grid electricity spot prices or charging schedules to optimize charging hours."))))
            }
            if let breakdown = diagnostics.energyBreakdown, breakdown.hasData {
                if let drive = breakdown.driving {
                    rows.append(("energyDrive", KVRow(L10n.text("Traction Energy"), formatBreakdown(drive), symbol: "car", info: L10n.text("Energy consumed directly by electric drivetrain motors."))))
                }
                if let climate = breakdown.climate {
                    rows.append(("energyClimate", KVRow(L10n.text("Climate Energy"), formatBreakdown(climate), symbol: "fan", info: L10n.text("Energy consumed by cabin heating and air conditioning."))))
                }
                if let battery = breakdown.battery {
                    rows.append(("energyBattery", KVRow(L10n.text("Battery Thermal"), formatBreakdown(battery), symbol: "flame", info: L10n.text("Energy consumed by high-voltage battery thermal conditioning and warming."))))
                }
                if let other = breakdown.other {
                    rows.append(("energyOther", KVRow(L10n.text("Electronics & Aux"), formatBreakdown(other), symbol: "cpu", info: L10n.text("Energy consumed by 12 V computers, lighting, and auxiliary electronics."))))
                }
            }
        }
        if onOpenBattery != nil {
            let batteryOnly: Set<String> = [
                "avgConsumption", "avgSinceCharge", "avgAutoTrip", "energySinceCharge",
                "powerLimit", "energyDrive", "energyClimate", "energyBattery", "energyOther"
            ]
            return rows.filter { !batteryOnly.contains($0.id) }
        }
        return rows
    }

    /// DC fast-charge battery conditioning tracker. The provider passes the raw status token
    /// through (`MANUAL_PRECONDITIONING_STATUS_ON`, `_PRECONDITIONING_FINISHED`), so only the
    /// final token is matched — "preconditioning" itself contains "ON", and a whole-string
    /// substring test would read every state as active.
    private func preconditioningRow(_ diagnostics: BatteryDiagnostics) -> KVRow? {
        guard let rawStatus = diagnostics.batteryPreconditioningStatus?
            .uppercased() else { return nil }
        let token = rawStatus.split(separator: "_").last.map(String.init) ?? rawStatus
        let finishedTokens: Set<String> = ["FINISHED", "FINISH", "COMPLETE", "COMPLETED", "DONE"]
        let activeTokens: Set<String> = ["ON", "ACTIVE", "STARTED", "RUNNING", "PROGRESS"]
        if finishedTokens.contains(token) {
            return KVRow(L10n.text("Battery Conditioning"), L10n.text("Finished"), symbol: "heat.waves",
                         info: L10n.text("High-voltage battery warming ahead of DC fast charging."))
        }
        guard activeTokens.contains(token) else {
            guard let reason = diagnostics.batteryPreconditioningUnavailableReason?
                .trimmingCharacters(in: .whitespacesAndNewlines), !reason.isEmpty else { return nil }
            return KVRow(L10n.text("Battery Conditioning"), L10n.text("Unavailable"), symbol: "heat.waves",
                         info: reason.replacingOccurrences(of: "_", with: " "))
        }
        var value = L10n.text("Active")
        // Countdown only while the reported end is still ahead; a stale timestamp renders as a
        // bare "Active" rather than a negative or zero remainder.
        if let endsAt = diagnostics.batteryPreconditioningEndsAt, endsAt > Date() {
            let minutes = max(1, Int((endsAt.timeIntervalSinceNow / 60).rounded()))
            value += " · " + Format.shortDuration(minutes: minutes)
        }
        var info = L10n.text("High-voltage battery warming ahead of DC fast charging.")
        if let started = diagnostics.batteryPreconditioningStartedAt {
            info += " " + L10n.text("Started") + " " + Format.dateTimeFormatter.string(from: started)
        }
        return KVRow(L10n.text("Battery Conditioning"), value, symbol: "heat.waves", valueWarning: true, info: info)
    }

    /// Charging-setting source tokens to a reader label, from the verified vocabulary
    /// (RCS cloud service, APP client). An unknown token renders raw rather than guessed;
    /// nil means the provider said nothing.
    static func chargingSourceSuffix(_ source: String?) -> String? {
        guard let source, !source.isEmpty else { return nil }
        switch ChargeSettingSource(wireToken: source) {
        case .remote: return L10n.text("Set remotely")
        case .app: return L10n.text("Set from app")
        case nil: return source.uppercased()
        }
    }

    private func formatBreakdown(_ item: EnergyBreakdownItem) -> String {
        var parts: [String] = []
        if let wh = item.wattHours {
            parts.append(Format.energyKwh(wh / 1_000.0))
        }
        if let pct = item.percentage {
            parts.append(String(format: "%.0f%%", locale: L10n.displayLocale, pct))
        }
        guard !parts.isEmpty else { return "-" }
        return parts.count > 1 ? "\(parts[0]) (\(parts[1]))" : parts[0]
    }

    private var activeSamples: [ChargingSample] {
        if !state.energy.samples.isEmpty { return state.energy.samples }
        if state.isCharging, let percentage = state.energy.batteryPercentage {
            // The single point a charge starts with is stamped with the *vehicle's* report time,
            // not Hisingen's fetch time, and marked as the estimate it is: the chart drew it like an
            // observed sample, so a reading the car took twenty minutes ago appeared to have been
            // measured when the app last polled.
            let reportedAt = state.freshness.vehicleReportedAt ?? state.freshness.fetchedAt
            return [ChargingSample(timestamp: reportedAt, batteryPercentage: percentage,
                                   powerWatts: state.energy.powerWatts, isSynthesised: true)]
        }
        return []
    }

    private var hasContent: Bool { headline != nil || !details.isEmpty || !activeSamples.isEmpty || !persistentSessions.isEmpty || state.energy.chargeNowActive == true }

    /// Nothing is happening: the cable is out, nothing is complete or pending, and no samples
    /// are live. A disconnected cable is one line of state, not a titled section — the idle
    /// presentation keeps the charge history reachable and collapses the rest.
    private var isIdle: Bool {
        !state.isCharging
            && !state.isComplete
            && state.energy.chargeNowActive != true
            && activeSamples.isEmpty
    }

    private var idleCard: some View {
        let showsSummary = repeatsDisconnectedStatus || state.energy.connection != .disconnected
            || state.energy.chargingState != .idle
        return Group {
            if showsSummary || !persistentSessions.isEmpty || (onOpenBattery != nil && state.energy.diagnostics != nil) {
                Card {
                    VStack(alignment: .leading, spacing: 8) {
                        if hasLastKnownChargingReadings && showsSummary { lastKnownLabel }
                        if showsSummary {
                            Label(headline ?? L10n.text("Unavailable"), systemImage: "bolt.slash")
                                .hisType(.subhead)
                                .foregroundStyle(HisingenTheme.inkMuted)
                                .accessibilityElement(children: .combine)
                        }
                        if features.contains(.chargingDetails), state.energy.connection == .connected {
                            ChargingBottleneckView(state: state, homeCharging: homeCharging)
                        }
                        if !persistentSessions.isEmpty { historySection }
                        batteryDetailsLink
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
    }

    @ViewBuilder
    private var batteryDetailsLink: some View {
        if let onOpenBattery, features.contains(.batteryDiagnostics), state.energy.diagnostics != nil {
            NavigationRow(title: L10n.text("Battery Diagnostics"), action: onOpenBattery)
        }
    }

    private var lastKnownLabel: some View {
        Text(L10n.text("Last known readings")).hisType(.label, weight: .semibold)
            .foregroundStyle(HisingenTheme.semanticWarning)
    }

    private var card: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 6) {
                    CardHeader(symbol: "bolt", title: L10n.text("Charging"), color: HisingenTheme.semanticGood, isSemantic: true,
                               isPulsing: state.isCharging && !hasLastKnownChargingReadings)
                    if state.isComplete { Image(systemName: "checkmark.circle.fill").hisType(.heading, weight: .semibold).foregroundStyle(HisingenTheme.semanticGood).transition(.scale(scale: 0.86).combined(with: .opacity)).accessibilityLabel(L10n.text("Complete")) }
                    if state.energy.chargeNowActive == true {
                        Spacer()
                    }
                    if state.energy.chargeNowActive == true {
                        Pill(text: L10n.text("Charge Now"), color: HisingenTheme.semanticGood, symbol: "bolt")
                            .transition(reduceMotion ? .opacity : .opacity.combined(with: .scale(scale: 0.95)))
                    }
                }
                // Keyed to the flag so the pill's insertion slides instead of snapping in from
                // the outer card animation, which only fires when a text line changes.
                .animation(reduceMotion ? nil : Motion.cardChange, value: state.energy.chargeNowActive)
                // Tabular figures on all three stacked lines. Every one of them carries a number
                // that changes as the car charges, and a proportional face re-lays-out the string
                // on every digit that changes width, so the whole card reflowed across its full
                // width on each refresh. The app had five explicit tabular sites against 24 inline
                // live-value labels with none.
                // No `.id(...)` on the formatted string. It destroyed and rebuilt each line on
                // every refresh, so the countdown flickered instead of morphing and could not be
                // interrupted mid-update. `hisTelemetryValue` rolls the digits in place.
                if hasLastKnownChargingReadings { lastKnownLabel }
                if let headline { Text(headline).hisType(.title, weight: .semibold).monospacedDigit().foregroundStyle(state.isCharging && !hasLastKnownChargingReadings ? HisingenTheme.semanticGood : HisingenTheme.ink).hisTelemetryValue(headline, reduceMotion: reduceMotion) }
                if let readyLine { Text(readyLine).hisType(.body, weight: .medium).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted).hisTelemetryValue(readyLine, reduceMotion: reduceMotion) }
                if let secondaryLine { Text(secondaryLine).hisType(.label).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted).hisTelemetryValue(secondaryLine, reduceMotion: reduceMotion) }
                if features.contains(.chargingDetails) {
                    ChargingBottleneckView(state: state, homeCharging: homeCharging)
                }
                if !activeSamples.isEmpty { ChargingCurveView(samples: activeSamples, targetPercentage: state.energy.targetPercentage, readyDate: hasLastKnownChargingReadings ? nil : state.estimatedChargingCompletion, isLive: state.isCharging && !hasLastKnownChargingReadings, currentPowerWatts: hasLastKnownChargingReadings ? nil : state.energy.powerWatts).transition(.opacity) }
                if !details.isEmpty {
                    Text(state.chargingExplanation).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted).fixedSize(horizontal: false, vertical: true)
                    DisclosureGroup(L10n.text("Charging Details")) { VStack(spacing: 6) { ForEach(details.indices, id: \.self) { detailRow($0) } }.padding(.top, 6) }.disclosureGroupStyle(WholeRowDisclosureStyle()).hisType(.body, weight: .medium)
                }
                if !persistentSessions.isEmpty { historySection }
                batteryDetailsLink
            }
            .animation(reduceMotion ? nil : Motion.cardChange, value: "\(headline ?? "")|\(readyLine ?? "")|\(secondaryLine ?? "")|\(activeSamples.count)|\(state.isComplete)")
        }
    }

    @ViewBuilder
    private var historySection: some View {
        if let onOpenSession, let latest = persistentSessions.max(by: { $0.endDate < $1.endDate }) {
            NavigationRow(
                title: L10n.text("Latest Charging Session"),
                detail: Format.dateTimeFormatter.string(from: latest.startDate)
            ) {
                onOpenSession(latest.id.uuidString)
            }
        } else {
            localHistoryDisclosure
        }
    }

    private var localHistoryDisclosure: some View {
        DisclosureGroup {
            VStack(spacing: 8) {
                ForEach(persistentSessions.reversed(), id: \.id) { ChargingSessionRow(session: $0) }
                Divider().opacity(HisingenTheme.dividerOpacity)
                HStack {
                    Spacer()
                    Menu {
                        Button(L10n.text("Export as CSV...")) { ChargingHistoryExport.saveCSV(sessions: persistentSessions, vin: state.identity.vin, tariffPricePerKwh: preferences.electricityPricePerKwh, currencySymbol: preferences.currencySymbol, ratePolicy: preferences.electricityRatePolicy) }
                        Button(L10n.text("Export as JSON...")) { ChargingHistoryExport.saveJSON(sessions: persistentSessions, vin: state.identity.vin) }
                    } label: { HStack(spacing: 4) { Image(systemName: "square.and.arrow.up"); Text(L10n.text("Export")) }.hisType(.caption, weight: .medium) }
                    .menuStyle(.borderlessButton).controlSize(.mini)
                }
            }.padding(.top, 6)
        } label: {
            HStack { Text(L10n.text("Charging History")); Spacer(); Text(L10n.format("%d sessions", persistentSessions.count)).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted) }
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle()).hisType(.body, weight: .medium)
    }

    private func loadPersistentSessions() async {
        guard eligible else { persistentSessions = []; return }
        let sessions = await history.persistentChargingSessions(vin: state.identity.vin, state: state)
        guard !Task.isCancelled else { return }
        persistentSessions = sessions
    }

    /// Estimates since-charge energy for Volvos, whose API supplies the since-charge
    /// consumption figure but no energy total. Needs the ledger's latest completed
    /// session and an odometer sample near its end; anything missing keeps the row
    /// silent rather than guessing.
    private func loadEnergyUsedEstimate() async {
        guard VehicleBrand.isVolvoVIN(state.identity.vin),
              let diagnostics = state.energy.diagnostics,
              diagnostics.energyUsedSinceChargeWh == nil,
              let odometerNow = state.maintenance.odometerKm.map(Double.init)
        else { estimatedEnergyUsedSinceChargeWh = nil; return }
        let sessions = await history.persistentChargingSessions(vin: state.identity.vin, state: state)
        guard let lastEnd = sessions.first?.endDate else {
            estimatedEnergyUsedSinceChargeWh = nil
            return
        }
        let telemetry = await history.recentTelemetry(for: state.identity.vin)
        estimatedEnergyUsedSinceChargeWh = VolvoChargeEnergyEstimator.energyUsedSinceChargeWh(
            consumptionSinceChargeKwhPer100Km: diagnostics.averageConsumptionSinceCharge,
            odometerKmNow: odometerNow,
            odometerKmAtLastChargeEnd: VolvoChargeEnergyEstimator.odometerKm(
                in: telemetry, nearest: lastEnd
            )
        )
    }
}
