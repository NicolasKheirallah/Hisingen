import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – period picker, overview card, month/year comparison, emissions
// card, the Export menu, and the empty / nothing-in-range states.

extension HistoryDashboardView {
    // MARK: - Period picker

    var periodPicker: some View {
        VStack(alignment: .leading, spacing: 8) {
            if usesPages {
                HStack(alignment: .bottom, spacing: 4) {
                    UnderlineSegments(
                        options: LogPage.allCases.map { ($0, $0.title) },
                        selection: $page,
                        accessibilityLabel: L10n.text("Log page")
                    )
                    logSearchButton
                    logMenu
                }
            }
            // Reports covers a week, a month or a year of its own, so the period stands above the other pages.
            if !usesPages || page != .reports {
            HStack(alignment: .center, spacing: 10) {
                // Custom is the last period, not a separate calendar glyph: choosing it opens the
                // range editor, and the period only becomes Custom once a range is applied.
                UnderlineSegments(
                    options: HistoryPeriod.allCases.map { ($0, L10n.text($0.rawValue)) },
                    selection: Binding(
                        get: { period },
                        set: { choice in
                            if choice == .custom { showCustomRangeEditor = true } else { period = choice }
                        }
                    ),
                    accessibilityLabel: L10n.text("History Period")
                )
                .popover(isPresented: $showCustomRangeEditor, arrowEdge: .bottom) { customRangePopover }

                InformationButton(
                    message: L10n.text("Battery health, lifetime odometer totals, fuel fill-ups, cabin temperatures and lifetime cost use the full history."),
                    subject: L10n.text("History Period")
                )
            }
            }

            // History describes energy, cost and range, and it was the one data surface that never
            // said whether the snapshot behind those numbers was current. Info, the Vehicle tab and
            // the status item all do. Shown only when there is something to say.
            if state.hasOldData() || state.freshness.isCached {
                HStack(spacing: 4) {
                    Image(systemName: state.freshness.isCached ? "wifi.slash" : "moon.stars")
                        .hisType(.label)
                        .accessibilityHidden(true)
                    Text(state.freshness.isCached
                         ? L10n.text("Showing an offline copy")
                         : state.freshnessDescription)
                        .hisType(.label, weight: .semibold)
                        .lineLimit(1)
                        .minimumScaleFactor(0.9)
                        .truncationMode(.middle)
                    Spacer()
                    if state.freshness.isCached { InlineRefreshButton() }
                }
                // Asleep with a recent check is the car's resting state: muted. Warning colour is
                // kept for an offline copy or a reading Hisingen could not re-check.
                .foregroundStyle(state.freshness.isCached || state.isStale()
                                 ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
            }

            if usesPages, page == .timeline {
                UnderlineSegments(
                    options: TimelineFilter.allCases.map { ($0, $0.title) },
                    selection: $timelineFilter,
                    accessibilityLabel: L10n.text("Timeline entries")
                )
            } else if !usesPages || page == .trends {
                HStack(alignment: .bottom, spacing: 4) {
                    UnderlineSegments(
                        options: trendGroups.map { ($0, $0.title) },
                        selection: $sectionGroup,
                        accessibilityLabel: L10n.text("History section category")
                    )
                    if !usesPages {
                        logSearchButton
                        logMenu
                    }
                }
            }

            if (period == .custom || snapshot.completeSince != nil), !usesPages || page != .reports {
                HStack(spacing: 4) {
                    if period == .custom {
                        Text(L10n.format("Custom range: %@–%@",
                                         Format.dateFormatter.string(from: min(customRangeStart, customRangeEnd)),
                                         Format.dateFormatter.string(from: max(customRangeStart, customRangeEnd))))
                            .hisType(.caption)
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                    Spacer()
                    if let since = snapshot.completeSince {
                        Text(L10n.format("Showing entries from %@ onward", Format.dateFormatter.string(from: since)))
                            .hisType(.caption)
                            .foregroundStyle(HisingenTheme.semanticWarning)
                    }
                }
            }
        }
        // On the cards' own text edge, so the filters and what they filter line up.
        .padding(.horizontal, HisingenTheme.cardPadding)
    }

    /// What the period is called on the page: its name, or the dates of a custom one.
    var periodTitle: String {
        guard period == .custom else { return L10n.text(period.rawValue) }
        let first = min(customRangeStart, customRangeEnd), last = max(customRangeStart, customRangeEnd)
        return "\(Format.dateFormatter.string(from: first))–\(Format.dateFormatter.string(from: last))"
    }

    var customRangePopover: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("Custom Range")).hisType(.body, weight: .semibold)
            DatePicker(L10n.text("From"), selection: $customRangeStart,
                       in: ...customRangeEnd, displayedComponents: .date)
                .hisType(.label)
            DatePicker(L10n.text("To"), selection: $customRangeEnd,
                       in: customRangeStart...Date(), displayedComponents: .date)
                .hisType(.label)
            HStack {
                Spacer()
                Button(L10n.text("Apply")) {
                    period = .custom
                    showCustomRangeEditor = false
                }
                .buttonStyle(.hisProminent)
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(14)
        .frame(width: 260)
    }

    // MARK: - Export

    enum WorkspaceExportFormat {
        case csv
        case xlsx
    }

    /// The label the workbook's data sheet and summary carry. It is the same wording as the menu
    /// entry, so a reader opening the file recognises the dataset they picked.
    private func workbookTitle(for kind: HistoryWorkspace.ExportKind) -> String {
        switch kind {
        case .trips: return L10n.text("Trips")
        case .chargingSessions: return L10n.text("Charging Sessions")
        case .sessionSamples: return L10n.text("Selected Session Samples")
        case .batteryHealth: return L10n.text("Battery Health")
        case .airQuality: return L10n.text("Air Quality")
        case .telemetry: return L10n.text("Telemetry")
        case .commandAudits: return L10n.text("Automation Log")
        case .fuelEntries: return L10n.text("Fuel Fill-Ups")
        case .cabinClimate: return L10n.text("Cabin Climate")
        }
    }

    private var vehicleExportName: String {
        let vin = state.identity.vin
        let nickname = preferences.vehicleNickname(for: vin).trimmingCharacters(in: .whitespacesAndNewlines)
        return nickname.isEmpty ? String(vin.suffix(6)) : nickname
    }

    /// One path for every export entry: the workspace decides how the CSV is built
    /// (period rows it is handed, or a full-history ledger query off-main). The workbook is
    /// derived from that same CSV, so the two formats cannot describe different rows.
    func exportThroughWorkspace(_ kind: HistoryWorkspace.ExportKind, name: String,
                                        scope: HistoryWorkspace.ExportScope = .fullHistory,
                                        format: WorkspaceExportFormat = .csv) {
        let vin = state.identity.vin
        let sessionID = selectedSession?.id
        let periodTrips = aggregateTrips
        let periodSessions = chargingSessions
        let title = workbookTitle(for: kind)
        let vehicle = vehicleExportName
        Task { @MainActor in
            switch format {
            case .csv:
                let csv = await history.exportCSV(kind, scope: scope, vin: vin, selectedSessionID: sessionID,
                                                  periodTrips: periodTrips, periodSessions: periodSessions)
                exportCSV(csv, name: name)
            case .xlsx:
                guard let data = await history.exportXLSX(
                    kind, scope: scope, vin: vin, selectedSessionID: sessionID,
                    periodTrips: periodTrips, periodSessions: periodSessions,
                    title: title, vehicle: vehicle
                ) else {
                    exportError = L10n.text("The XLSX workbook could not be created.")
                    return
                }
                exportXLSX(data, name: name)
            }
        }
    }

    /// GPS tracks for the trips in scope. A trip whose row has no position is skipped by the
    /// builder, so a trackless trip leaves no point at 0,0 behind.
    func exportTripTracks(scope: HistoryWorkspace.ExportScope) {
        let vin = state.identity.vin
        let periodTrips = aggregateTrips
        let vehicle = vehicleExportName
        Task { @MainActor in
            let data = await history.exportTripsGPX(
                scope: scope, vin: vin, periodTrips: periodTrips, vehicleName: vehicle
            )
            exportGPX(data, name: "Trips")
        }
    }

    var exportButton: some View {
        Button { showExportSheet = true } label: {
            Label(L10n.text("Export…"), systemImage: "square.and.arrow.up").hisType(.label, weight: .medium)
        }
        .buttonStyle(.pressable)
        .help(L10n.text("Export history data"))
        .disabled(storeUnreadable || isLoading)
    }

    func copySummary() {
        HistoryExport.copyToClipboard(historySummaryText)
        NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
        exportNotice = L10n.text("Summary copied")
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(2))
            exportNotice = nil
        }
    }

    func exportRecentChargingSessions() async {
        let vin = state.identity.vin
        let sessions = await history.persistentChargingSessions(vin: vin, state: state)
        guard !sessions.isEmpty else {
            exportError = L10n.text("No completed charging sessions have been recorded.")
            return
        }
        ChargingHistoryExport.saveJSON(sessions: sessions, vin: vin)
    }

    var monthComparisonCard: some View {
        let thisMonth = snapshot.thisMonth
        let lastMonth = snapshot.lastMonth
        let thisYear = snapshot.thisYear
        let lastYear = snapshot.lastYear
        let years = lifetime.years
        guard hasMonthComparison else { return AnyView(EmptyView()) }
        return AnyView(Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "calendar", title: L10n.text("This Month vs Last"), color: HisingenTheme.chartInfo)
                HStack(alignment: .top, spacing: 20) {
                    comparisonMetric(L10n.text("Distance"),
                                     Format.distance(km: thisMonth.distanceKm, decimals: 0, unit: preferences.distanceUnit),
                                     delta(thisMonth.distanceKm, lastMonth.distanceKm), higherIsBetter: nil)
                    comparisonMetric(L10n.text("Energy"),
                                     Format.energyKwh(thisMonth.energyKwh),
                                     delta(thisMonth.energyKwh, lastMonth.energyKwh), higherIsBetter: nil)
                    if let thisConsumption = thisMonth.averageConsumption {
                        // The unit goes under the figure: beside it, this one would shrink below its neighbours.
                        comparisonMetric(preferences.energyConsumptionUnit.title,
                                         consumptionFigure(thisConsumption),
                                         lastMonth.averageConsumption.flatMap { delta(thisConsumption, $0) },
                                         higherIsBetter: false)
                    }
                }
                Text(L10n.text("Compares the elapsed part of this month against the same number of days last month."))
                    .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                monthProjectionText
                if delta(thisYear.distanceKm, lastYear.distanceKm) != nil || delta(thisYear.energyKwh, lastYear.energyKwh) != nil {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    HStack(spacing: 10) {
                        Text(L10n.text("Year to date")).hisType(.label, weight: .semibold).foregroundStyle(.secondary)
                        if let d = delta(thisYear.distanceKm, lastYear.distanceKm) {
                            yoyChip(L10n.text("Distance"), d)
                        }
                        if let d = delta(thisYear.energyKwh, lastYear.energyKwh) {
                            yoyChip(L10n.text("Energy"), d)
                        }
                        Spacer()
                    }
                }
                if years.count > 1 { yearTotalsTable(years) }
            }
        })
    }

    var hasMonthComparison: Bool {
        [snapshot.thisMonth, snapshot.lastMonth].contains { $0.distanceKm > 0 || $0.energyKwh > 0 }
            || lifetime.years.count > 1
    }

    /// One row per calendar year. Years older than the detailed history come from its monthly totals.
    private func yearTotalsTable(_ years: [VehicleHistoryLedger.YearTotals]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Divider().opacity(HisingenTheme.dividerOpacity)
            Text(L10n.text("By year")).hisType(.label, weight: .semibold).foregroundStyle(.secondary)
            Grid(alignment: .trailing, horizontalSpacing: 16, verticalSpacing: 4) {
                ForEach(years) { row in
                    let year = String(row.year)
                    let distance = row.totals.distanceKm > 0
                        ? Format.distance(km: row.totals.distanceKm, decimals: 0, unit: preferences.distanceUnit) : "–"
                    let energy = row.totals.energyKwh > 0 ? Format.energyKwh(row.totals.energyKwh) : "–"
                    let cost = row.totals.costs.isEmpty ? "–" : row.totals.costs.sorted { $0.key < $1.key }
                        .map { Format.currency($0.value, symbol: $0.key) }.joined(separator: " + ")
                    GridRow {
                        Text(year).foregroundStyle(HisingenTheme.inkMuted).gridColumnAlignment(.leading)
                        Text(distance).frame(maxWidth: .infinity, alignment: .trailing)
                        Text(energy).frame(maxWidth: .infinity, alignment: .trailing)
                        Text(cost).frame(maxWidth: .infinity, alignment: .trailing)
                    }
                    .hisType(.caption)
                    .monospacedDigit()
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel("\(year): \(L10n.text("Distance")) \(distance), \(L10n.text("Energy")) \(energy), \(L10n.text("Cost")) \(cost)")
                }
            }
        }
    }

    private func consumptionFigure(_ kwhPer100Km: Double) -> String {
        switch preferences.energyConsumptionUnit {
        case .kwhPer100Km: Format.number(kwhPer100Km, decimals: 1)
        case .kwhPer100Miles: Format.number(kwhPer100Km * 1.609344, decimals: 1)
        case .milesPerKwh: Format.number(62.1371192 / kwhPer100Km, decimals: 2)
        }
    }

    func delta(_ current: Double, _ previous: Double) -> Double? {
        LogPeriodTotals.change(current, from: previous)
    }

    func comparisonMetric(_ title: String, _ value: String, _ delta: Double?, higherIsBetter: Bool?) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(value)
                .hisType(.display).lineLimit(1)
                .minimumScaleFactor(0.6)
                .monospacedDigit()
                .hisTelemetryValue(value, reduceMotion: reduceMotion)
            HStack(spacing: 6) {
                Text(title).hisType(.subhead).foregroundStyle(HisingenTheme.inkMuted).lineLimit(1)
                .minimumScaleFactor(0.9)
                if let delta {
                    let color = deltaColor(delta, higherIsBetter: higherIsBetter)
                    Text(Format.signedPercent(delta))
                        .hisType(.label)
                        .foregroundStyle(color)
                        .hisAnimation(Motion.stateChange, value: color)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(title): \(value)" + (delta.map { ", \(Format.signedPercent($0))" } ?? ""))
    }

    func deltaColor(_ delta: Double, higherIsBetter: Bool?) -> Color {
        guard let higherIsBetter, abs(delta) >= 1 else { return .secondary }
        let improved = higherIsBetter ? delta > 0 : delta < 0
        return improved ? HisingenTheme.semanticGood : HisingenTheme.semanticWarning
    }

    func yoyChip(_ title: String, _ delta: Double) -> some View {
        HStack(spacing: 3) {
            Text(title).hisType(.caption).foregroundStyle(.secondary)
            Text(Format.signedPercent(delta))
                .hisType(.caption, weight: .semibold)
                .foregroundStyle(.secondary)
                .hisTelemetryValue(delta, reduceMotion: reduceMotion)
        }
        .padding(.horizontal, 5).padding(.vertical, 2)
        .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0))
    }

    // MARK: - Emissions

    var emissionsComparison: HistoryInsights.EmissionsComparison? {
        let electricKm = HistoryInsights.distanceCovered(from: odometerPoints)
            ?? aggregateTrips.reduce(0) { $0 + $1.distanceKm }
        let consumption = HistoryInsights.averageEfficiency(of: efficiencyPoints)
        // Battery-only: on a plug-in hybrid the odometer span mixes electric and engine
        // kilometres, so an "avoided" figure that treats all of it as electric would be
        // misleading.
        guard state.powertrain.hasElectricRange, !state.powertrain.hasCombustionEngine,
              electricKm > 5, let consumption else { return nil }
        return HistoryInsights.emissionsComparison(
            electricKm: electricKm,
            consumptionKwhPer100Km: consumption,
            gridGramsCO2PerKwh: preferences.gridCarbonIntensityGramsPerKwh)
    }

    var emissionsCard: AnyView {
        guard let comparison = emissionsComparison else { return AnyView(EmptyView()) }
        return AnyView(HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "leaf", title: L10n.text("Emissions vs Petrol"), color: HisingenTheme.semanticGood)
                HStack(spacing: 12) {
                    curveStat(L10n.text("CO₂ Avoided"), Format.massKg(comparison.avoidedKgCO2))
                    curveStat(L10n.text("EV Generation"), Format.massKg(comparison.electricKgCO2))
                    curveStat(L10n.text("Petrol Equivalent"), Format.massKg(comparison.petrolKgCO2))
                }
                Text(L10n.format("Indicative only: assumes %@ g CO₂/kWh grid intensity and a %@ g CO₂/km petrol car, well-to-wheel. Set the grid figure in Settings → Electricity → Grid Carbon Intensity.",
                                 Format.count(Int(preferences.gridCarbonIntensityGramsPerKwh)),
                                 Format.count(Int(HistoryInsights.petrolCarGramsCO2PerKm))))
                    .hisType(.label).foregroundStyle(.secondary)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
        })
    }

    var emptyCard: some View {
        Card {
            HisingenEmptyState(
                symbol: "chart.xyaxis.line",
                title: L10n.text("No history recorded yet"),
                message: L10n.text("Hisingen records meaningful odometer changes, charging sessions and remote-command outcomes locally as new telemetry arrives.")
            )
        }
    }

    /// The third terminal state. A read failure is not an empty history, and saying "no history
    /// recorded yet" about a store that could not be opened is a false statement about the
    /// user's own data.
    var storeUnreadableCard: some View {
        Card {
            VStack(spacing: 8) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .hisSymbolSize(20)
                    .foregroundStyle(HisingenTheme.semanticWarning)
                Text(L10n.text("History could not be read")).hisType(.body, weight: .semibold)
                Text(L10n.text("Hisingen could not read the local history database. Nothing has been deleted; this is a read failure, not an empty history."))
                    .hisType(.caption).foregroundStyle(.secondary).multilineTextAlignment(.center)
                Button(L10n.text("Refresh history")) { Task { await loadDashboardData() } }
                    .buttonStyle(.hisSecondary).controlSize(.small)
            }
            .frame(maxWidth: .infinity)
        }
    }

    var nothingInRangeCard: some View {
        Card {
            HisingenEmptyState(
                symbol: "calendar.badge.exclamationmark",
                title: L10n.text("Nothing recorded in this range"),
                message: L10n.text("There is history outside the selected dates. Widen the period or choose “All”.")
            ) {
                Button(L10n.text("Show all history")) { period = .all }
                    .buttonStyle(.hisSecondary).controlSize(.small)
            }
        }
    }

    // MARK: - Helpers

    func exportCSV(_ contents: String, name: String) {
        FileExport.save(contents, type: .commaSeparatedText,
                        filename: "Hisingen-\(name)-\(state.identity.vin.suffix(6)).csv", modal: true) { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }

    func exportXLSX(_ data: Data, name: String) {
        let type = UTType(filenameExtension: "xlsx") ?? .data
        FileExport.save(data, type: type,
                        filename: "Hisingen-\(name)-\(state.identity.vin.suffix(6)).xlsx", modal: true) { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }

    func exportGPX(_ data: Data, name: String) {
        let type = UTType(filenameExtension: "gpx", conformingTo: .xml) ?? .xml
        FileExport.save(data, type: type,
                        filename: "Hisingen-\(name)-\(state.identity.vin.suffix(6)).gpx", modal: true) { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }

    func exportJSON(_ data: Data, name: String) {
        FileExport.save(data, type: .json,
                        filename: "Hisingen-\(name)-\(state.identity.vin.suffix(6)).json", modal: true) { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }

    /// The exported summary reads through L10n like every other surface, so a Swedish reader
    /// does not print an English report. Labels reuse the keys the tab already shows; the
    /// numbers go through `Format.number`, so the decimal separator matches the panel.
    var historySummaryText: String {
        var lines: [String] = []
        lines.append(L10n.text("Hisingen · History summary"))
        lines.append("\(L10n.text("Vehicle")): …\(state.identity.vin.suffix(6))")
        lines.append("\(L10n.text("Range")): \(periodTitle)")
        if period != .custom, let range = activeRange {
            lines.append("       \(Format.dateFormatter.string(from: range.lowerBound))–\(Format.dateFormatter.string(from: range.upperBound))")
        }
        lines.append("\(L10n.text("Generated")): \(Format.dateTimeFormatter.string(from: Date()))")
        lines.append("")
        let totalDistance = aggregateTrips.reduce(0) { $0 + $1.distanceKm }
        lines.append("\(L10n.text("Trips")): \(aggregateTrips.count)  ·  \(L10n.text("Distance")): \(Format.distance(km: totalDistance, decimals: 1, unit: preferences.distanceUnit))")
        let energy = chargingSessions.reduce(0) { $0 + $1.energyDeliveredKwh }
        lines.append("\(L10n.text("Charge Sessions")): \(chargingSessions.count)  ·  \(L10n.text("Energy")): \(Format.energyKwh(energy))")
        if let cost = aggregateChargingCost() {
            lines.append("\(L10n.text("Estimated Cost")): \(Format.currency(cost.amount, symbol: cost.currency))")
        }
        if let average = HistoryInsights.averageEfficiency(of: efficiencyPoints) {
            lines.append("\(L10n.text("Average consumption")): \(preferences.energyConsumptionUnit.format(kwhPer100Km: average))")
        }
        if let latest = batteryHealthRecords.first {
            lines.append("\(L10n.text("Calculated State of Health (SoH)")): \(Format.percent(latest.stateOfHealthPct, decimals: 1)) · \(L10n.text("Odometer")): \(Format.distance(km: latest.odometerKm, decimals: 0, unit: preferences.distanceUnit, grouped: true))")
        }
        if let kmPerDay = HistoryInsights.averageKmPerDay(from: allTimeOdometerPoints) {
            lines.append("\(L10n.text("Average Daily Distance")): \(Format.distance(km: kmPerDay, decimals: 1, unit: preferences.distanceUnit))")
        }
        let stats = commandStatistics
        if stats.totalCount > 0, let rate = stats.successRatePct {
            lines.append("\(L10n.text("Remote commands")): \(stats.totalCount)  ·  \(Format.percent(rate, decimals: 0))")
        }
        return lines.joined(separator: "\n")
    }
}
