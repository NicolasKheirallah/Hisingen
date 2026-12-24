import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – sections that draw what the app already stored but the Log never
// showed: battery level and parked drain, what charging saved, consumption against temperature,
// where the energy went, how much of the time Hisingen was actually recording, and the figures
// that look ahead. Each one draws only when its data exists, so a car without it shows nothing.

extension HistoryDashboardView {
    // MARK: - Battery level and parked drain

    @ViewBuilder
    var batteryLevelSection: some View {
        let levels = snapshot.batteryLevels
        if levels.count >= 3 {
            let drain = HistoryInsights.parkedDrain(
                levels: levels, trips: snapshot.reportTrips,
                temperatures: snapshot.telemetryRecords.compactMap { record in
                    record.ambientTemperatureCelsius.map { HistoryInsights.TemperatureReading(timestamp: record.timestamp, celsius: $0) }
                })
            let first = levels.first?.timestamp ?? Date()
            let last = levels.last?.timestamp ?? first
            let updates = HistoryInsights.softwareChanges(from: snapshot.softwareVersions)
                .filter { $0.date >= first && $0.date <= last }
            let plotted = Self.thinned(levels, to: 900)
            let runs = Self.runIndex(plotted)
            VStack(alignment: .leading, spacing: 8) {
                Text(L10n.text("Battery Level")).hisType(.subhead, weight: .medium).foregroundStyle(HisingenTheme.ink)
                ChartSwitcher(.batteryLevel) {
                    HistoryScrubChart(items: plotted, date: { $0.timestamp },
                                      callout: { "\(Format.dateTimeFormatter.string(from: $0.timestamp)) · \(Format.percent($0.value ?? 0))" },
                                      value: { $0.value }, source: L10n.text("Reported by the car")) {
                        ForEach(Self.pluggedStretches(plotted), id: \.0) { stretch in
                            RectangleMark(xStart: .value(L10n.text("Time"), stretch.0), xEnd: .value(L10n.text("Time"), stretch.1),
                                          yStart: .value(L10n.text("Charge level"), 0.0), yEnd: .value(L10n.text("Charge level"), 100.0))
                                .foregroundStyle(HisingenTheme.inkMuted.opacity(0.14))
                        }
                        ForEach(plotted) { record in
                            LineMark(x: .value(L10n.text("Time"), record.timestamp),
                                     y: .value(L10n.text("Charge level"), record.value ?? 0),
                                     series: .value(L10n.text("Segment"), runs[record.id] ?? 0))
                                .foregroundStyle(HistoryChartColor.chargeLevel)
                                .lineStyle(StrokeStyle(lineWidth: 1.4))
                                .interpolationMethod(.stepEnd)
                        }
                        ForEach(updates) { update in
                            RuleMark(x: .value(L10n.text("Time"), update.date))
                                .foregroundStyle(HisingenTheme.inkMuted)
                                .lineStyle(StrokeStyle(lineWidth: 1, dash: [3, 3]))
                                .annotation(position: .top, alignment: .leading, spacing: 1) {
                                    Text(update.version).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                                }
                        }
                    }
                    .chartYScale(domain: 0...100)
                    .historyTimeAxis(domain: first...max(last, first.addingTimeInterval(60)))
                    .historyYAxis("%", values: .stride(by: 25.0))
                    .frame(height: chartHeight)
                    .accessibilityLabel(L10n.text("Battery Level"))
                    .accessibilityValue(chartAccessibilityValue(points: plotted.compactMap(\.value)))
                    .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                        title: L10n.text("Battery Level"), yLabel: "%",
                        points: plotted.compactMap { record in record.value.map { (record.timestamp, $0) } },
                        valueFormat: { String(format: "%.0f", locale: L10n.displayLocale, $0) }))
                    .hisAnimation(Motion.progress, value: periodDataKey)
                    HStack(spacing: 10) {
                        HistoryChartLegendItem(color: HisingenTheme.inkMuted.opacity(0.35), label: L10n.text("Plugged in"), band: true)
                        if !updates.isEmpty {
                            HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Software"), dashed: true)
                        }
                        Spacer()
                    }
                } alternative: { view in
                    batteryLevelAlternative(view, levels: levels)
                }
                if let perDay = drain.percentPerDay {
                    curveStat(L10n.text("Lost While Parked"), Format.percent(perDay, decimals: 1) + "/" + L10n.text("day"))
                    parkedLossDetail(drain)
                }
                powerExportRows(PowerExportSession.sessions(from: levels))
                if logDerived.parkedLoss.count >= 2 {
                    ForEach(logDerived.parkedLoss) { loss in
                        KVRow(temperatureBand(loss.band), Format.percent(loss.percentPerDay, decimals: 1) + "/" + L10n.text("day"))
                    }
                }
                Text(L10n.text("Parked drain counts only stretches between two readings taken unplugged with no trip in between, so it is a floor, not a total."))
                    .hisType(.label).foregroundStyle(.secondary)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder
    private func powerExportRows(_ sessions: [PowerExportSession]) -> some View {
        if !sessions.isEmpty {
            Text(L10n.text("Power taken from the battery")).hisType(.label, weight: .semibold)
            ForEach(sessions.suffix(6)) { session in
                KVRow(Format.dateTimeFormatter.string(from: session.start),
                      L10n.format("%@ to %@, %@",
                                  Format.percent(session.startPercent), Format.percent(session.endPercent),
                                  Format.shortDuration(minutes: Int((session.end.timeIntervalSince(session.start) / 60).rounded()))))
            }
        }
    }

    @ViewBuilder
    private func parkedLossDetail(_ drain: HistoryInsights.ParkedDrain) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(L10n.format("Observed for %@ parked and unplugged.",
                             Format.shortDuration(minutes: Int((drain.observedHours * 60).rounded()))))
            if let coverage = drain.temperatureCoverage, let range = drain.temperatureRange {
                Text(L10n.format("Temperature known for %@ of that time, %@ to %@.",
                                 Format.percent(coverage * 100),
                                 Format.temperature(celsius: range.lowerBound, unit: preferences.temperatureUnit),
                                 Format.temperature(celsius: range.upperBound, unit: preferences.temperatureUnit)))
            } else {
                Text(L10n.text("No temperature readings for that time."))
            }
            if drain.weeks.count >= 2 {
                ForEach(drain.weeks.suffix(6)) { week in
                    Text(L10n.format("Week of %@: %@ per day over %@",
                                     Format.shortDate(date: week.start),
                                     Format.percent(week.percentPerDay, decimals: 1),
                                     Format.shortDuration(minutes: Int((week.hours * 60).rounded()))))
                        .monospacedDigit()
                }
            }
        }
        .hisType(.micro)
        .foregroundStyle(.secondary)
        .fixedSize(horizontal: false, vertical: true)
    }

    /// At most `limit` rows, evenly spaced, always keeping the first and last, so a year of
    /// half-hourly readings does not make the chart draw twenty thousand points.
    nonisolated static func thinned(_ records: [VehicleMetricRecord], to limit: Int) -> [VehicleMetricRecord] {
        guard records.count > limit, limit > 2 else { return records }
        let stride = Double(records.count - 1) / Double(limit - 1)
        return (0..<limit).map { records[min(records.count - 1, Int((Double($0) * stride).rounded()))] }
    }

    /// Readings more than 12 hours apart start a new line, so a week with the app closed is a
    /// break and not a ramp.
    nonisolated static func runIndex(_ records: [VehicleMetricRecord]) -> [Int64: Int] {
        var result: [Int64: Int] = [:]
        for (index, run) in HistoryInsights.segments(of: records, maxGap: 12 * 3_600, timestamp: { $0.timestamp }).enumerated() {
            for record in run { result[record.id] = index }
        }
        return result
    }

    nonisolated static func pluggedStretches(_ records: [VehicleMetricRecord]) -> [(Date, Date)] {
        zip(records, records.dropFirst()).compactMap { earlier, later in
            guard earlier.text == "plugged", later.timestamp.timeIntervalSince(earlier.timestamp) <= 12 * 3_600 else { return nil }
            return (earlier.timestamp, later.timestamp)
        }
    }

    // MARK: - Recording coverage

    @ViewBuilder
    var recordingCoverageSection: some View {
        let days = HistoryInsights.recordingCoverage(timestamps: snapshot.coverageTimestamps)
        if days.count >= 2 {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("Recording Coverage")).hisType(.subhead, weight: .medium).foregroundStyle(HisingenTheme.ink)
                ChartSwitcher(.coverage) {
                    Chart(days) { day in
                        BarMark(x: .value(L10n.text("Date"), day.day, unit: .day),
                                y: .value(L10n.text("Hour"), day.hours))
                            .foregroundStyle(HisingenTheme.chartInfo)
                    }
                    .chartYScale(domain: 0...24)
                    .historyTimeAxis(spanning: days.map(\.day))
                    .historyYAxis("h", values: .stride(by: 12.0))
                    .frame(height: chartHeight * 0.5)
                    .accessibilityLabel(L10n.text("Recording Coverage"))
                    .accessibilityValue(chartAccessibilityValue(points: days.map { Double($0.hours) }))
                    .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                        title: L10n.text("Recording Coverage"), yLabel: "h",
                        points: days.map { ($0.day, Double($0.hours)) },
                        valueFormat: { String(format: "%.0f", locale: L10n.displayLocale, $0) }))
                    Text(L10n.text("Hours per day with a reading. A short day means Hisingen was not running, not that the car did nothing."))
                        .hisType(.label).foregroundStyle(.secondary)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                } alternative: { _ in
                    recordedHoursView
                }
            }
        }
    }

    // MARK: - Cost and energy

    /// What the period's charging cost per kWh, from the sessions' own costs. The typed or automatic
    /// rate stands in when the period has no sessions or mixes currencies.
    var paidPricePerKwh: Double {
        let energy = chargingSessions.reduce(0.0) { $0 + $1.energyDeliveredKwh }
        guard energy > 0, let cost = aggregateChargingCost(), cost.amount > 0,
              cost.currency == chargingCurrency(preferences.currencySymbol) else { return effectiveLifetimePricePerKwh() }
        return cost.amount / energy
    }

    /// Electricity cost of 100 distance units: the period's average consumption at the average rate paid.
    @ViewBuilder
    func costPerDistanceStat(averageKwhPer100Km: Double?) -> some View {
        if state.powertrain.hasElectricRange, let consumption = averageKwhPer100Km,
           let costPerKm100 = HistoryInsights.costPer100Km(
               consumptionKwhPer100Km: consumption, pricePerKwh: paidPricePerKwh) {
            let miles = preferences.distanceUnit == .miles
            curveStat(miles ? L10n.text("Cost per 100 mi") : L10n.text("Cost per 100 km"),
                      Format.currency(miles ? costPerKm100 * 1.609344 : costPerKm100, symbol: preferences.currencySymbol))
        }
    }

    @ViewBuilder
    var energyUseByMonthSection: some View {
        let months = HistoryInsights.monthlyEnergySplit(samples: snapshot.energySamples)
        if months.count >= 2 {
            let parts: [(kind: String, color: Color, value: (HistoryInsights.MonthlyEnergySplit) -> Double)] = [
                (L10n.text("Driving"), HisingenTheme.chartInfo, { $0.driving }),
                (L10n.text("Climate"), HisingenTheme.chartAttention, { $0.climate }),
                (L10n.text("Battery"), HisingenTheme.chartHealth, { $0.battery }),
                (L10n.text("Other"), HisingenTheme.chartPositive, { $0.other })
            ]
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("Energy Use by Month")).hisType(.subhead, weight: .medium).foregroundStyle(HisingenTheme.ink)
                ChartSwitcher(.energyUse) {
                    Chart {
                        ForEach(months) { month in
                            ForEach(parts, id: \.kind) { part in
                                BarMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                                        y: .value(L10n.text("Energy"), part.value(month) / 1_000))
                                    .foregroundStyle(by: .value(L10n.text("Series"), part.kind))
                            }
                        }
                    }
                    .chartForegroundStyleScale(domain: parts.map(\.kind), range: parts.map(\.color))
                    .chartLegend(.hidden)
                    .historyTimeAxis(spanning: months.map(\.month), monthly: true)
                    .historyYAxis("kWh")
                    .frame(height: chartHeight * 0.8)
                    .accessibilityLabel(L10n.text("Energy Use by Month"))
                    .accessibilityValue(chartAccessibilityValue(points: months.map { $0.total / 1_000 }))
                    .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                        title: L10n.text("Energy Use by Month"), yLabel: "kWh",
                        points: months.map { ($0.month, $0.total / 1_000) },
                        valueFormat: { String(format: "%.0f", locale: L10n.displayLocale, $0) }))
                    HStack(spacing: 10) {
                        ForEach(parts, id: \.kind) { part in
                            HistoryChartLegendItem(color: part.color, label: part.kind, band: true)
                        }
                        Spacer()
                    }
                } alternative: { view in
                    energyUseAlternative(view, months: months, parts: parts)
                }
            }
        }
    }

    // MARK: - Consumption and temperature

    @ViewBuilder
    func temperatureConsumptionSection(trips: [TripHistoryEntry]) -> some View {
        let unit = preferences.energyConsumptionUnit
        let tempUnit = preferences.temperatureUnit
        let points = HistoryInsights.temperatureConsumptionPoints(from: trips)
        if points.count >= 8 {
            let fit = HistoryInsights.linearFit(points.map { ($0.temperature, $0.consumption) })
            let lo = points.map(\.temperature).min() ?? 0
            let hi = points.map(\.temperature).max() ?? 1
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("Consumption vs Temperature")).hisType(.subhead, weight: .medium).foregroundStyle(HisingenTheme.ink)
                ChartSwitcher(.temperature) {
                    Chart {
                        ForEach(Array(points.enumerated()), id: \.offset) { _, point in
                            PointMark(x: .value(L10n.text("Temperature"), tempUnit.convert(celsius: point.temperature)),
                                      y: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: point.consumption)))
                                .symbolSize(18)
                                .foregroundStyle(HisingenTheme.chartInfo.opacity(0.6))
                        }
                        if let fit {
                            ForEach([lo, hi], id: \.self) { celsius in
                                LineMark(x: .value(L10n.text("Temperature"), tempUnit.convert(celsius: celsius)),
                                         y: .value(L10n.text("Consumption"),
                                                   unit.plotValue(kwhPer100Km: max(0.1, fit.intercept + fit.slope * celsius))),
                                         series: .value(L10n.text("Series"), "fit"))
                                    .foregroundStyle(HisingenTheme.chartAttention)
                                    .lineStyle(StrokeStyle(lineWidth: 1.6))
                            }
                        }
                    }
                    .historyYAxis(unit.title)
                    .chartXAxisLabel(tempUnit.suffix)
                    .frame(height: chartHeight)
                    .accessibilityLabel(L10n.text("Consumption vs Temperature"))
                    .accessibilityValue(chartAccessibilityValue(points: points.map { unit.plotValue(kwhPer100Km: $0.consumption) }))
                    .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
                        title: L10n.text("Consumption vs Temperature"),
                        xLabel: tempUnit.suffix,
                        yLabel: unit.title,
                        series: [.init(
                            name: L10n.text("Consumption"),
                            points: points.map {
                                (tempUnit.convert(celsius: $0.temperature),
                                 unit.plotValue(kwhPer100Km: $0.consumption))
                            }
                        )]
                    ))
                } alternative: { view in
                    temperatureAlternative(view, points: points)
                }
            }
        }
        let months = HistoryInsights.monthlyNormalisedConsumption(from: trips)
        if months.count >= 2 {
            let reference = Format.temperature(celsius: 15, unit: tempUnit)
            let normalisedName = L10n.format("Normalised to %@", reference)
            VStack(alignment: .leading, spacing: 6) {
                ChartSwitcher(.adjustedConsumption) {
                    Chart {
                        ForEach(months) { month in
                            LineMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                                     y: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.raw)),
                                     series: .value(L10n.text("Series"), "raw"))
                                .foregroundStyle(HisingenTheme.inkMuted)
                                .lineStyle(StrokeStyle(lineWidth: 1.2, dash: [4, 3]))
                            LineMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                                     y: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.normalised)),
                                     series: .value(L10n.text("Series"), "normalised"))
                                .foregroundStyle(HisingenTheme.chartInfo)
                                .lineStyle(StrokeStyle(lineWidth: 1.8))
                            PointMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                                      y: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.normalised)))
                                .symbolSize(14)
                                .foregroundStyle(HisingenTheme.chartInfo)
                        }
                    }
                    .historyTimeAxis(spanning: months.map(\.month), monthly: true)
                    .historyYAxis(unit.title)
                    .frame(height: chartHeight * 0.7)
                    .accessibilityLabel(normalisedName)
                    .accessibilityValue(chartAccessibilityValue(points: months.map { unit.plotValue(kwhPer100Km: $0.normalised) }))
                    .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                        title: normalisedName,
                        yLabel: unit.title,
                        series: [
                            .init(name: L10n.text("Average consumption"),
                                  points: months.map { ($0.month, unit.plotValue(kwhPer100Km: $0.raw)) }),
                            .init(name: normalisedName,
                                  points: months.map { ($0.month, unit.plotValue(kwhPer100Km: $0.normalised)) })
                        ]
                    ))
                    HStack(spacing: 10) {
                        HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Average consumption"), dashed: true)
                        HistoryChartLegendItem(color: HisingenTheme.chartInfo, label: normalisedName)
                        Spacer()
                    }
                } alternative: { view in
                    adjustedConsumptionAlternative(view, months: months)
                }
            }
        }
    }

    // MARK: - Charging trends

    @ViewBuilder
    var spotSavingsRow: some View {
        if let savings = HistoryInsights.spotSavings(
            sessions: chargingSessions, fixedPricePerKwh: preferences.electricityPricePerKwh) {
            let amount = Format.currency(abs(savings.saved), symbol: preferences.currencySymbol)
            let sign = savings.saved >= 0 ? "" : "-"
            let percent = savings.percent.map { " (" + Format.percent(abs($0), decimals: 0) + ")" } ?? ""
            KVRow(L10n.text("Saved vs Fixed Rate"), sign + amount + percent, symbol: "tag",
                  info: L10n.text("Market-priced sessions against what the same energy would have cost at your fixed rate. Sessions without market prices are left out."))
        }
    }

    @ViewBuilder
    var sessionTrendSection: some View {
        let sessions = chargingSessions.filter { $0.peakPowerKw > 0 }.sorted { $0.startedAt < $1.startedAt }
        if sessions.count >= 4 {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("Peak Power by Session")).hisType(.subhead, weight: .medium).foregroundStyle(HisingenTheme.ink)
                HistoryScrubChart(items: sessions, date: { $0.startedAt },
                                  callout: { "\(Format.dateFormatter.string(from: $0.startedAt)) · \(Format.powerKw($0.peakPowerKw))" },
                                  value: { $0.peakPowerKw }, source: L10n.text("Recorded charging sessions"), spacing: .events) {
                    ForEach(sessions) { session in
                        PointMark(x: .value(L10n.text("Date"), session.startedAt),
                                  y: .value(L10n.text("Peak"), session.peakPowerKw))
                            .symbolSize(22)
                            .foregroundStyle(HistoryChartColor.power)
                    }
                }
                .chartYScale(domain: 0...((sessions.map(\.peakPowerKw).max() ?? 1) * 1.15))
                .historyTimeAxis(spanning: sessions.map(\.startedAt))
                .historyYAxis("kW")
                .frame(height: chartHeight * 0.8)
                .accessibilityLabel(L10n.text("Peak Power by Session"))
                .accessibilityValue(chartAccessibilityValue(points: sessions.map(\.peakPowerKw)))
                .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                    title: L10n.text("Peak Power by Session"), yLabel: "kW",
                    points: sessions.map { ($0.startedAt, $0.peakPowerKw) }))
            }
        }
    }

    @ViewBuilder
    func timeOfDaySection(_ byTimeOfDay: [HistoryInsights.TimeOfDay: Double]) -> some View {
        let buckets = HistoryInsights.TimeOfDay.allCases.filter { (byTimeOfDay[$0] ?? 0) > 0 }
        if buckets.count >= 2 {
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("Energy by Time of Day")).hisType(.subhead, weight: .medium).foregroundStyle(HisingenTheme.ink)
                Chart(buckets, id: \.self) { bucket in
                    BarMark(x: .value(L10n.text("Hour"), L10n.text(bucket.rawValue)),
                            y: .value(L10n.text("Energy"), byTimeOfDay[bucket] ?? 0))
                        .foregroundStyle(HistoryChartColor.chargeLevel)
                }
                .historyYAxis("kWh")
                .frame(height: chartHeight * 0.6)
                .accessibilityLabel(L10n.text("Energy by Time of Day"))
                .accessibilityValue(chartAccessibilityValue(points: buckets.map { byTimeOfDay[$0] ?? 0 }))
                .accessibilityChartDescriptor(CategoricalSeriesAXDescriptor(
                    title: L10n.text("Energy by Time of Day"),
                    categoryLabel: L10n.text("Hour"),
                    valueLabel: "kWh",
                    categories: buckets.map { L10n.text($0.rawValue) },
                    series: [.init(name: L10n.text("Energy"),
                                   values: buckets.map { byTimeOfDay[$0] ?? 0 })],
                    valueFormat: { String(format: "%.1f kWh", locale: L10n.displayLocale, $0) }
                ))
            }
        }
    }

    // MARK: - Session detail

    /// Keeps the charger's measured energy separate from the estimate of what reached the battery.
    @ViewBuilder
    func wallboxRows(_ session: HistoricalChargingSession,
                     acEfficiency: ChargingSessionLedger.WallboxACEfficiency?,
                     estimatedLoss: (share: Double, kwh: Double)?,
                     cheapest: CheapestOption?) -> some View {
        if let wallbox = session.wallbox {
            VStack(alignment: .leading, spacing: 4) {
                KVRow(L10n.text("Battery-side energy"), Format.energyKwh(session.energyDeliveredKwh))
                KVRow(L10n.text("Energy delivered by charger"), Format.energyKwh(wallbox.energyKwh))
                if let efficiency = acEfficiency {
                    let lower = Format.percent(efficiency.roundingRangePct.lowerBound, decimals: 1)
                    let upper = Format.percent(efficiency.roundingRangePct.upperBound, decimals: 1)
                    let range = "\(lower)–\(upper)"
                    KVRow(L10n.text("Estimated AC Efficiency"),
                          L10n.format("%@ (%@)", Format.percent(efficiency.efficiencyPct, decimals: 1), range),
                          info: L10n.format("The range allows for the battery percentage to round to whole points. The estimated loss of %@ can include battery heating and power used by other vehicle systems.",
                                            Format.energyKwh(efficiency.lossKwh)))
                } else if let loss = estimatedLoss {
                    KVRow(L10n.text("Estimated Loss"), "\(Format.number(loss.share * 100, decimals: 1)) % · \(Format.energyKwh(loss.kwh))",
                          info: L10n.text("The charger's energy minus the battery-side energy, as a share of what the charger delivered. The battery side is itself an estimate, so a figure far from the usual one points at the estimate as often as at the charger."))
                }
                if wallbox.cost != nil || wallbox.partialCost != nil {
                    KVRow(L10n.text("Pricing"),
                          wallbox.isEstimatedCost ? L10n.text("Session total at the average price") : L10n.text("By when the energy flowed"),
                          info: wallbox.costAssumptions.isEmpty ? nil : wallbox.costAssumptions.joined(separator: ". ") + ".")
                }
                if let cheapest, cheapest.saving >= 1, let paid = wallbox.cost, cheapest.saving >= paid * 0.03 {
                    let symbol = chargingCurrency(wallbox.currency)
                    KVRow(L10n.text("Could Have Saved"), Format.currency(cheapest.saving, symbol: symbol),
                          info: L10n.format("The same energy in the cheapest slots while the cable was in, at up to %@, would have cost %@. A floor: it lets the charger pause as often as the prices ask, and a car that has to be ready by a set time cannot always do that.",
                                            Format.powerKw(cheapest.rateKw), Format.currency(cheapest.cost, symbol: symbol)))
                }
                if let missing = wallbox.missingKwh, missing > 0.05 {
                    KVRow(L10n.text("Unpriced Energy"), Format.energyKwh(missing), warning: true)
                }
            }
        }
    }

    /// What the charger delivered that the battery did not take in. Only when the battery side is
    /// trustworthy enough to subtract: a low-confidence estimate would put its own error in the figure.
    func chargingLoss(_ session: HistoricalChargingSession, wallbox: WallboxMeasurement) -> (share: Double, kwh: Double)? {
        guard session.energySource != .wallboxOnly, session.confidence != .low,
              session.energyDeliveredKwh > 0, wallbox.energyKwh > session.energyDeliveredKwh else { return nil }
        let kwh = wallbox.energyKwh - session.energyDeliveredKwh
        let share = kwh / wallbox.energyKwh
        return share <= 0.35 ? (share, kwh) : nil
    }

    /// One short note per session, saved when the field loses focus or the reader presses Return.
    @ViewBuilder
    func sessionNoteField(_ session: HistoricalChargingSession) -> some View {
        let id = session.id
        TextField(L10n.text("Session note"), text: Binding(
            get: { noteDrafts[id] ?? sessionNotes[id] ?? "" },
            set: { noteDrafts[id] = String($0.prefix(280)) }
        ))
        .textFieldStyle(.plain)
        .hisType(.body)
        .padding(5)
        .background(Color.primary.opacity(0.04), in: Rectangle())
        .focused($focusedNoteID, equals: id)
        .onSubmit { saveSessionNote(for: session) }
        .onChange(of: focusedNoteID) { old, new in
            if old == id && new != id { saveSessionNote(for: session) }
        }
        .onDisappear { saveSessionNote(for: session) }
        .accessibilityLabel(L10n.text("Session note"))
        .id(id)
        if failedNoteIDs.contains(id) {
            HStack {
                Text(L10n.text("The entry could not be saved.")).hisType(.label)
                Button(L10n.text("Retry")) { saveSessionNote(for: session) }
            }
        }
    }

    func saveSessionNote(for session: HistoricalChargingSession) {
        let id = session.id
        guard let draft = noteDrafts[id] else { return }
        let trimmed = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard history.setSessionNote(trimmed, sessionID: id, vin: session.vin) else {
            failedNoteIDs.insert(id)
            return
        }
        failedNoteIDs.remove(id)
        noteDrafts[id] = nil
        sessionNotes[id] = trimmed.isEmpty ? nil : trimmed
    }

    /// "Below 0 °C", "0–10 °C", "20 °C and above", in the reader's unit.
    private func temperatureBand(_ band: ParkedLossByTemperature.Band) -> String {
        func degrees(_ celsius: Double) -> String { Format.temperature(celsius: celsius, unit: preferences.temperatureUnit, decimals: 0) }
        switch band.bounds {
        case (nil, let high?): return L10n.format("Parked below %@", degrees(high))
        case (let low?, let high?): return L10n.format("Parked at %@ to %@", degrees(low), degrees(high))
        case (let low?, nil): return L10n.format("Parked at %@ and above", degrees(low))
        case (nil, nil): return L10n.text("Parked")
        }
    }

    // MARK: - Looking ahead

    @ViewBuilder
    var monthProjectionText: some View {
        let month = snapshot.thisMonth
        let distance = HistoryInsights.monthEndProjection(monthToDate: month.distanceKm)
        let energy = HistoryInsights.monthEndProjection(monthToDate: month.energyKwh)
        if distance != nil || energy != nil {
            let parts = [distance.map { Format.distance(km: $0, decimals: 0, unit: preferences.distanceUnit) },
                         energy.map { Format.energyKwh($0) }].compactMap { $0 }
            Text(L10n.format("On pace for %@", parts.joined(separator: " · ")))
                .hisType(.label).foregroundStyle(.secondary)
                .hisCaptionLeading()
        }
    }

    @ViewBuilder
    func batteryWarrantyStat(kmPerDay: Double?) -> some View {
        if let warranty = state.maintenance.warranty, let odometer = state.maintenance.odometerKm,
           let outlook = HistoryInsights.batteryWarrantyOutlook(
               odometerKm: Double(odometer), limitKm: warranty.batteryWarrantyKm,
               validUntil: warranty.batteryWarrantyValidUntil, kmPerDay: kmPerDay) {
            curveStat(L10n.text("Battery Warranty Remaining"),
                      Format.distance(km: outlook.kilometresLeft, decimals: 0, unit: preferences.distanceUnit, grouped: true))
            if outlook.distanceRunsOutFirst, let date = outlook.reachesLimitOn {
                Text(L10n.format("At this pace the distance limit is reached around %@",
                                 date.formatted(Date.FormatStyle().locale(L10n.clockLocale).month(.abbreviated).year())))
                    .hisType(.label).foregroundStyle(.secondary)
                    .hisCaptionLeading()
            }
        }
    }
}
