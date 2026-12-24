import AppKit
import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – trip cards: the hour-of-day histogram, distance over time, and
// the detected-trip list with expandable per-trip detail.

extension HistoryDashboardView {
    // MARK: - Driving patterns

    var drivingPatternsCard: AnyView {
        let hours = tripPresentation.hours
        let split = tripPresentation.weekdayWeekend
        guard aggregateTrips.observed.count >= 4 else {
            return AnyView(HistoryCardSurface {
                HisingenEmptyState(
                    symbol: "clock.arrow.circlepath",
                    title: L10n.text("Driving patterns need more trips"),
                    message: L10n.text("This section appears after four recorded trips in the selected period.")
                )
            })
        }
        return AnyView(HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "clock.arrow.circlepath", title: L10n.text("Driving Patterns"), color: HisingenTheme.semanticActive)
                ChartSwitcher(.drivingPatterns) {
                    Chart(hours) { bucket in
                        BarMark(
                            x: .value(L10n.text("Hour"), bucket.hour),
                            y: .value(L10n.text("Trips"), bucket.tripCount)
                        )
                        .foregroundStyle(HisingenTheme.chartInfo)
                    }
                    // Half a bar of room each side, so the midnight and 23:00 bars are not cut in half.
                    .chartXScale(domain: -0.5...23.5)
                    .chartXAxis {
                        AxisMarks(values: [0, 6, 12, 18, 23]) { tick in
                            AxisGridLine().foregroundStyle(HisingenTheme.hairline)
                            AxisTick().foregroundStyle(HisingenTheme.hairline)
                            if let hour = tick.as(Int.self) {
                                AxisValueLabel(anchor: hour == 0 ? .topLeading : hour == 23 ? .topTrailing : .top,
                                               collisionResolution: .greedy) {
                                    Text(Format.clockTime(hour: hour))
                                        .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                                        .fixedSize()
                                }
                            }
                        }
                    }
                    .historyYAxis(L10n.text("Trips"))
                    .frame(height: chartHeight * 0.7)
                    .accessibilityLabel(L10n.text("Departures by hour of day chart"))
                    .accessibilityValue(chartAccessibilityValue(points: hours.map { Double($0.tripCount) }))
                    .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
                        title: L10n.text("Departures by hour of day chart"),
                        xLabel: L10n.text("Hour"),
                        yLabel: L10n.text("Trips"),
                        series: [.init(name: L10n.text("Trips"),
                                       points: hours.map { (Double($0.hour), Double($0.tripCount)) })],
                        xFormat: { Format.clockTime(hour: Int($0.rounded())) },
                        yFormat: { String(format: "%d", locale: L10n.displayLocale, Int($0.rounded())) }
                    ))
                    .hisAnimation(Motion.progress, value: periodDataKey)
                } alternative: { view in
                    drivingPatternsAlternative(view)
                }
                HStack(spacing: 12) {
                    curveStat(L10n.text("Weekday / day"),
                              Format.distance(km: split.weekdayKmPerDay, decimals: 1, unit: preferences.distanceUnit))
                    curveStat(L10n.text("Weekend / day"),
                              Format.distance(km: split.weekendKmPerDay, decimals: 1, unit: preferences.distanceUnit))
                    if let busiest = hours.max(by: { $0.tripCount < $1.tripCount }), busiest.tripCount > 0 {
                        curveStat(L10n.text("Busiest hour"), Format.clockTime(hour: busiest.hour))
                    }
                }
                dataConfidenceNote(for: aggregateTrips.map(\.startedAt))
            }
        })
    }

    // MARK: - Trips

    var mileageReports: [MonthlyMileageReport] {
        tripPresentation.mileageReports
    }

    /// On Reports this card follows the month of the period report above it, so one control moves both.
    private var followsPeriodReport: Bool { usesPages && draws(.historyReports) }

    var selectedMileageReport: MonthlyMileageReport? {
        let chosen = mileageReportMonthStart.flatMap { month in mileageReports.first { $0.monthStart == month } }
        return followsPeriodReport && mileageReportMonthStart != nil ? chosen : chosen ?? mileageReports.first
    }

    private func monthTitle(_ month: Date) -> String {
        month.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale))
    }

    var monthlyMileageReportCard: some View {
        let report = selectedMileageReport
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    HistorySectionHeading(symbol: "calendar.badge.checkmark", title: L10n.text("Monthly Mileage Report"), color: HisingenTheme.chartInfo)
                    Spacer()
                    if followsPeriodReport {
                        Text(monthTitle(mileageReportMonthStart ?? report?.monthStart ?? Date()))
                            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    } else if let report {
                        Menu(monthTitle(report.monthStart)) {
                            ForEach(mileageReports) { month in
                                Button(monthTitle(month.monthStart)) { mileageReportMonthStart = month.monthStart }
                            }
                        }
                        .menuStyle(.borderlessButton)
                        .hisType(.label, weight: .medium)
                        .fixedSize()
                    }
                }
                if let report {
                    mileageRow(L10n.text("Business"), trips: report.businessTrips, km: report.businessKm)
                    mileageRow(L10n.text("Private"), trips: report.privateTrips, km: report.privateKm)
                    mileageRow(L10n.text("Unclassified"), trips: report.unclassifiedTrips, km: report.unclassifiedKm)
                    PanelRule()
                    mileageRow(L10n.text("Total"), trips: report.totalTrips, km: report.totalKm, isTotal: true)
                } else {
                    Text(L10n.text("No trips in this month."))
                        .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                }
                HStack(spacing: 8) {
                    Button(L10n.text("Mileage Log…")) { showMileageLog = true }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                    Menu(L10n.text("Export…")) {
                        if let report {
                            Button(L10n.text("Export Selected Month")) {
                                exportCSV(
                                    MonthlyMileageReport.csv(reports: [report], vin: state.identity.vin),
                                    name: "mileage-\(report.monthStart.formatted(.dateTime.year().month(.twoDigits)))"
                                )
                            }
                        }
                        Button(L10n.text("Export All Months")) {
                            exportCSV(
                                MonthlyMileageReport.csv(reports: mileageReports, vin: state.identity.vin),
                                name: "monthly-mileage"
                            )
                        }
                    }
                    .menuStyle(.borderlessButton)
                    .hisType(.label, weight: .medium)
                    .fixedSize()
                }
            }
        }
    }

    private func mileageRow(_ title: String, trips: Int, km: Double, isTotal: Bool = false) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(title).foregroundStyle(isTotal ? HisingenTheme.ink : HisingenTheme.inkMuted)
            Spacer(minLength: 8)
            Text(L10n.format("%d trips", trips)).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            Text(Format.distance(km: km, decimals: 1, unit: preferences.distanceUnit))
                .foregroundStyle(HisingenTheme.ink)
                .frame(minWidth: 84, alignment: .trailing)
        }
        .hisType(.body, weight: isTotal ? .semibold : .regular)
        .monospacedDigit()
        .accessibilityElement(children: .combine)
    }

    var distanceChartCard: some View {
        // The search box filters the trip list only; this card describes the period.
        let trips = aggregateTrips
        let longest = HistoryInsights.longestTrip(from: trips)
        let correlation = HistoryInsights.temperatureConsumptionCorrelation(from: trips)
        let weekly = HistoryInsights.weeklyDistance(from: trips)
        let daily = HistoryInsights.dailyDistance(from: trips)
        let bestDay = daily.max { $0.distanceKm < $1.distanceKm }
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "chart.bar", title: L10n.text("Distance Over Time"), color: HisingenTheme.semanticActive)
                ChartSwitcher(.distance) {
                    // Past about six weeks a daily bar is under a few points wide, so the weekly
                    // total takes over rather than drawing both resolutions of the same trips.
                    if daily.count > 45, weekly.count >= 2 {
                        HistoryScrubChart(items: weekly, date: { $0.week }, ruleUnit: .weekOfYear,
                                          callout: { "\(Format.dateFormatter.string(from: $0.week)) · \(Format.distance(km: $0.distanceKm, decimals: 0, unit: preferences.distanceUnit))" },
                                          value: { $0.distanceKm }, source: L10n.text("Calculated from recorded trips"), spacing: .every(604_800)) {
                            ForEach(weekly) { bucket in
                                BarMark(
                                    x: .value(L10n.text("Week"), bucket.week, unit: .weekOfYear),
                                    y: .value(L10n.text("Distance"), preferences.distanceUnit.convert(km: bucket.distanceKm))
                                )
                                .foregroundStyle(HisingenTheme.chartInfo)
                            }
                        }
                        .historyTimeAxis(spanning: weekly.map(\.week))
                        .historyYAxis(preferences.distanceUnit.suffix)
                        .frame(height: chartHeight * 1.35)
                        .accessibilityLabel(L10n.text("Weekly distance chart"))
                        .accessibilityValue(chartAccessibilityValue(points: weekly.map { preferences.distanceUnit.convert(km: $0.distanceKm) }))
                        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                            title: L10n.text("Weekly distance chart"), yLabel: preferences.distanceUnit.suffix,
                            points: weekly.map { ($0.week, preferences.distanceUnit.convert(km: $0.distanceKm)) }))
                        .hisAnimation(Motion.progress, value: periodDataKey)
                    } else {
                        HistoryScrubChart(items: daily, date: { $0.day }, ruleUnit: .day,
                                          callout: { "\(Format.dateFormatter.string(from: $0.day)) · \(Format.distance(km: $0.distanceKm, decimals: 1, unit: preferences.distanceUnit))" },
                                          value: { $0.distanceKm }, source: L10n.text("Calculated from recorded trips"), spacing: .every(86_400)) {
                            ForEach(daily) { day in
                                BarMark(
                                    x: .value(L10n.text("Date"), day.day, unit: .day),
                                    y: .value(L10n.text("Distance"), preferences.distanceUnit.convert(km: day.distanceKm)),
                                    width: .ratio(0.65)
                                )
                                .foregroundStyle(HisingenTheme.chartInfo)
                            }
                        }
                        .historyTimeAxis(spanning: daily.map(\.day))
                        .historyYAxis(preferences.distanceUnit.suffix)
                        .frame(height: chartHeight * 1.35)
                        .accessibilityLabel(L10n.text("Trip distance history chart"))
                        .accessibilityValue(chartAccessibilityValue(
                            points: daily.map { preferences.distanceUnit.convert(km: $0.distanceKm) }
                        ))
                        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                            title: L10n.text("Distance Over Time"),
                            yLabel: preferences.distanceUnit.suffix,
                            points: daily.map { ($0.day, preferences.distanceUnit.convert(km: $0.distanceKm)) }
                        ))
                        .hisAnimation(Motion.progress, value: periodDataKey)
                    }
                } alternative: { view in
                    distanceAlternative(view, daily: daily)
                }
                if let longest {
                    HStack(spacing: 12) {
                        curveStat(L10n.text("Longest Trip"), Format.distance(km: longest.distanceKm, decimals: 1, unit: preferences.distanceUnit))
                        if let speed = HistoryInsights.averageSpeedKmh(longest) {
                            curveStat(L10n.text("Longest Trip Avg Speed"), Format.speed(kmH: Int(speed.rounded()), unit: preferences.distanceUnit))
                        }
                        if let bestDay {
                            curveStat(L10n.text("Best Day"), Format.distance(km: bestDay.distanceKm, decimals: 1, unit: preferences.distanceUnit))
                        }
                    }
                }
                if let slope = HistoryInsights.temperatureConsumptionSlope(from: trips) {
                    Text(L10n.format("Cold raises consumption by about %@ per 10 °C, across %d trips.",
                                     Format.percent(slope.percentPer10DegreesColder, decimals: 0),
                                     slope.observationCount))
                        .hisType(.label).foregroundStyle(.secondary)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                } else if let correlation, correlation < -0.2 {
                    Text(L10n.text("Colder trips consume more: consumption rises as ambient temperature drops."))
                        .hisType(.label).foregroundStyle(.secondary)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                }
                consumptionAlertNotice
                temperatureConsumptionSection(trips: trips)
                dataConfidenceNote(for: aggregateTrips.map(\.endedAt))
            }
        }
    }

    @ViewBuilder
    var consumptionAlertNotice: some View {
        if let alert = ConsumptionAlert.evaluate(snapshot.reportTrips) {
            Text(L10n.format("Your last %d trips used %@ more energy than %d earlier trips at similar temperatures (%@ against %@). Hisingen does not know why.",
                             alert.recentTripCount, Format.percent(alert.percentAbove, decimals: 0), alert.earlierTripCount,
                             Format.energyConsumption(kwhPer100Km: alert.recentKwhPer100Km, unit: preferences.energyConsumptionUnit),
                             Format.energyConsumption(kwhPer100Km: alert.earlierKwhPer100Km, unit: preferences.energyConsumptionUnit)))
                .hisType(.caption, weight: .semibold)
                .foregroundStyle(HisingenTheme.semanticWarning)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    var tripListCard: some View {
        HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    HistorySectionHeading(symbol: "point.topleft.down.to.point.bottomright.curvepath", title: L10n.text("Trips"), color: HisingenTheme.chartPositive)
                    Spacer()
                    Button { tripEntry = .add } label: {
                        Label(L10n.text("Add Trip"), systemImage: "plus").hisType(.label, weight: .medium)
                    }
                    .buttonStyle(.pressable)
                    Menu {
                        Picker(L10n.text("Sort"), selection: $tripSort) {
                            ForEach(TripSort.allCases) { Text(L10n.text($0.rawValue)).tag($0) }
                        }
                        .pickerStyle(.inline)
                        Section(L10n.format("Classify %d unclassified trips", unclassifiedShownTrips.count)) {
                            ForEach(TripPurpose.allCases) { purpose in
                                Button(purpose.displayName) { classifyShownTrips(as: purpose) }
                            }
                        }
                        .disabled(unclassifiedShownTrips.isEmpty)
                        Button(L10n.text("Trip Rules…")) { showLogSetup = true }
                    } label: {
                        Label(L10n.text(tripSort.rawValue), systemImage: "arrow.up.arrow.down")
                            .hisType(.label, weight: .medium)
                    }
                    .menuStyle(.borderlessButton)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                }
                if snapshot.trips.count > 8 {
                    searchField(L10n.text("Search trips by date, place, purpose or note"), text: $tripSearchText,
                                count: trips.count, total: snapshot.trips.count)
                }
                bulkClassificationRow
                PaginatedSection(items: trips, pageSize: preferences.historyPageSize(for: .historyTrips),
                                 resetKeys: [tripFilterText, periodScopeKey],
                                 newerHelp: L10n.text("Show newer trips"),
                                 olderHelp: L10n.text("Show older trips"),
                                 emptyMessage: L10n.text("No matching trips")) { visible, footer in
                    ForEach(visible) { trip in
                        tripRow(trip)
                        if trip.id != visible.last?.id { Divider().opacity(HisingenTheme.dividerOpacity) }
                    }
                    footer
                }
                .hisAnimation(Motion.cardChange, value: tripListKey)
                hiddenTripsSection
                Text(L10n.text("Trips are inferred from consecutive odometer or trip-meter changes. They are not a provider trip log and may combine journeys when telemetry is sparse."))
                    .hisType(.label).foregroundStyle(.secondary)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    /// Hidden trips stay in the local ledger – hiding only filters them from the detected
    /// list, so every hide stays reversible here.
    var hiddenTrips: [TripHistoryEntry] {
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs)
        return hiddenTripRows.filter { hidden.contains($0.id) }
    }

    /// Identity of the filtered + sorted trip list: a sort switch or filter edit reorders
    /// rows, so the list animates the shuffle instead of snapping. Count + endpoints keep
    /// the key cheap on capped (≤3 000 row) lists.
    var tripListKey: String {
        "\(tripSort.rawValue)_\(trips.count)_\(trips.first?.id ?? "")_\(trips.last?.id ?? "")"
    }

    /// Identity of the hidden-trip rows: a restore removes one, so the section animates
    /// the row removal.
    var hiddenTripsKey: String {
        let trips = hiddenTrips
        return "\(trips.count)_\(trips.first?.id ?? "")_\(trips.last?.id ?? "")"
    }

    @ViewBuilder
    var hiddenTripsSection: some View {
        let trips = hiddenTrips
        if !trips.isEmpty {
            DisclosureGroup(isExpanded: $showHiddenTrips) {
                ForEach(trips) { trip in
                    HStack(spacing: 8) {
                        Image(systemName: "eye.slash")
                            .hisType(.caption, weight: .semibold)
                            .foregroundStyle(.tertiary)
                            .accessibilityHidden(true)
                        Text(Format.dateTimeFormatter.string(from: trip.endedAt))
                            .hisType(.caption)
                        Spacer()
                        Text(Format.distance(km: trip.distanceKm, decimals: 1, unit: preferences.distanceUnit))
                            .hisType(.caption, weight: .semibold, design: .rounded)
                            .monospacedDigit()
                        Button {
                            preferences.setTripHidden(false, id: trip.id, for: state.identity.vin)
                            restoredTripIDs.insert(trip.id)
                            expandedTripIDs.remove(trip.id)
                        } label: {
                            Label(L10n.text("Restore"), systemImage: "arrow.uturn.backward")
                                .hisType(.label)
                        }
                        .buttonStyle(.pressable)
                        .accessibilityLabel(L10n.text("Restore this hidden trip to the detected list."))
                        .help(L10n.text("Restore this hidden trip to the detected list."))
                    }
                    .contextMenu {
                        Button {
                            preferences.setTripHidden(false, id: trip.id, for: state.identity.vin)
                            restoredTripIDs.insert(trip.id)
                            expandedTripIDs.remove(trip.id)
                        } label: {
                            Label(L10n.text("Restore"), systemImage: "arrow.uturn.backward")
                        }
                    }
                    .padding(.vertical, 2)
                }
            } label: {
                Label(L10n.format("Hidden trips (%d)", trips.count),
                      systemImage: "eye.slash")
                    .hisType(.label, weight: .medium)
                    .foregroundStyle(.secondary)
            }
            .disclosureGroupStyle(WholeRowDisclosureStyle())
            .hisAnimation(Motion.cardChange, value: hiddenTripsKey)
            .accessibilityHint(L10n.text("Trips you hid from the detected list. Restoring puts them back."))
        }
    }

    @ViewBuilder
    func tripRow(_ trip: TripHistoryEntry, inTimeline: Bool = false) -> some View {
        let expanded = expandedTripIDs.contains(trip.id)
        VStack(alignment: .leading, spacing: 6) {
            Button {
                if expanded { expandedTripIDs.remove(trip.id) } else { expandedTripIDs.insert(trip.id) }
            } label: {
                HStack(spacing: 8) {
                    if inTimeline {
                        HisSymbol("car.side")
                            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                            .frame(width: 16)
                            .accessibilityHidden(true)
                    }
                    if !inTimeline { tripChevron(expanded: expanded) }
                    VStack(alignment: .leading, spacing: 2) {
                        HStack(spacing: 6) {
                            Text(tripTimeText(trip, inTimeline: inTimeline))
                                .hisType(.body, weight: .medium)
                                .foregroundStyle(HisingenTheme.ink)
                                .monospacedDigit()
                            // After the time here, so drives, charges and commands share one text edge.
                            if inTimeline { tripChevron(expanded: expanded) }
                            if let purpose = snapshot.tripPurposes[trip.id] {
                                Text(purpose.displayName).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                            }
                        }
                        if !preferences.privacyRedactionEnabled, let route = tripEnds(trip).route {
                            Text(route).hisType(.label).foregroundStyle(HisingenTheme.ink).lineLimit(1)
                        }
                        Text(tripFacts(trip).joined(separator: " · "))
                            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    Spacer(minLength: 8)
                    VStack(alignment: .trailing, spacing: 2) {
                        Text(Format.distance(km: trip.distanceKm, decimals: 1, unit: preferences.distanceUnit))
                            .hisType(.body, weight: .semibold)
                        if let cost = tripCostText(trip) {
                            Text(cost).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                    .monospacedDigit()
                    .fixedSize()
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.pressable)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(tripRowAccessibilityLabel(trip))
            .accessibilityHint(expanded ? L10n.text("Collapse trip details") : L10n.text("Expand trip details"))

            if expanded {
                VStack(alignment: .leading, spacing: 5) {
                    KVRow(L10n.text("Started"), Format.dateTimeFormatter.string(from: trip.startedAt), symbol: "flag")
                    KVRow(L10n.text("Ended"), Format.dateTimeFormatter.string(from: trip.endedAt), symbol: "flag.checkered")
                    if trip.isLogged {
                        KVRow(L10n.text("Source"), L10n.text("Added by you"), symbol: "square.and.pencil")
                    }
                    if !preferences.privacyRedactionEnabled {
                        if let from = tripEnds(trip).start {
                            KVRow(L10n.text("From"), from, symbol: "mappin")
                        }
                        if let to = tripEnds(trip).end {
                            KVRow(L10n.text("To"), to, symbol: "mappin.circle")
                        }
                    }
                    if let details = tripDetails[trip.id] {
                        if !details.note.isEmpty { KVRow(L10n.text("Reason for the trip"), details.note, symbol: "text.quote") }
                    }
                    TripExtrasRow(history: history, vin: trip.vin, tripID: trip.id, tripDate: trip.endedAt,
                                  onChange: {
                                      snapshot.tripExtras = history.database.tripExtras(for: trip.vin)
                                      reportMemory.invalidate()
                                  })
                    if let mark = snapshot.tripMarks[trip.id] {
                        KVRow(L10n.text("Corrected by you"),
                              mark.kind == .split ? L10n.text("Split") : L10n.text("Joined"), symbol: "scissors")
                        ForEach(mark.gaps, id: \.start) { gap in
                            Text(TripCorrectionSheet.describe(gap, unit: preferences.distanceUnit))
                                .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    namePlaceButtons(trip)
                    if !trip.isLogged {
                        Button { correctingTrip = trip } label: {
                            Label(L10n.text("Split or Join…"), systemImage: "scissors").hisType(.label)
                        }
                        .buttonStyle(.pressable)
                    }
                    TripMapView(data: TripMapData(trip: trip, records: snapshot.telemetryRecords))
                    HStack(spacing: 8) {
                        tripPurposeButton(.privateTrip, trip: trip)
                        tripPurposeButton(.business, trip: trip)
                        if snapshot.tripPurposes[trip.id] != nil {
                            Button {
                                setPurpose(nil, for: trip)
                            } label: {
                                Image(systemName: "xmark.circle")
                            }
                            .buttonStyle(.pressable)
                            .help(L10n.text("Clear trip classification"))
                            .accessibilityLabel(L10n.text("Clear trip classification"))
                        }
                        if let lat = trip.startLatitude, let lon = trip.startLongitude {
                            Button { openMap(latitude: lat, longitude: lon) } label: {
                                Label(L10n.text("Start"), systemImage: "mappin")
                                    .hisType(.label)
                            }
                            .buttonStyle(.pressable)
                            .accessibilityLabel(L10n.text("Open trip start in Apple Maps"))
                        }
                        if let lat = trip.endLatitude, let lon = trip.endLongitude {
                            Button { openMap(latitude: lat, longitude: lon) } label: {
                                Label(L10n.text("End"), systemImage: "mappin.circle")
                                    .hisType(.label)
                            }
                            .buttonStyle(.pressable)
                            .accessibilityLabel(L10n.text("Open trip endpoint in Apple Maps"))
                        }
                        if let sLat = trip.startLatitude, let sLon = trip.startLongitude,
                           let eLat = trip.endLatitude, let eLon = trip.endLongitude {
                            Button { openRoute(fromLat: sLat, fromLon: sLon, toLat: eLat, toLon: eLon) } label: {
                                Label(L10n.text("Directions"), systemImage: "arrow.triangle.turn.up.right.diamond")
                                    .hisType(.label)
                            }
                            .buttonStyle(.pressable)
                            .help(L10n.text("Suggested directions in Apple Maps, not the road driven"))
                            .accessibilityLabel(L10n.text("Suggested directions in Apple Maps, not the road driven"))
                        }
                        Spacer()
                        Button { tripEntry = .edit(trip) } label: {
                            Label(L10n.text("Details"), systemImage: "square.and.pencil").hisType(.label)
                        }
                        .buttonStyle(.pressable)
                        .help(L10n.text("Add places and a reason to this trip"))
                        Button(role: .destructive) {
                            preferences.setTripHidden(true, id: trip.id, for: state.identity.vin)
                            expandedTripIDs.remove(trip.id)
                        } label: {
                            Label(L10n.text("Hide"), systemImage: "eye.slash").hisType(.label)
                        }
                        .buttonStyle(.pressable)
                        .help(L10n.text("Hide this trip if segmentation combined or invented it"))
                    }
                    if let edit = failedTripEdit, edit.vin == trip.vin, edit.id == trip.id {
                        HStack {
                            Text(L10n.text("The entry could not be saved."))
                                .hisType(.label)
                                .fixedSize(horizontal: false, vertical: true)
                            Button(L10n.text("Retry")) { setPurpose(edit.purpose, for: trip) }
                                .buttonStyle(.hisSecondary(HisingenTheme.inkMuted))
                                .controlSize(.small)
                        }
                    }
                }
                .padding(.leading, 16)
                .transition(.hisDrop)
            }
        }
        .padding(.vertical, 1)
        .hisAnimation(Motion.layout, value: expanded)
        .contextMenu {
            Button { tripEntry = .edit(trip) } label: {
                Label(L10n.text("Trip Details"), systemImage: "square.and.pencil")
            }
            if !trip.isLogged {
                Button { correctingTrip = trip } label: {
                    Label(L10n.text("Split or Join…"), systemImage: "scissors")
                }
            }
            if !preferences.privacyRedactionEnabled {
                if let latitude = trip.startLatitude, let longitude = trip.startLongitude {
                    Button(L10n.text("Name Start Place…")) {
                        placesRequest = PlacesSheet.Request(latitude: latitude, longitude: longitude)
                    }
                }
                if let latitude = trip.endLatitude, let longitude = trip.endLongitude {
                    Button(L10n.text("Name End Place…")) {
                        placesRequest = PlacesSheet.Request(latitude: latitude, longitude: longitude)
                    }
                }
            }
            Button {
                preferences.setTripHidden(true, id: trip.id, for: state.identity.vin)
                expandedTripIDs.remove(trip.id)
            } label: {
                Label(L10n.text("Hide"), systemImage: "eye.slash")
            }
            if let sLat = trip.startLatitude, let sLon = trip.startLongitude,
               let eLat = trip.endLatitude, let eLon = trip.endLongitude {
                Button { openRoute(fromLat: sLat, fromLon: sLon, toLat: eLat, toLon: eLon) } label: {
                    Label(L10n.text("Directions"), systemImage: "arrow.triangle.turn.up.right.diamond")
                }
            }
        }
    }

    func tripPurposeButton(_ purpose: TripPurpose, trip: TripHistoryEntry) -> some View {
        let selected = snapshot.tripPurposes[trip.id] == purpose
        return Button {
            setPurpose(purpose, for: trip)
        } label: {
            Label(purpose.displayName,
                  systemImage: purpose == .business ? "briefcase" : "person")
                .hisType(.label, weight: selected ? .semibold : .regular)
        }
        .buttonStyle(.hisSecondary(selected ? (purpose == .business ? HisingenTheme.semanticActive : HisingenTheme.semanticGood) : HisingenTheme.inkMuted))
        .controlSize(.mini)
        .hisAnimation(Motion.selection, value: selected)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    /// "07:42–08:15" under a day heading, with the date in front of it everywhere else.
    func tripTimeText(_ trip: TripHistoryEntry, inTimeline: Bool) -> String {
        let calendar = Calendar.current
        let sameDay = calendar.isDate(trip.startedAt, inSameDayAs: trip.endedAt)
        if inTimeline, sameDay || trip.isReconciledGap {
            return sameDay ? "\(Format.shortTime(date: trip.startedAt))–\(Format.shortTime(date: trip.endedAt))"
                : L10n.format("Since %@", Format.dateTimeFormatter.string(from: trip.startedAt))
        }
        let start = Format.dateTimeFormatter.string(from: trip.startedAt)
        return "\(start)–\(sameDay ? Format.shortTime(date: trip.endedAt) : Format.dateTimeFormatter.string(from: trip.endedAt))"
    }

    func tripFacts(_ trip: TripHistoryEntry) -> [String] {
        var facts = [trip.isReconciledGap ? L10n.text("Driven while nothing was recorded")
                     : Format.shortDuration(minutes: max(1, Int(trip.duration / 60)))]
        if let speed = HistoryInsights.averageSpeedKmh(trip) {
            facts.append(Format.speed(kmH: Int(speed.rounded()), unit: preferences.distanceUnit))
        }
        if let temperature = trip.ambientTemperatureCelsius {
            facts.append(Format.temperature(celsius: temperature, unit: preferences.temperatureUnit))
        }
        if let consumption = trip.averageConsumption, let energy = tripEnergyKwh(trip) {
            let sign = trip.consumptionIsEstimated ? "≈ " : ""
            facts.append(sign + Format.energyConsumption(kwhPer100Km: consumption, unit: preferences.energyConsumptionUnit))
            facts.append(sign + Format.energyKwh(energy))
        }
        return facts
    }

    /// Rotating glyph (WholeRowDisclosureStyle treatment) instead of a hard swap between
    /// chevron.right and chevron.down.
    private func tripChevron(expanded: Bool) -> some View {
        Image(systemName: "chevron.right")
            .hisType(.caption, weight: .semibold).foregroundStyle(.tertiary)
            .rotationEffect(.degrees(expanded ? 90 : 0))
            .hisAnimation(Motion.interaction, value: expanded)
    }

    func tripRowAccessibilityLabel(_ trip: TripHistoryEntry) -> String {
        var parts = [
            tripTimeText(trip, inTimeline: false),
            Format.distance(km: trip.distanceKm, decimals: 1, unit: preferences.distanceUnit)
        ]
        if !preferences.privacyRedactionEnabled, let route = tripEnds(trip).route { parts.append(route) }
        parts += tripFacts(trip)
        if let cost = tripCostText(trip) { parts.append(cost) }
        if let purpose = snapshot.tripPurposes[trip.id] { parts.append(purpose.displayName) }
        return parts.joined(separator: ", ")
    }

    func openMap(latitude: Double, longitude: Double) {
        guard let url = MapLinks.appleMapsPin(latitude: latitude, longitude: longitude) else { return }
        NSWorkspace.shared.open(url)
    }

    func openRoute(fromLat: Double, fromLon: Double, toLat: Double, toLon: Double) {
        guard let url = MapLinks.appleMapsDirections(fromLatitude: fromLat, fromLongitude: fromLon,
                                                     toLatitude: toLat, toLongitude: toLon) else { return }
        NSWorkspace.shared.open(url)
    }
}
