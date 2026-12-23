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
            HStack(alignment: .bottom, spacing: 10) {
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

            // History describes energy, cost and range, and it was the one data surface that never
            // said whether the snapshot behind those numbers was current. Info, the Vehicle tab and
            // the status item all do. Shown only when there is something to say.
            if state.hasOldData() || state.freshness.isCached {
                HStack(spacing: 4) {
                    Image(systemName: state.freshness.isCached ? "wifi.slash" : "moon.stars")
                        .hisType(.micro)
                        .accessibilityHidden(true)
                    Text(state.freshness.isCached
                         ? L10n.text("Showing an offline copy")
                         : state.freshnessDescription)
                        .hisType(.micro, weight: .semibold)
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

            HStack(alignment: .bottom, spacing: 4) {
                UnderlineSegments(
                    options: HistorySectionGroup.allCases.map { ($0, $0.title) },
                    selection: $sectionGroup,
                    accessibilityLabel: L10n.text("History section category")
                )
                logSearchButton
                logMenu
            }

            if period == .custom || snapshot.truncated {
                HStack(spacing: 4) {
                    if period == .custom {
                        Text(L10n.format("Custom range: %@–%@",
                                         Format.dateFormatter.string(from: min(customRangeStart, customRangeEnd)),
                                         Format.dateFormatter.string(from: max(customRangeStart, customRangeEnd))))
                            .hisType(.caption)
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                    Spacer()
                    if snapshot.truncated {
                        Text(L10n.text("Older rows beyond the cap are not shown."))
                            .hisType(.caption)
                            .foregroundStyle(HisingenTheme.semanticWarning)
                    }
                }
            }
        }
        // On the cards' own text edge, so the filters and what they filter line up.
        .padding(.horizontal, HisingenTheme.cardPadding)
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

    // MARK: - Overview

    var overviewCard: some View {
        let totalDistance = aggregateTrips.reduce(0) { $0 + $1.distanceKm }
        let drivingTime = aggregateTrips.reduce(0) { $0 + $1.duration }
        let energy = chargingSessions.reduce(0) { $0 + $1.energyDeliveredKwh }
        let estimatedCost = aggregateChargingCost()
        let serviceProjection = HistoryInsights.projectService(
            currentOdometerKm: state.maintenance.odometerKm.map(Double.init),
            distanceToServiceKm: state.maintenance.service.distanceToServiceKm,
            daysToService: state.maintenance.service.daysToService,
            odometerPoints: allTimeOdometerPoints
        )
        return Card {
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    CardHeader(symbol: "chart.xyaxis.line", title: L10n.text("History Overview"), color: HisingenTheme.chartInfo)
                    Spacer()
                    if state.powertrain.hasCombustionEngine && !draws(.historyRecentFills) {
                        Button { showFuelSheet = true } label: {
                            Label(L10n.text("Add Fuel"), systemImage: "drop")
                                .hisType(.caption, weight: .medium)
                        }
                        .buttonStyle(.pressable)
                        .help(L10n.text("Log a fill-up so fuel spend is included in cost estimates"))
                    }
                    if !showsHistoryExportHeader { exportMenu }
                }
                if !aggregateTrips.isEmpty {
                    HStack(spacing: 10) {
                        metric(L10n.text("Distance"), Format.distance(km: totalDistance, decimals: 1, unit: preferences.distanceUnit), "road.lanes")
                        metricColumnDivider
                        metric(L10n.text("Trips"), Format.count(aggregateTrips.count), "car.side")
                        metricColumnDivider
                        metric(L10n.text("Driving"), Format.shortDuration(minutes: Int(drivingTime / 60)), "clock")
                    }
                } else if chargingSessions.isEmpty {
                    Text(L10n.text("No trips were recorded in this period."))
                        .hisType(.body)
                }
                if !chargingSessions.isEmpty && (aggregateTrips.isEmpty || !showsChargingSummary) {
                    HStack(spacing: 10) {
                        metric(L10n.text("Charge Sessions"), Format.count(chargingSessions.count), "bolt")
                        metricColumnDivider
                        metric(L10n.text("Estimated Energy"), Format.energyKwh(energy), "bolt.circle")
                        metricColumnDivider
                        metric(
                            L10n.text("Estimated Cost"),
                            estimatedCost.map { Format.currency($0.amount, symbol: $0.currency) } ?? "–",
                            "creditcard"
                        )
                    }
                    if estimatedCost == nil, !chargingSessions.isEmpty, !hasChargingCostWithUnknownCurrency {
                        footnote("exclamationmark.triangle",
                                 L10n.text("Charging cost spans multiple currencies, so it is not totalled here. See the per-location breakdown below."))
                    }
                }
                // No fail-open `?? Date()`. It read as a real projection of "today", which is the
                // one answer a service date must never invent; a missing date is stated as missing.
                if let serviceProjection, serviceProjection.projectedDate != nil
                    || serviceProjection.projectedOdometerKm != nil {
                    HStack(spacing: 5) {
                        Image(systemName: "wrench.and.screwdriver")
                            .hisType(.caption).foregroundStyle(HisingenTheme.accent)
                        Text(serviceProjection.projectedDate.map {
                            L10n.format("Next service projected around %@",
                                        Format.dateFormatter.string(from: $0))
                        } ?? L10n.text("Next service projection has no date."))
                            .hisType(.micro).foregroundStyle(.secondary)
                        if let odo = serviceProjection.projectedOdometerKm {
                            Text("· " + Format.distance(km: Int(odo.rounded()), unit: preferences.distanceUnit))
                                .hisType(.micro).foregroundStyle(.secondary)
                        }
                        Spacer()
                    }
                    .accessibilityElement(children: .combine)
                }
                if state.powertrain.hasCombustionEngine {
                    let hybrid = HybridCosts.build(months: lifetime.months, fills: lifetime.fuelEntries,
                                                   currency: preferences.currencySymbol)
                    // A car that never plugs in has nothing to put beside its fuel.
                    if hybrid.electricityKwh > 0 { HybridCostSection(preferences: preferences, costs: hybrid) }
                }
                let lifetimePrice = effectiveLifetimePricePerKwh()
                if let use = lifetime.comparableUse, lifetimePrice > 0, !state.powertrain.hasCombustionEngine {
                    PetrolComparisonSection(preferences: preferences, since: use.since, distanceKm: use.distanceKm,
                                            chargingCost: use.energyKwh * lifetimePrice)
                }
                let lifetimeCostPerKm = lifetime.comparableUse.flatMap {
                    HistoryInsights.costPerKm(electricSpend: $0.energyKwh * lifetimePrice,
                                              distanceKm: $0.distanceKm, fuelCost: $0.fuelCost)
                }
                if let costPerKm = lifetimeCostPerKm, lifetimePrice > 0 {
                    let perUnit = preferences.distanceUnit == .kilometers
                        ? costPerKm
                        : costPerKm / UnitConversion.milesPerKilometer
                    HStack(spacing: 5) {
                        Image(systemName: "speedometer")
                            .hisType(.caption).foregroundStyle(HisingenTheme.accent)
                        Text(L10n.format("Lifetime charging cost ≈ %@ per %@",
                                         Format.currency(perUnit, symbol: preferences.currencySymbol, decimals: 3),
                                         preferences.distanceUnit == .kilometers ? "km" : "mi"))
                            .hisType(.micro).foregroundStyle(.secondary)
                        Text(L10n.text("(estimated)")).hisType(.nano).foregroundStyle(.secondary)
                        Spacer()
                    }
                    .accessibilityElement(children: .combine)
                }
            }
        }
    }

    private enum WorkspaceExportFormat {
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
    private func exportThroughWorkspace(_ kind: HistoryWorkspace.ExportKind, name: String,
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
    private func exportTripTracks(scope: HistoryWorkspace.ExportScope) {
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

    var exportMenu: some View {
        Menu {
            Menu(L10n.text("Selected Period (CSV)")) {
                Button(L10n.text("Trips")) {
                    exportThroughWorkspace(.trips, name: "Trips", scope: .selectedPeriod)
                }
                .disabled(aggregateTrips.isEmpty)
                Button(L10n.text("Charging Sessions")) {
                    exportThroughWorkspace(.chargingSessions, name: "Charging-Sessions", scope: .selectedPeriod)
                }
                .disabled(chargingSessions.isEmpty)
            }

            Menu(L10n.text("Full History (CSV)")) {
                Button(L10n.text("Trips")) { exportThroughWorkspace(.trips, name: "Trips") }
                Button(L10n.text("Charging Sessions")) {
                    exportThroughWorkspace(.chargingSessions, name: "Charging-Sessions")
                }
                Button(L10n.text("Battery Health")) { exportThroughWorkspace(.batteryHealth, name: "Battery-Health") }
                Button(L10n.text("Air Quality")) { exportThroughWorkspace(.airQuality, name: "Air-Quality") }
                Button(L10n.text("Telemetry")) { exportThroughWorkspace(.telemetry, name: "Telemetry") }
                Button(L10n.text("Automation Log")) {
                    exportThroughWorkspace(.commandAudits, name: "Automation-Log")
                }
                if state.powertrain.hasCombustionEngine {
                    Button(L10n.text("Fuel Fill-Ups")) { exportThroughWorkspace(.fuelEntries, name: "Fuel") }
                }
                Button(L10n.text("Cabin Climate")) { exportThroughWorkspace(.cabinClimate, name: "Cabin-Climate") }
            }
            Button(L10n.text("Selected Session Samples (CSV)")) {
                exportThroughWorkspace(.sessionSamples, name: "Charging-Samples")
            }
            .disabled(selectedSession == nil || selectedSessionSamples.isEmpty)

            Menu(L10n.text("XLSX Workbook")) {
                Menu(L10n.text("Selected Period")) {
                    Button(L10n.text("Trips")) {
                        exportThroughWorkspace(.trips, name: "Trips", scope: .selectedPeriod, format: .xlsx)
                    }
                    .disabled(aggregateTrips.isEmpty)
                    Button(L10n.text("Charging Sessions")) {
                        exportThroughWorkspace(.chargingSessions, name: "Charging-Sessions",
                                               scope: .selectedPeriod, format: .xlsx)
                    }
                    .disabled(chargingSessions.isEmpty)
                }
                Menu(L10n.text("Full History")) {
                    Button(L10n.text("Trips")) {
                        exportThroughWorkspace(.trips, name: "Trips", format: .xlsx)
                    }
                    Button(L10n.text("Charging Sessions")) {
                        exportThroughWorkspace(.chargingSessions, name: "Charging-Sessions", format: .xlsx)
                    }
                    Button(L10n.text("Battery Health")) {
                        exportThroughWorkspace(.batteryHealth, name: "Battery-Health", format: .xlsx)
                    }
                    Button(L10n.text("Air Quality")) {
                        exportThroughWorkspace(.airQuality, name: "Air-Quality", format: .xlsx)
                    }
                    Button(L10n.text("Telemetry")) {
                        exportThroughWorkspace(.telemetry, name: "Telemetry", format: .xlsx)
                    }
                    Button(L10n.text("Automation Log")) {
                        exportThroughWorkspace(.commandAudits, name: "Automation-Log", format: .xlsx)
                    }
                    if state.powertrain.hasCombustionEngine {
                        Button(L10n.text("Fuel Fill-Ups")) {
                            exportThroughWorkspace(.fuelEntries, name: "Fuel", format: .xlsx)
                        }
                    }
                    Button(L10n.text("Cabin Climate")) {
                        exportThroughWorkspace(.cabinClimate, name: "Cabin-Climate", format: .xlsx)
                    }
                }
                Button(L10n.text("Selected Session Samples (XLSX)")) {
                    exportThroughWorkspace(.sessionSamples, name: "Charging-Samples", format: .xlsx)
                }
                .disabled(selectedSession == nil || selectedSessionSamples.isEmpty)
            }

            Menu(L10n.text("GPX Tracks")) {
                Button(L10n.text("Selected Period")) {
                    exportTripTracks(scope: .selectedPeriod)
                }
                .disabled(aggregateTrips.isEmpty)
                Button(L10n.text("Full History")) {
                    exportTripTracks(scope: .fullHistory)
                }
            }
            Button(L10n.text("Selected Session Prices (CSV)")) {
                guard let series = selectedSessionPrices else { return }
                exportCSV(series.csv(currency: series.currency ?? ""), name: "Charging-Prices")
            }
            .disabled(selectedSession == nil || selectedSessionPrices == nil || loadedSessionPricesID != selectedSession?.id)
            Button(L10n.text("Recent Completed Charging Sessions (JSON)")) {
                Task { await exportRecentChargingSessions() }
            }
            Button(L10n.text("Full Backup (JSON)")) {
                let includeCoordinates = preferences.persistLocationHistory
                Task {
                    guard let data = await history.exportBackupJSON(includeCoordinates: includeCoordinates) else {
                        exportError = L10n.text("The backup could not be created.")
                        return
                    }
                    exportJSON(data, name: "Full-Backup")
                }
            }
            .disabled(storeUnreadable)
            Divider()
            Button(L10n.text("Copy Summary")) {
                HistoryExport.copyToClipboard(historySummaryText)
                NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
                exportNotice = L10n.text("Summary copied")
                Task { @MainActor in
                    try? await Task.sleep(for: .seconds(2))
                    exportNotice = nil
                }
            }
            Button(L10n.text("Print / Save as PDF…")) {
                HistoryExport.printText(historySummaryText,
                                        jobTitle: "Hisingen History \(state.identity.vin.suffix(6))")
            }
        } label: {
            Label(L10n.text("Export"), systemImage: "square.and.arrow.up")
                .hisType(.caption, weight: .medium)
        }
        .menuStyle(.borderlessButton)
        .hisCaptionLeading()
        .fixedSize(horizontal: false, vertical: true)
        .help(L10n.text("Export history data"))
        .accessibilityLabel(L10n.text("Export history data"))
        .disabled(storeUnreadable || isLoading)
    }

    private func exportRecentChargingSessions() async {
        let vin = state.identity.vin
        let sessions = await history.persistentChargingSessions(vin: vin, state: state)
        guard !sessions.isEmpty else {
            exportError = L10n.text("No completed charging sessions have been recorded.")
            return
        }
        ChargingHistoryExport.saveJSON(sessions: sessions, vin: vin)
    }

    /// One overview reading: a value over its label, typography on the panel glass. The old
    /// tile drew a filled rounded rectangle, which is a card by any definition and the one
    /// surface the 2026 grammar retired; the columns separate on hairlines instead.
    func metric(_ title: String, _ value: String, _ symbol: String) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Image(systemName: symbol).hisType(.caption).foregroundStyle(HisingenTheme.accent)
            Text(value)
                .hisType(.body, weight: .bold, design: .rounded).lineLimit(1)
                .minimumScaleFactor(0.9)
                .monospacedDigit()
                .hisTelemetryValue(value, reduceMotion: reduceMotion)
            Text(title).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(title): \(value)")
    }

    /// The hairline that separates metric columns now that no column carries a fill.
    var metricColumnDivider: some View {
        Divider()
            .opacity(HisingenTheme.dividerOpacity)
            .frame(maxHeight: 30)
    }

    // MARK: - Month / year comparison

    var monthComparisonCard: some View {
        let thisMonth = snapshot.thisMonth
        let lastMonth = snapshot.lastMonth
        let thisYear = snapshot.thisYear
        let lastYear = snapshot.lastYear
        let hasMonth = thisMonth.distanceKm > 0 || thisMonth.energyKwh > 0 || lastMonth.distanceKm > 0 || lastMonth.energyKwh > 0
        let years = lifetime.years
        guard hasMonth || years.count > 1 else { return AnyView(EmptyView()) }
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
                        comparisonMetric(L10n.text("Consumption"),
                                         preferences.energyConsumptionUnit.format(kwhPer100Km: thisConsumption),
                                         lastMonth.averageConsumption.flatMap { delta(thisConsumption, $0) },
                                         higherIsBetter: false)
                    }
                }
                Text(L10n.text("Compares the elapsed part of this month against the same number of days last month."))
                    .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                monthProjectionText
                if lastYear.distanceKm > 0 || lastYear.energyKwh > 0 {
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    HStack(spacing: 10) {
                        Text(L10n.text("Year to date")).hisType(.micro, weight: .semibold).foregroundStyle(.secondary)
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

    /// One row per calendar year. Years older than the detailed history come from its monthly totals.
    private func yearTotalsTable(_ years: [VehicleHistoryLedger.YearTotals]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Divider().opacity(HisingenTheme.dividerOpacity)
            Text(L10n.text("By year")).hisType(.micro, weight: .semibold).foregroundStyle(.secondary)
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

    func delta(_ current: Double, _ previous: Double) -> Double? {
        guard previous > 0 else { return nil }
        return (current - previous) / previous * 100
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
            Text(title).hisType(.nano).foregroundStyle(.secondary)
            Text(Format.signedPercent(delta))
                .hisType(.nano, weight: .semibold)
                .foregroundStyle(.secondary)
                .hisTelemetryValue(delta, reduceMotion: reduceMotion)
        }
        .padding(.horizontal, 5).padding(.vertical, 2)
        .background(HisingenTheme.chipFill, in: RoundedRectangle(cornerRadius: 0))
    }

    // MARK: - Emissions

    var emissionsCard: AnyView {
        let electricKm = HistoryInsights.distanceCovered(from: odometerPoints)
            ?? trips.reduce(0) { $0 + $1.distanceKm }
        let consumption = HistoryInsights.averageEfficiency(of: efficiencyPoints)
        // Battery-only: on a plug-in hybrid the odometer span mixes electric and engine
        // kilometres, so an "avoided" figure that treats all of it as electric would be
        // misleading.
        guard state.powertrain.hasElectricRange, !state.powertrain.hasCombustionEngine,
              electricKm > 5,
              let consumption,
              let comparison = HistoryInsights.emissionsComparison(
                electricKm: electricKm,
                consumptionKwhPer100Km: consumption,
                gridGramsCO2PerKwh: preferences.gridCarbonIntensityGramsPerKwh)
        else { return AnyView(EmptyView()) }
        return AnyView(HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "leaf", title: L10n.text("Emissions vs Petrol"), color: HisingenTheme.semanticGood)
                HStack(spacing: 12) {
                    curveStat(L10n.text("CO₂ Avoided"), Format.massKg(comparison.avoidedKgCO2))
                    curveStat(L10n.text("EV Generation"), Format.massKg(comparison.electricKgCO2))
                    curveStat(L10n.text("Petrol Equivalent"), Format.massKg(comparison.petrolKgCO2))
                }
                Text(L10n.format("Indicative only: assumes %@ g CO₂/kWh grid intensity and a %@ g CO₂/km petrol car, well-to-wheel. Set the grid figure in Settings → General → Grid Carbon Intensity.",
                                 Format.count(Int(preferences.gridCarbonIntensityGramsPerKwh)),
                                 Format.count(Int(HistoryInsights.petrolCarGramsCO2PerKm))))
                    .hisType(.micro).foregroundStyle(.secondary)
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
        lines.append("\(L10n.text("Range")): \(period.rawValue)")
        if let range = activeRange {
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
