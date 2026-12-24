import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – charging cards: the selected-session curve, the sessions list,
// charging-by-month, the per-location breakdown, and the aggregate trends card.

enum ChargingSessionFilter: Hashable, Sendable {
    case place(String)
    case month(Date)
    case timeOfDay(HistoryInsights.TimeOfDay)
    case peakPower

    var title: String {
        switch self {
        case .place(let name): return name
        case .month(let month): return month.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale))
        case .timeOfDay(let bucket): return L10n.text(bucket.rawValue)
        case .peakPower: return L10n.text("Peak Power")
        }
    }

    func contains(_ session: HistoricalChargingSession, groupedLocation: String) -> Bool {
        switch self {
        case .place(let place):
            return groupedLocation == place
        case .month(let month):
            return Calendar.current.isDate(session.startedAt, equalTo: month, toGranularity: .month)
        case .timeOfDay(let bucket):
            return HistoryInsights.timeOfDay(for: session.startedAt) == bucket
        case .peakPower:
            return session.peakPowerKw > 0
        }
    }
}

extension HistoryDashboardView {
    // MARK: - Charging curve

    @ViewBuilder
    var sessionDetail: some View {
        if let selectedSession {
            if !selectedSessionCurve.isEmpty, loadedSessionCurveID == selectedSession.id {
                chargingCurveCard
            } else {
                HistoryCardSurface {
                    VStack(alignment: .leading, spacing: 8) {
                        HStack {
                            HistorySectionHeading(symbol: "chart.dots.scatter", title: L10n.text("Charging Curve"),
                                       color: HisingenTheme.semanticGood)
                            Spacer()
                            sessionStepButtons
                            editSessionButton
                            closeSessionButton
                        }
                        Text(Format.dateTimeFormatter.string(from: selectedSession.startedAt))
                            .hisType(.caption, weight: .semibold)
                        if loadedSessionCurveID == selectedSession.id {
                            KVRow(L10n.text("Battery-side energy"), Format.energyKwh(selectedSession.energyDeliveredKwh))
                            if let wallbox = selectedSession.wallbox {
                                KVRow(L10n.text("Energy delivered by charger"), Format.energyKwh(wallbox.energyKwh))
                            }
                            Text(L10n.text("No charging samples were recorded for this session."))
                                .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                            if selectedSession.endedAt != nil { receipts(for: selectedSession) }
                        } else {
                            ProgressView(L10n.text("Loading charging samples…"))
                                .controlSize(.small)
                        }
                    }
                }
            }
        }
    }

    @ViewBuilder
    private var editSessionButton: some View {
        if let selectedSession, selectedSession.endedAt != nil {
            Button { beginEditingChargingSession(selectedSession) } label: {
                Image(systemName: "square.and.pencil").hisType(.label)
            }
            .buttonStyle(.pressable)
            .help(L10n.text("Edit"))
            .accessibilityLabel(L10n.text("Edit"))
        }
    }

    private var closeSessionButton: some View {
        Button {
            selectedSessionID = nil
        } label: {
            Image(systemName: "xmark").hisType(.label)
        }
        .buttonStyle(.pressable)
        .help(L10n.text("Close the charging curve"))
        .accessibilityLabel(L10n.text("Close charging curve"))
    }

    var chargingCurveCard: some View {
        let session = selectedSession
        let curve = selectedSessionCurve
        let samples = selectedSessionSamples
        let peak = curve.compactMap(\.powerKw).max()
        let socGain = (curve.last?.soc ?? 0) - (curve.first?.soc ?? 0)
        let durationMinutes = session.map { max(0, Int(($0.endedAt ?? Date()).timeIntervalSince($0.startedAt) / 60)) }
        let chargingType = HistoryInsights.chargingType(from: samples, peakPowerKw: peak)
        let tenToEighty = HistoryInsights.tenToEightyDuration(from: curve)
        let idleTail = HistoryInsights.idleTailDuration(from: curve)
        let usableCapacityKwh = history.usableCapacityKwh(vin: state.identity.vin, state: state)
        let acEfficiency = session.flatMap {
            ChargingSessionLedger.wallboxACEfficiency(for: $0, samples: samples,
                                                       fallbackUsableCapacityKwh: usableCapacityKwh)
        }
        let wallboxLoss = session.flatMap { stored in
            stored.wallbox.flatMap { chargingLoss(stored, wallbox: $0) }
        }
        let lossPct: Double? = state.powertrain.hasElectricRange && acEfficiency == nil && wallboxLoss == nil
            ? ChargingSessionLedger.estimatedChargingLossPct(from: samples, packCapacityKwh: usableCapacityKwh)
            : nil
        let ratePolicy = preferences.electricityRatePolicy
        let fallbackCurrency = preferences.currencySymbol
        let costFigure = session.flatMap { stored in
            let price = stored.recordedCostAndCurrency(policy: ratePolicy, fallbackCurrency: fallbackCurrency)
                ?? (stored.summaryVersion < 2 ? stored.resolvedCostAndCurrency(
                    policy: ratePolicy, fallbackPricePerKwh: preferences.electricityPricePerKwh,
                    fallbackCurrency: fallbackCurrency) : nil)
            return sessionCostFigure(stored, price: price)
        }
        let cheapest = session.flatMap { cheapestOption(for: $0) }
        let pluggedMinutes: Int? = session.flatMap { stored -> Int? in
            guard let from = stored.wallbox?.startedAt, let to = stored.wallbox?.endedAt else { return nil }
            let minutes = Int(to.timeIntervalSince(from) / 60)
            return minutes > (durationMinutes ?? 0) + 10 ? minutes : nil
        }
        let tariffSplit = tariffSplitForSelectedSession()
        let isAnomalous = session.map { snapshot.anomalousSessionIDs.contains($0.id) } ?? false
        let curveGapCount = zip(curve, curve.dropFirst()).filter {
            $1.timestamp.timeIntervalSince($0.timestamp) > HistoryInsights.chargingCurveGapThreshold
        }.count
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    HistorySectionHeading(symbol: "chart.dots.scatter", title: L10n.text("Charging Curve"), color: HisingenTheme.semanticGood)
                    if selectedSession?.endedAt == nil {
                        HStack(spacing: 3) {
                            LiveDot(color: HisingenTheme.chartPositive)
                            Text(L10n.text("Live")).hisType(.caption, weight: .bold, design: .rounded)
                            .monospacedDigit()
                        }
                        .padding(.horizontal, 5).padding(.vertical, 2)
                        .background(HisingenTheme.semanticGood.opacity(0.15), in: RoundedRectangle(cornerRadius: 0))
                        .accessibilityLabel(L10n.text("Session in progress"))
                    }
                    if let badgeColor = chargingTypeBadgeColor(chargingType) {
                        Text(chargingType.displayName)
                            .hisType(.caption, weight: .bold, design: .rounded)
                            .monospacedDigit()
                            .padding(.horizontal, 5).padding(.vertical, 2)
                            .background(badgeColor.opacity(0.18), in: RoundedRectangle(cornerRadius: 0))
                            .foregroundStyle(badgeColor)
                    }
                    Spacer()
                    sessionStepButtons
                    editSessionButton
                    closeSessionButton
                }
                if let session {
                    HStack(spacing: 8) {
                        Label(session.place.displayName,
                              hisSymbol: session.place == .home ? "house" : "ev.charger")
                        if !preferences.privacyRedactionEnabled, let name = session.locationName, !name.isEmpty {
                            Label(name, hisSymbol: "mappin.and.ellipse")
                        }
                    }
                    .hisType(.label, weight: .medium)
                    .foregroundStyle(.secondary)
                }
                if isAnomalous {
                    footnote("exclamationmark.triangle.fill",
                             L10n.text("Peak power for this session was far below what this vehicle usually reaches here. Possibly a failing cable or a derated charger."))
                        .foregroundStyle(HisingenTheme.semanticWarning)
                }
                if let session {
                    HStack(spacing: 5) {
                        Label("\(session.confidence.displayName) · \(session.energySource.displayName)", systemImage: "checkmark.seal")
                        if let coverage = session.sampleCoverage {
                            Text("· " + L10n.format("%d%% observed", Int((coverage * 100).rounded()))).monospacedDigit()
                        }
                        Spacer()
                        if curveGapCount > 0 {
                            Label(L10n.format("%d observation gaps", curveGapCount), systemImage: "exclamationmark.triangle")
                                .foregroundStyle(HisingenTheme.semanticWarning)
                        }
                    }
                    .hisType(.label, weight: .medium).foregroundStyle(.secondary)
                }
                let timing = curveTimingStats(pluggedMinutes: pluggedMinutes, tenToEighty: tenToEighty,
                                              idleTail: idleTail, lossPct: lossPct)
                // One row when every figure fits, so a lone figure does not take a row of its own.
                ViewThatFits(in: .horizontal) {
                    curveStatsRow(session: session, socGain: socGain, durationMinutes: durationMinutes, peak: peak,
                                  cost: costFigure, timing: timing)
                    VStack(alignment: .leading, spacing: 8) {
                        curveStatsRow(session: session, socGain: socGain, durationMinutes: durationMinutes, peak: peak,
                                      cost: costFigure)
                        if !timing.isEmpty {
                            HStack(spacing: 12) {
                                ForEach(timing, id: \.title) { curveStat($0.title, $0.value) }
                            }
                        }
                    }
                }
                if let session, session.endedAt != nil, let peers = SessionPeers(session, among: snapshot.reportSessions) {
                    Text(peersText(peers)).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
                ChartSwitcher(.chargingCurve) {
                    sessionCurves(curve, session: session, cheapest: cheapest, tenToEighty: tenToEighty != nil)
                } alternative: { view in
                    let prices = loadedSessionPricesID == session?.id ? selectedSessionPrices : nil
                    if view != .sessionOverview {
                        chargingCurveAlternative(view, curve: curve, prices: prices)
                    } else if SessionOverviewChart.canDraw(curve) {
                        SessionOverviewChart(curve: curve, prices: prices, currencySymbol: prices?.currency ?? "", chartHeight: chartHeight)
                            .id(sessionCurveKey)
                        DisclosureGroup(L10n.text("Details")) {
                            sessionCurves(curve, session: session, cheapest: cheapest, tenToEighty: false, detailsOnly: true)
                                .padding(.top, 6)
                        }
                        .disclosureGroupStyle(WholeRowDisclosureStyle())
                        .hisType(.body, weight: .medium)
                    } else {
                        // Without power there is no shape to draw, so the recorded levels stand alone.
                        sessionCurves(curve, session: session, cheapest: cheapest, tenToEighty: tenToEighty != nil)
                    }
                }
                if let session, session.endedAt != nil, loadedSessionPricesID == session.id, selectedSessionPrices == nil {
                    Text(homeCharging?.tibberHome == nil
                         ? L10n.text("No price covers this session. Connect Tibber under Electricity to price it from Tibber's prices.")
                         : L10n.text("No price covers this session. Tibber keeps about a month of prices, and no market prices could be read for these days."))
                        .hisType(.label).foregroundStyle(.secondary)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let session {
                    wallboxRows(session, acEfficiency: acEfficiency, estimatedLoss: wallboxLoss, cheapest: cheapest)
                }
                if let session, let fee = overstayFee(for: session) {
                    KVRow(L10n.text("Idle and Overstay Fee"),
                          Format.currency(fee.amount, symbol: fee.rule.currencySymbol),
                          symbol: "parkingsign", warning: true, info: overstayFeeInfo(fee))
                }
                if let tariffSplit, tariffSplit.nightEnergyKwh > 0 {
                    HStack(spacing: 12) {
                        curveStat(L10n.text("Day Energy"), Format.energyKwh(tariffSplit.dayEnergyKwh))
                        curveStat(L10n.text("Night Energy"), Format.energyKwh(tariffSplit.nightEnergyKwh))
                        curveStat(L10n.text("Split Cost"),
                                  Format.currency(tariffSplit.cost, symbol: session?.currencySymbol ?? preferences.currencySymbol))
                    }
                }
                Toggle(isOn: $overlayPreviousSession) {
                    Text(selectedSession.map { $0.peakPowerKw >= FastChargeComparison.fastPeakKw } == true
                         ? L10n.text("Compare with previous fast charge")
                         : L10n.text("Overlay previous session")).hisType(.label)
                }
                .toggleStyle(.checkbox)
                .controlSize(.mini)
                .disabled(selectedSession.flatMap { comparisonSession(for: $0) } == nil)
                .help(L10n.text("Draws the charge before this one in the same period, if there is one."))
                if overlayPreviousSession, !previousSessionCurve.isEmpty {
                    previousSessionOverlayChart
                        .transition(.hisDrop)
                    fastChargeBands
                }
                Text(L10n.text("Curves are drawn from locally recorded polls of vehicle telemetry, so resolution follows how often the vehicle reported while plugged in."))
                    .hisType(.label).foregroundStyle(.secondary)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                if !preferences.privacyRedactionEnabled, let session {
                    sessionNoteField(session)
                    if session.endedAt != nil { receipts(for: session) }
                }
            }
            // The overlay chart lands one async hop after the toggle flips, so the key
            // covers both the toggle and the loaded curve.
            .hisAnimation(Motion.layout, value: previousOverlayKey)
        }
    }

    /// The session a selected one is compared with: the previous fast charge for a fast charge,
    /// otherwise simply the previous session.
    func comparisonSession(for session: HistoricalChargingSession) -> HistoricalChargingSession? {
        let earlier = chargingSessions.drop(while: { $0.id != session.id }).dropFirst()
        guard session.peakPowerKw >= FastChargeComparison.fastPeakKw else { return earlier.first }
        return earlier.first { $0.peakPowerKw >= FastChargeComparison.fastPeakKw }
    }

    @ViewBuilder
    var fastChargeBands: some View {
        if let session = selectedSession, session.peakPowerKw >= FastChargeComparison.fastPeakKw,
           let previous = comparisonSession(for: session) {
            let bands = FastChargeComparison.bands(current: selectedSessionCurve, previous: previousSessionCurve)
            VStack(alignment: .leading, spacing: 3) {
                if bands.isEmpty {
                    Text(L10n.text("The two charges have no charge levels in common."))
                }
                ForEach(bands) { band in
                    Text(L10n.format("%d to %d%%: %@ now, %@ before", band.lowerPercent,
                                     band.lowerPercent + FastChargeComparison.bandWidth,
                                     Format.powerKw(band.currentKw), Format.powerKw(band.previousKw)))
                        .monospacedDigit()
                }
                Text(L10n.format("Peak %@ now, %@ before. Outside temperature %@ now, %@ before.",
                                 Format.powerKw(session.peakPowerKw), Format.powerKw(previous.peakPowerKw),
                                 outsideTemperature(at: session.startedAt), outsideTemperature(at: previous.startedAt)))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .hisType(.micro)
        }
    }

    private func outsideTemperature(at date: Date) -> String {
        var nearest: (gap: TimeInterval, celsius: Double)?
        for record in allTimeTelemetryRecords {
            guard let celsius = record.ambientTemperatureCelsius else { continue }
            let gap = abs(record.timestamp.timeIntervalSince(date))
            if gap <= 2 * 3_600, gap < nearest?.gap ?? .infinity { nearest = (gap, celsius) }
        }
        guard let nearest else { return L10n.text("unknown") }
        return Format.temperature(celsius: nearest.celsius, unit: preferences.temperatureUnit)
    }

    /// Within five percent is the same speed: charging power moves that much with the weather.
    func peersText(_ peers: SessionPeers) -> String {
        let usual = Format.powerKw(peers.averagePowerKw)
        if abs(peers.percentFaster) < 5 {
            return L10n.format("About as fast as similar charges, which average %@.", usual)
        }
        return peers.percentFaster > 0
            ? L10n.format("%@ faster than similar charges, which average %@.", Format.percent(peers.percentFaster), usual)
            : L10n.format("%@ slower than similar charges, which average %@.", Format.percent(-peers.percentFaster), usual)
    }

    /// Identity for the previous-session overlay animation: the toggle plus the loaded curve.
    var previousOverlayKey: String {
        "\(overlayPreviousSession)_\(previousSessionCurve.count)"
    }

    /// This session against the previous one, both re-based to minutes-from-start so two sessions
    /// of different clock times line up for shape comparison. Charge level always; power too when
    /// both sessions recorded it, since a charger that is derating shows up in the power shape first.
    var previousSessionOverlayChart: some View {
        let hasPower = selectedSessionCurve.contains { ($0.powerKw ?? 0) > 0 }
            && previousSessionCurve.contains { ($0.powerKw ?? 0) > 0 }
        return VStack(alignment: .leading, spacing: 6) {
            sessionOverlayChart(title: L10n.text("Charge level"), unit: "%", fixedDomain: 0...100,
                                value: { $0.soc })
            if hasPower {
                sessionOverlayChart(title: L10n.text("Power"), unit: "kW", fixedDomain: nil,
                                    value: { $0.powerKw })
            }
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.ink, label: L10n.text("This session"))
                HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Previous"), dashed: true)
                Spacer()
            }
        }
    }

    private func sessionOverlayChart(title: String, unit: String, fixedDomain: ClosedRange<Double>?,
                                     value: @escaping (HistoryInsights.ChargingCurvePoint) -> Double?) -> some View {
        func elapsed(_ points: [HistoryInsights.ChargingCurvePoint]) -> [(minutes: Double, value: Double)] {
            guard let start = points.first?.timestamp else { return [] }
            return points.compactMap { point in
                value(point).map { (point.timestamp.timeIntervalSince(start) / 60, $0) }
            }
        }
        let current = elapsed(selectedSessionCurve)
        let previous = elapsed(previousSessionCurve)
        let top = (current + previous).map(\.value).max() ?? 1
        let domain = fixedDomain ?? 0...max(top * 1.15, 1)
        return Chart {
            ForEach(Array(previous.enumerated()), id: \.offset) { _, point in
                LineMark(x: .value(L10n.text("Minutes"), point.minutes),
                         y: .value(title, point.value),
                         series: .value(L10n.text("Session"), L10n.text("Previous")))
                .foregroundStyle(HisingenTheme.inkMuted)
                .lineStyle(StrokeStyle(lineWidth: 1.2, dash: [3, 3]))
                .interpolationMethod(.stepEnd)
            }
            ForEach(Array(current.enumerated()), id: \.offset) { _, point in
                LineMark(x: .value(L10n.text("Minutes"), point.minutes),
                         y: .value(title, point.value),
                         series: .value(L10n.text("Session"), L10n.text("This session")))
                .foregroundStyle(HisingenTheme.ink)
                .lineStyle(StrokeStyle(lineWidth: 1.6))
                .interpolationMethod(.stepEnd)
            }
        }
        .chartYScale(domain: domain)
        .chartXAxisLabel(L10n.text("Minutes"))
        .historyYAxis(unit)
        .frame(height: chartHeight * 0.62)
        .accessibilityLabel("\(title): \(L10n.text("This session")), \(L10n.text("Previous"))")
        .accessibilityValue(
            L10n.format("%@: %@", L10n.text("This session"), chartAccessibilityValue(points: current.map(\.value)))
            + " · "
            + L10n.format("%@: %@", L10n.text("Previous"), chartAccessibilityValue(points: previous.map(\.value)))
        )
        .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
            title: title,
            xLabel: L10n.text("Minutes"),
            yLabel: unit,
            series: [
                .init(name: L10n.text("This session"), points: current.map { ($0.minutes, $0.value) }),
                .init(name: L10n.text("Previous"), points: previous.map { ($0.minutes, $0.value) })
            ]
        ))
    }

    /// The cost a session card leads with, its label, and how it was reached.
    struct SessionCostFigure {
        var label: String
        var value: String
        var note: String?
        /// The total over the energy it paid for, e.g. "2.07 kr/kWh".
        var average: String?
    }

    /// The same energy drawn in the cheapest slots of the time the cable was in.
    struct CheapestOption {
        var cost: Double
        var saving: Double
        var slots: [HomePricePoint]
        var rateKw: Double
    }

    /// Only for a session priced slot by slot from Tibber: against an estimate or a spot basis the
    /// two figures would not be on the same footing.
    func cheapestOption(for session: HistoricalChargingSession) -> CheapestOption? {
        guard let wallbox = session.wallbox, let paid = wallbox.cost, wallbox.energyKwh > 0,
              wallbox.costMethod == HomeSessionCost.Method.intervalTibber.rawValue,
              loadedSessionPricesID == session.id, let series = selectedSessionPrices,
              series.basis == .tibberWithGridFee,
              isSameSessionCurrency(session: wallbox.currency, series: series.currency) else { return nil }
        let rate = session.peakPowerKw > 0 ? session.peakPowerKw : preferences.electricityChargerPowerKw
        guard let best = series.cheapest(energyKwh: wallbox.energyKwh, rateKw: rate) else { return nil }
        return CheapestOption(cost: best.cost, saving: paid - best.cost, slots: best.slots, rateKw: rate)
    }

    /// A parking-style fee is its own line: the rate policy owns the energy figure, and adding a
    /// per-minute charge into it would make both numbers wrong.
    func overstayFee(for session: HistoricalChargingSession) -> ChargingOverstayFee? {
        ChargingOverstayFee.resolve(session: session, rules: preferences.chargingOverstayRules)
    }

    func overstayFeeInfo(_ fee: ChargingOverstayFee) -> String {
        let ended = Format.dateTimeFormatter.string(from: fee.pluggedUntil)
        let duration = Format.shortDuration(minutes: max(1, Int((fee.overstay / 60).rounded())))
        let recorded = L10n.format("Charger session ended %@, %@ after the charge finished. The grace period left %d minutes billed.",
                                   ended, duration, fee.billableMinutes)
        let rule = L10n.format("Rule: %@ after %d minutes of grace.", fee.rule.rateText, max(0, fee.rule.graceMinutes))
        return recorded + " " + rule
    }

    /// The charger's own energy priced at Tibber's rate with the grid fee when the charger measured
    /// the session; otherwise the estimate from the battery-side energy and the rate settings.
    func sessionCostFigure(_ session: HistoricalChargingSession, price: ResolvedChargingCost?) -> SessionCostFigure? {
        if session.manualCost != nil, let price {
            return SessionCostFigure(
                label: L10n.text("Total Price"),
                value: Format.currency(price.amount, symbol: price.currency),
                note: L10n.text("Entered by hand")
            )
        }
        if let wallbox = session.wallbox {
            let symbol = chargingCurrency(wallbox.currency)
            let note = wallbox.costAssumptions.isEmpty ? nil : wallbox.costAssumptions.joined(separator: ". ") + "."
            if let cost = wallbox.cost {
                return SessionCostFigure(
                    label: L10n.text("Total Price"), value: Format.currency(cost, symbol: symbol), note: note,
                    average: wallbox.energyKwh > 0 ? L10n.format(
                        "%@/kWh", Format.currency(cost / wallbox.energyKwh, symbol: symbol)) : nil)
            }
            if let partial = wallbox.partialCost {
                return SessionCostFigure(label: L10n.text("Priced So Far"), value: Format.currency(partial, symbol: symbol), note: note)
            }
        }
        guard let price else { return nil }
        return SessionCostFigure(label: L10n.text("Estimated Cost"),
                                 value: Format.currency(price.amount, symbol: price.currency),
                                 note: L10n.text("No charger measured this session, so the battery-side energy is priced with your rate settings."))
    }

    private func curveTimingStats(pluggedMinutes: Int?, tenToEighty: TimeInterval?, idleTail: TimeInterval?,
                                  lossPct: Double?) -> [(title: String, value: String)] {
        var stats: [(title: String, value: String)] = []
        if let pluggedMinutes {
            stats.append((L10n.text("Plugged In"), Format.shortDuration(minutes: pluggedMinutes)))
        }
        if let tenToEighty {
            stats.append(("10→80%", Format.shortDuration(minutes: max(1, Int(tenToEighty / 60)))))
        }
        if let idleTail, idleTail >= 60 {
            stats.append((L10n.text("Idle Tail"), Format.shortDuration(minutes: max(1, Int(idleTail / 60)))))
        }
        if let lossPct, lossPct >= 1 {
            stats.append((L10n.text("Estimated Loss"), Format.percent(lossPct)))
        }
        return stats
    }

    func curveStatsRow(session: HistoricalChargingSession?, socGain: Double,
                               durationMinutes: Int?, peak: Double?, cost: SessionCostFigure?,
                               timing: [(title: String, value: String)] = []) -> some View {
        HStack(spacing: 12) {
            if let session, session.energyDeliveredKwh > 0 {
                curveStat(L10n.text("Energy"), Format.energyKwh(session.energyDeliveredKwh))
            }
            if socGain > 0.05 {
                curveStat(L10n.text("Added"), Format.signedPercent(socGain))
            }
            if let minutes = durationMinutes, minutes > 0 {
                curveStat(L10n.text("Duration"), Format.shortDuration(minutes: minutes))
            }
            if let peak, peak > 0 {
                curveStat(L10n.text("Peak"), Format.powerKw(peak))
            }
            ForEach(timing, id: \.title) { curveStat($0.title, $0.value) }
            if let cost {
                Spacer(minLength: 12)
                curveStat(cost.label, cost.value)
                    .help(cost.note ?? "")
                if let average = cost.average {
                    curveStat(L10n.text("Average Price"), average)
                }
            }
        }
    }

    func tariffSplitForSelectedSession() -> ChargingSessionLedger.TariffCost? {
        guard let session = selectedSession, session.nightTariffEnabled || preferences.nightTariffEnabled,
              !selectedSessionSamples.isEmpty else { return nil }
        let dayRate = session.tariffPricePerKwh ?? preferences.electricityPricePerKwh
        let nightRate = session.nightTariffPricePerKwh ?? preferences.nightElectricityPricePerKwh
        let startHour = session.nightTariffStartHour ?? preferences.nightTariffStartHour
        let endHour = session.nightTariffEndHour ?? preferences.nightTariffEndHour
        return ChargingSessionLedger.tariffAwareCost(from: selectedSessionSamples, dayRatePerKwh: dayRate,
                                                     nightRatePerKwh: nightRate, nightStartHour: startHour,
                                                     nightEndHour: endHour)
    }

    func chargingTypeBadgeColor(_ type: ChargingType) -> Color? {
        switch type {
        case .ac: return HisingenTheme.chartInfo
        case .dc: return HisingenTheme.chartAttention
        case .wireless: return HisingenTheme.chartHealth
        case .none: return HisingenTheme.inkMuted
        case .unknown: return nil
        }
    }

    // MARK: - Charging sessions list

    var chargingSessionsCard: some View {
        let matches = filteredSessionsForPicker
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    HistorySectionHeading(symbol: "bolt", title: L10n.text("Charging Sessions"), color: HisingenTheme.semanticGood)
                    Spacer()
                    Text(L10n.format("%d shown", matches.count))
                        .hisType(.label).foregroundStyle(.secondary)
                    Button(L10n.text("Add Session")) { beginAddingChargingSession() }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                        .help(L10n.text("Log a public charge from a receipt, or add a missing session."))
                }
                if !preferences.privacyRedactionEnabled, !matches.isEmpty {
                    ChargingBenchmarkView(sessions: matches, policy: preferences.electricityRatePolicy)
                }
                if let sessionFilter {
                    HStack(spacing: 6) {
                        Text(sessionFilter.title)
                            .hisType(.caption)
                        Spacer()
                        Button(L10n.text("Clear Filter")) { self.sessionFilter = nil }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                    }
                }
                if chargingSessions.count > 8 || !sessionSearchText.isEmpty {
                    searchField(L10n.text("Search sessions by date, place or energy"), text: $sessionSearchText,
                                count: filteredSessionsForPicker.count, total: chargingSessions.count)
                }
                PaginatedSection(items: matches, pageSize: preferences.historyPageSize(for: .historyChargingSessions),
                                 resetKeys: [sessionSearchText, periodScopeKey, String(describing: sessionFilter)],
                                 emptyMessage: L10n.text("No charging sessions match this search.")) { rows, footer in
                    ForEach(rows) { session in
                        chargingSessionButton(session)
                        if session.id != rows.last?.id { Divider().opacity(HisingenTheme.dividerOpacity) }
                    }
                    footer
                }
                // The curve opens under the tapped row. A session kept from an earlier visit can be on
                // another page of the list, or filtered out of it, and then its curve stands below.
                if embedsChargingCurve, selectedSession != nil, !matches.contains(where: { $0.id == selectedSessionID }) {
                    PanelRule()
                    sessionDetail
                        .environment(\.historyCardEmbedded, true)
                        .id("charging-curve")
                }
            }
        }
    }

    @ViewBuilder
    func chargingSessionButton(_ session: HistoricalChargingSession, inTimeline: Bool = false) -> some View {
        let selected = selectedSessionID == session.id
        Button {
            selectedSessionID = selected ? nil : session.id
            if !selected, draws(.historyChargingCurve), !embedsChargingCurve { requestHistoryJump("charging-curve") }
        } label: {
            chargingSessionRow(session, flagged: snapshot.anomalousSessionIDs.contains(session.id), inTimeline: inTimeline)
        }
        .buttonStyle(.pressable)
        .contextMenu {
            if session.endedAt != nil {
                Button(L10n.text("Edit")) { beginEditingChargingSession(session) }
                if session.wallbox == nil {
                    Button(L10n.text("Delete"), role: .destructive) { deleteSession(session) }
                } else {
                    Text(L10n.text("Charges your home charger measured can't be deleted"))
                }
            }
        }
        if selected, embedsChargingCurve {
            sessionDetail
                .environment(\.historyCardEmbedded, true)
                .padding(.leading, 24)
                .padding(.vertical, 6)
                .id("charging-curve")
        }
    }

    // MARK: - Deleting a session

    /// Hides the session at once and removes it a few seconds later, so Undo needs no restoring. A
    /// session the home charger measured is not deletable: its next sync would write it again.
    func deleteSession(_ session: HistoricalChargingSession) {
        guard session.wallbox == nil, session.endedAt != nil else { return }
        commitSessionDeletion()
        if selectedSessionID == session.id { selectedSessionID = nil }
        sessionPendingDeletion = session
    }

    /// Hidden under screenshot privacy: a receipt's file name often says where and when.
    @ViewBuilder
    func receipts(for session: HistoricalChargingSession) -> some View {
        if !preferences.privacyRedactionEnabled {
            SessionReceiptsSection(history: history, vin: session.vin, sessionID: session.id).id(session.id)
        }
    }

    func commitSessionDeletion() {
        guard let session = sessionPendingDeletion else { return }
        sessionPendingDeletion = nil
        history.deleteChargingSession(id: session.id, vin: session.vin)
        for attachment in history.attachments(sessionID: session.id) { _ = history.removeAttachment(id: attachment.id) }
        bumpRefresh()
    }

    func expireSessionDeletion() async {
        guard sessionPendingDeletion != nil else { return }
        do { try await Task.sleep(for: .seconds(8)) } catch { return }
        commitSessionDeletion()
    }

    @ViewBuilder
    var sessionDeletionNotice: some View {
        if sessionPendingDeletion != nil {
            HStack(spacing: 10) {
                Text(L10n.text("Charging session deleted")).hisType(.label, weight: .medium)
                Button(L10n.text("Undo")) { sessionPendingDeletion = nil }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .keyboardShortcut("z", modifiers: .command)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 7)
            .background(HisingenTheme.chipFill)
            .transition(.opacity)
            .padding(.bottom, 12)
        }
    }

    /// The session before or after the open one, in the order the list shows.
    func neighbourSession(_ offset: Int) -> HistoricalChargingSession? {
        guard let index = chargingSessions.firstIndex(where: { $0.id == selectedSession?.id }),
              chargingSessions.indices.contains(index + offset) else { return nil }
        return chargingSessions[index + offset]
    }

    @ViewBuilder
    private var sessionStepButtons: some View {
        let newer = neighbourSession(-1), older = neighbourSession(1)
        Button { selectedSessionID = newer?.id } label: { Image(systemName: "chevron.up").hisType(.label) }
            .buttonStyle(.pressable)
            .disabled(newer == nil)
            .help(L10n.text("Newer session"))
            .accessibilityLabel(L10n.text("Newer session"))
        Button { selectedSessionID = older?.id } label: { Image(systemName: "chevron.down").hisType(.label) }
            .buttonStyle(.pressable)
            .disabled(older == nil)
            .help(L10n.text("Older session"))
            .accessibilityLabel(L10n.text("Older session"))
    }

    func showSessions(matching filter: ChargingSessionFilter) {
        sessionFilter = filter
        sessionSearchText = ""
        requestHistoryJump("charging-sessions")
    }

    /// Prices uncosted sessions once spot-price coverage reaches them. Historical day files
    /// are fetched lazily, bounded to the seven most recent uncovered days so a long history
    /// cannot turn one card appearance into an unbounded fetch storm. The uncovered scan and
    /// the per-session pricing/UPDATE pass run off the main actor, like the other loads.
    ///
    /// The dashboard runs this, not the sessions card: the card appears again on every scroll past
    /// it, and each appearance repeated the scan and could reload the whole Log mid-scroll.
    func backfillSpotCosts() async {
        guard didInitialLoad, draws(.historyChargingSessions), !chargingSessions.isEmpty else { return }
        let pricedSessions = await history.backfillSpotEstimatedCosts(
            vin: state.identity.vin, zone: preferences.electricityPriceZone,
            contract: preferences.electricityPriceContract)

        // Back on the main actor only for the reload decision.
        guard pricedSessions > 0, !Task.isCancelled else { return }
        bumpDataToken()
    }

    static let stockholmCalendar = ElectricityPriceService.stockholmCalendar

    func sessionTimeText(_ session: HistoricalChargingSession, inTimeline: Bool) -> String {
        guard let ended = session.endedAt else {
            return inTimeline ? Format.shortTime(date: session.startedAt) : Format.dateTimeFormatter.string(from: session.startedAt)
        }
        let start = inTimeline ? Format.shortTime(date: session.startedAt) : Format.dateTimeFormatter.string(from: session.startedAt)
        return "\(start)–\(Format.shortTime(date: ended))"
    }

    private func sessionRowDetail(_ session: HistoricalChargingSession, added: Double) -> String {
        var parts: [String] = []
        if !preferences.privacyRedactionEnabled, let name = session.locationName, !name.isEmpty { parts.append(name) }
        if added > 0.5 { parts.append(Format.signedPercent(added)) }
        parts.append(Format.energyKwh(session.energyDeliveredKwh))
        if session.peakPowerKw > 0 { parts.append(Format.powerKw(session.peakPowerKw)) }
        return parts.joined(separator: " · ")
    }

    func chargingSessionRow(_ session: HistoricalChargingSession, flagged: Bool, inTimeline: Bool = false) -> some View {
        let cost = session.recordedCostAndCurrency(
            policy: preferences.electricityRatePolicy, fallbackCurrency: preferences.currencySymbol)
            .map { Format.currency($0.amount, symbol: $0.currency) }
        let added = (session.endSoc ?? session.startSoc) - session.startSoc
        return HStack(spacing: 8) {
            HisSymbol(selectedSessionID == session.id ? "chart.dots.scatter" : "bolt.circle")
                .hisType(.body)
                .foregroundStyle(selectedSessionID == session.id ? HisingenTheme.accent : .secondary)
                .frame(width: 16)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 5) {
                    Text(sessionTimeText(session, inTimeline: inTimeline))
                        .hisType(.body, weight: .medium)
                        .foregroundStyle(HisingenTheme.ink)
                        .monospacedDigit()
                    if flagged {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .hisType(.caption).foregroundStyle(HisingenTheme.semanticWarning)
                    }
                    if session.endedAt == nil {
                        Text(L10n.text("Active")).hisType(.caption, weight: .bold)
                            .padding(.horizontal, 4).padding(.vertical, 1)
                            .background(HisingenTheme.semanticGood.opacity(0.15), in: RoundedRectangle(cornerRadius: 0))
                    }
                }
                Text(sessionRowDetail(session, added: added))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
                if !preferences.privacyRedactionEnabled, let note = sessionNotes[session.id] {
                    Text(note).hisType(.label).foregroundStyle(HisingenTheme.inkMuted).lineLimit(1)
                }
            }
            Spacer()
            if let fee = overstayFee(for: session) {
                Label(Format.currency(fee.amount, symbol: fee.rule.currencySymbol), systemImage: "parkingsign")
                    .hisType(.label, weight: .medium)
                    .foregroundStyle(HisingenTheme.semanticWarning)
                    .labelStyle(.titleAndIcon)
                    .help(overstayFeeInfo(fee))
            }
            if let cost {
                Text(cost)
                    .hisType(.body, weight: .semibold)
                    .monospacedDigit()
            }
        }
        .padding(.vertical, 4)
        .contentShape(Rectangle())
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(chargingSessionAccessibilityLabel(session, flagged: flagged, cost: cost, added: added))
        .accessibilityAddTraits(.isButton)
        .accessibilityValue(selectedSessionID == session.id ? L10n.text("Selected") : "")
        .accessibilityHint(draws(.historyChargingCurve) && selectedSessionID != session.id
                           ? L10n.text("Activate to show the charging curve.") : "")
        .hisAnimation(Motion.selection, value: selectedSessionID)
    }

    func chargingSessionAccessibilityLabel(_ session: HistoricalChargingSession, flagged: Bool,
                                                   cost: String?, added: Double) -> String {
        var parts = [Format.dateTimeFormatter.string(from: session.startedAt)]
        if !preferences.privacyRedactionEnabled, let name = session.locationName, !name.isEmpty { parts.append(name) }
        if session.endedAt == nil { parts.append(L10n.text("Active")) }
        if added > 0.5 { parts.append(Format.signedPercent(added)) }
        parts.append(Format.energyKwh(session.energyDeliveredKwh))
        if session.peakPowerKw > 0 { parts.append(Format.powerKw(session.peakPowerKw)) }
        if let cost { parts.append(cost) }
        if let fee = overstayFee(for: session) {
            parts.append(L10n.format("%@ fee", Format.currency(fee.amount, symbol: fee.rule.currencySymbol)))
        }
        if flagged { parts.append(L10n.text("Low peak power for this location")) }
        return parts.joined(separator: ", ")
    }

    // MARK: - Monthly charging energy & cost

    var monthlyChargingCard: AnyView {
        let monthly = HistoryInsights.monthlyChargingEnergy(
            from: chargingSessions,
            fallbackPricePerKwh: preferences.electricityPricePerKwh,
            fallbackCurrency: preferences.currencySymbol,
            ratePolicy: preferences.electricityRatePolicy
        )
        guard monthly.count >= 2 else {
            return AnyView(emptyLine(symbol: "calendar.badge.clock", title: L10n.text("Charging by Month"),
                                     text: L10n.text("Record charging sessions in at least two months to compare them.")))
        }
        let currency = monthly.compactMap(\.currency).first ?? preferences.currencySymbol
        let mixed = Set(monthly.compactMap(\.currency)).count > 1
        let hasCost = monthly.contains { $0.cost != nil }
        return AnyView(HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    HistorySectionHeading(symbol: "calendar.badge.clock", title: L10n.text("Charging by Month"), color: HisingenTheme.semanticGood)
                    Spacer()
                    if draws(.historyChargingSessions) {
                        Menu(L10n.text("View Sessions")) {
                            ForEach(monthly.reversed()) { bucket in
                                let filter = ChargingSessionFilter.month(bucket.month)
                                Button(filter.title) { showSessions(matching: filter) }
                            }
                        }
                        .menuStyle(.borderlessButton)
                        .fixedSize()
                    }
                }
                let currentMonth = Calendar.current.dateInterval(of: .month, for: Date())?.start
                let hasPartialMonth = monthly.contains { $0.month == currentMonth }
                let monthDates = monthly.map(\.month)
                if monthly.count == 2 {
                    ForEach(monthly.reversed()) { bucket in
                        KVRow(bucket.month.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale)),
                              [Format.energyKwh(bucket.energyKwh), bucket.cost.map { Format.currency($0, symbol: bucket.currency ?? currency) }]
                                  .compactMap { $0 }.joined(separator: " · "))
                    }
                } else {
                ChartSwitcher(.monthlyCharging) {
                    Chart(monthly) { bucket in
                        BarMark(
                            x: .value(L10n.text("Month"), bucket.month, unit: .month),
                            y: .value(L10n.text("Energy"), bucket.energyKwh)
                        )
                        // The month still running is lighter: it holds days, not a month, and a
                        // full-height neighbour would read as a higher month than it is.
                        .foregroundStyle(HistoryChartColor.chargeLevel.opacity(bucket.month == currentMonth ? 0.5 : 1))
                        .annotation(position: .top, spacing: 2) {
                            if monthly.count <= 8 {
                                Text(Format.number(bucket.energyKwh, decimals: 0))
                                    .hisType(.label).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted)
                            }
                        }
                    }
                    .historyTimeAxis(spanning: monthDates, monthly: true)
                    .historyYAxis("kWh")
                    .frame(height: chartHeight * 0.8)
                    .accessibilityLabel(L10n.text("Charging energy per month chart"))
                    .accessibilityValue(chartAccessibilityValue(points: monthly.map { $0.energyKwh }))
                    .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                        title: L10n.text("Charging by Month"), yLabel: "kWh",
                        points: monthly.map { ($0.month, $0.energyKwh) },
                        valueFormat: { String(format: "%.0f", locale: L10n.displayLocale, $0) }))
                    .hisAnimation(Motion.progress, value: periodDataKey)
                    if hasPartialMonth {
                        HistoryChartLegendItem(color: HistoryChartColor.chargeLevel.opacity(0.5),
                                               label: L10n.text("Month in progress"), band: true)
                    }
                    if !mixed && hasCost {
                        Chart(monthly) { bucket in
                            if let cost = bucket.cost {
                                LineMark(
                                    x: .value(L10n.text("Month"), bucket.month, unit: .month),
                                    y: .value(L10n.text("Cost"), cost)
                                )
                                .foregroundStyle(HistoryChartColor.power)
                                .lineStyle(StrokeStyle(lineWidth: 1.6))
                                .interpolationMethod(.monotone)
                                PointMark(
                                    x: .value(L10n.text("Month"), bucket.month, unit: .month),
                                    y: .value(L10n.text("Cost"), cost)
                                )
                                .symbolSize(14)
                                .foregroundStyle(HistoryChartColor.power)
                            }
                        }
                        .historyTimeAxis(spanning: monthDates, monthly: true)
                        .historyYAxis(currency)
                        .frame(height: chartHeight * 0.6)
                        .accessibilityLabel(L10n.text("Charging cost per month chart"))
                        .accessibilityValue(chartAccessibilityValue(points: monthly.compactMap { $0.cost }))
                        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                            title: L10n.text("Cost"), yLabel: currency,
                            points: monthly.compactMap { bucket in bucket.cost.map { (bucket.month, $0) } }))
                        .hisAnimation(Motion.progress, value: periodDataKey)
                        // The figure that says whether charging got cheaper: price per kWh, which the
                        // two charts above hide behind how much was charged.
                        if let latest = monthly.last(where: { $0.cost != nil && $0.energyKwh > 0 }), let cost = latest.cost {
                            curveStat(L10n.text("Per kWh"),
                                      Format.currency(cost / latest.energyKwh, symbol: currency, decimals: 3))
                        }
                    }
                } alternative: { view in
                    monthlyChargingAlternative(view, monthly: monthly, currency: currency, mixed: mixed)
                }
                }
                dataConfidenceNote(for: monthly.map(\.month))
            }
        })
    }

    private func sessionCurves(_ curve: [HistoryInsights.ChargingCurvePoint], session: HistoricalChargingSession?, cheapest: CheapestOption?, tenToEighty: Bool,
                               detailsOnly: Bool = false) -> some View {
        SessionCurveCharts(curve: curve, targetSoc: session?.targetSoc,
                           averagePowerKw: session?.averagePowerKw,
                           showsTenToEighty: tenToEighty,
                           chargerPower: selectedSessionChargerPower.compactMap { record in
                               record.value.map { (record.timestamp, $0) }
                           },
                           prices: loadedSessionPricesID == session?.id ? selectedSessionPrices : nil,
                           cheapestSlots: cheapest?.slots ?? [],
                           currencySymbol: selectedSessionPrices?.currency ?? "",
                           chartHeight: chartHeight, animationKey: sessionCurveKey, detailsOnly: detailsOnly)
    }

    // MARK: - Location breakdown

    var locationBreakdownCard: AnyView {
        let stats = HistoryInsights.locationStats(
            from: chargingSessions,
            fallbackPricePerKwh: preferences.electricityPricePerKwh,
            fallbackCurrency: preferences.currencySymbol,
            ratePolicy: preferences.electricityRatePolicy,
            savedLocations: state.savedChargeLocations,
            unknownLabel: L10n.text("Unknown location")
        )
        guard stats.count >= 2 else {
            return AnyView(emptyLine(symbol: "mappin.and.ellipse", title: L10n.text("Charging by Location"),
                                     text: L10n.text("Record charging sessions at two named locations to compare them.")))
        }
        let totalEnergy = max(0.001, stats.reduce(0) { $0 + $1.energyKwh })
        let costRows = HistoryInsights.locationCostRows(
            from: chargingSessions,
            fallbackPricePerKwh: preferences.electricityPricePerKwh,
            fallbackCurrency: preferences.currencySymbol,
            ratePolicy: preferences.electricityRatePolicy,
            savedLocations: state.savedChargeLocations,
            unknownLabel: L10n.text("Unknown location")
        )
        return AnyView(HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "mappin.and.ellipse", title: L10n.text("Charging by Location"), color: HisingenTheme.chartPositive)
                ChartSwitcher(.locations) {
                    ForEach(stats.prefix(6)) { stat in
                        if draws(.historyChargingSessions) {
                            Button { showSessions(matching: .place(stat.name)) } label: {
                                locationStat(stat, totalEnergy: totalEnergy)
                            }
                            .buttonStyle(.pressable)
                            .help(L10n.format("View charging sessions at %@", stat.name))
                            .accessibilityHint(L10n.format("View charging sessions at %@", stat.name))
                        } else {
                            locationStat(stat, totalEnergy: totalEnergy)
                        }
                    }
                } alternative: { view in
                    if view == .placeTable {
                        placeTable(costRows)
                    } else {
                        locationAlternative(view, rows: costRows)
                    }
                }
                ChargingMapSection(rows: costRows, savedLocations: state.savedChargeLocations,
                                   namedPlaces: snapshot.namedPlaces)
            }
        })
    }

    private func locationStat(_ stat: HistoryInsights.LocationStat, totalEnergy: Double) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack {
                Text(stat.name).hisType(.caption, weight: .semibold).lineLimit(1)
                    .minimumScaleFactor(0.9)
                Spacer()
                Text(L10n.format("%d sessions", stat.sessionCount))
                    .hisType(.label).foregroundStyle(.secondary)
            }
            GeometryReader { geo in
                Rectangle()
                    .fill(HisingenTheme.chartPositive.opacity(0.3))
                    .frame(width: min(geo.size.width, max(2, geo.size.width * stat.energyKwh / totalEnergy)), height: 4)
                    .hisAnimation(Motion.progress, value: stat.energyKwh)
            }
            .frame(height: 4)
            .accessibilityHidden(true)
            HStack(spacing: 5) {
                Text(Format.energyKwh(stat.energyKwh))
                if stat.averagePeakKw > 0 {
                    Text("· " + Format.powerKw(stat.averagePeakKw) + " " + L10n.text("avg peak"))
                }
                if let cost = stat.cost, let currency = stat.currency {
                    Text("· " + Format.currency(cost, symbol: currency))
                }
            }
            .hisType(.caption).foregroundStyle(.secondary)
        }
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
    }

    var chargingHistoryCard: some View {
        let energy = chargingSessions.reduce(0) { $0 + $1.energyDeliveredKwh }
        // A session without a power reading stores 0, which is unknown rather than slow.
        let averagePeak = HistoryInsights.averageObservedPeakKw(chargingSessions)
        let p90Peak = Statistics.percentile(chargingSessions.map(\.peakPowerKw).filter { $0 > 0 }, 90)
        let perWeek = HistoryInsights.sessionsPerWeek(from: chargingSessions)
        let byTimeOfDay = HistoryInsights.energyByTimeOfDay(from: chargingSessions)
        let dominantTimeOfDay = byTimeOfDay.max { $0.value < $1.value }
        let cost = aggregateChargingCost()
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "bolt.badge.clock", title: L10n.text("Charging Trends"), color: HisingenTheme.semanticGood, repeatsGroup: true)
                if draws(.historyChargingSessions), !byTimeOfDay.isEmpty {
                    Menu(L10n.text("View Sessions")) {
                        ForEach(HistoryInsights.TimeOfDay.allCases.filter { byTimeOfDay[$0] != nil }, id: \.self) { bucket in
                            let filter = ChargingSessionFilter.timeOfDay(bucket)
                            Button(filter.title) { showSessions(matching: filter) }
                        }
                        if p90Peak != nil {
                            Button(L10n.text("By Peak Power")) { showSessions(matching: .peakPower) }
                        }
                    }
                    .menuStyle(.borderlessButton)
                    .fixedSize()
                    .padding(.leading, -3)
                }
                if let cost {
                    KVRow(L10n.text("Estimated Cost"), Format.currency(cost.amount, symbol: cost.currency), symbol: "creditcard",
                          info: preferences.electricityRatePolicy.isAutomatic
                              ? L10n.format("Sessions the market prices cover use the %@. The other %d use the saved cost or your fixed rate.",
                                            preferences.electricityRatePolicy.basisDescription, cost.fallbackSessions)
                              : cost.fallbackSessions == 0
                              ? L10n.text("Uses each session's saved tariff instead of recalculating old charges with today's settings.")
                              : L10n.format("Uses each session's saved cost or tariff where one was recorded. %d of %d sessions had neither and fall back to your current electricity price.",
                                            cost.fallbackSessions, chargingSessions.count))
                } else {
                    let unknownCurrency = hasChargingCostWithUnknownCurrency
                    KVRow(L10n.text("Estimated Cost"), unknownCurrency ? L10n.text("Unavailable") : L10n.text("Mixed currencies"),
                          symbol: "creditcard",
                          info: unknownCurrency ? nil : L10n.text("Costs in different currencies are kept separate and are not added together."))
                }
                KVRow(L10n.text("Estimated Energy Added"), Format.energyKwh(energy), symbol: "bolt", info: L10n.text("Estimated from stored vehicle telemetry unless a future metered wallbox source is explicitly identified."))
                if let cost, energy > 0 {
                    KVRow(L10n.text("Per kWh"), Format.currency(cost.amount / energy, symbol: cost.currency), symbol: "divide")
                }
                if let split = chargingCostSplit(), split.publicCharging.amount > 0, split.home.amount > 0 {
                    KVRow(L10n.text("Home Charging"),
                          Format.currency(split.home.amount, symbol: split.currency),
                          symbol: "house",
                          info: L10n.text("Includes every session recorded automatically until its place is changed."))
                    KVRow(L10n.text("Public Charging"),
                          Format.currency(split.publicCharging.amount, symbol: split.currency),
                          symbol: "bolt.car")
                }
                KVRow(L10n.text("Sessions"), Format.count(chargingSessions.count), symbol: "number")
                if let perWeek {
                    KVRow(L10n.text("Sessions Per Week"), Format.number(perWeek, decimals: 1), symbol: "calendar.badge.clock")
                }
                if let averagePeak {
                    KVRow(L10n.text("Average Observed Peak"), Format.powerKw(averagePeak), symbol: "waveform.path.ecg")
                }
                if let p90Peak, p90Peak > 0 {
                    KVRow(L10n.text("Typical Fast Peak (p90)"), Format.powerKw(p90Peak), symbol: "chart.bar.xaxis",
                          info: L10n.text("90th percentile of session peak power: less skewed by one outlier fast-charge than a plain average."))
                }
                if let dominantTimeOfDay, dominantTimeOfDay.value > 0 {
                    KVRow(L10n.text("Mostly Charges"), L10n.text(dominantTimeOfDay.key.rawValue), symbol: "clock.badge")
                }
                spotSavingsRow
                ChargingSavingsSection(
                    history: history, vin: state.identity.vin, currencySymbol: preferences.currencySymbol,
                    refreshID: "\(state.identity.vin)-\(chargingSessions.map { $0.immediateSpotCost ?? 0 }.reduce(0, +))-\(chargingSessions.count)")
                ChargingLossSection(summary: ChargingLossSummary.summarize(chargingSessions))
                if let houseLoad { HouseLoadRows(share: houseLoad) }
                sessionTrendSection
                timeOfDaySection(byTimeOfDay)
            }
            .task(id: houseLoadKey) { await loadHouseLoad() }
        }
    }

    /// Changes when the period or the sessions inside it do, which is when the share is worth reading again.
    private var houseLoadKey: String {
        "\(state.identity.vin)_\(periodDataKey)_\(chargingSessions.count)_\(homeCharging?.tibberHome?.id ?? "")_\(homeCharging?.houseMeter.meter?.id ?? "")"
    }

    private func loadHouseLoad() async {
        guard let homeCharging, homeCharging.hasHouseMeterSource,
              chargingSessions.contains(where: { $0.wallbox != nil }) else {
            houseLoad = nil
            return
        }
        let now = Date()
        let range = activeRange
        let from = range?.lowerBound ?? now.addingTimeInterval(-62 * 86_400)
        let to = min(range?.upperBound ?? now, now)
        let share = await homeCharging.houseLoadShare(from: from, to: to, sessions: chargingSessions)
        guard !Task.isCancelled else { return }
        houseLoad = share
    }
}
