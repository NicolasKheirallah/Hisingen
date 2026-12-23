import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – the alternative views of the charging, battery, tyre, cabin and fuel charts.

extension HistoryDashboardView {
    // MARK: - Charging curve

    @ViewBuilder
    func chargingCurveAlternative(_ view: LogChartView, curve: [HistoryInsights.ChargingCurvePoint],
                                  prices: SessionPriceSeries?) -> some View {
        if view == .powerByLevel {
            powerByLevelView(curve)
        } else {
            energyAndPriceView(HistoryInsights.pricedEnergy(curve: curve, prices: prices?.slots ?? []),
                               currency: prices?.currency ?? preferences.currencySymbol)
        }
    }

    @ViewBuilder
    private func powerByLevelView(_ curve: [HistoryInsights.ChargingCurvePoint]) -> some View {
        let power: ([HistoryInsights.ChargingCurvePoint]) -> [(x: Double, y: Double)] = { points in
            points.compactMap { point in point.powerKw.map { (point.soc, $0) } }
        }
        let current = power(curve)
        let previous = overlayPreviousSession ? power(previousSessionCurve) : []
        if current.count < 3 {
            ChartViewUnavailable()
        } else {
            Chart {
                ForEach(Array(previous.enumerated()), id: \.offset) { _, point in
                    LineMark(x: .value(L10n.text("Charge level"), point.x), y: .value(L10n.text("Power"), point.y),
                             series: .value(L10n.text("Series"), "previous"))
                        .foregroundStyle(HisingenTheme.inkMuted).lineStyle(StrokeStyle(lineWidth: 1.2, dash: [4, 3]))
                }
                ForEach(Array(current.enumerated()), id: \.offset) { _, point in
                    LineMark(x: .value(L10n.text("Charge level"), point.x), y: .value(L10n.text("Power"), point.y),
                             series: .value(L10n.text("Series"), "current"))
                        .foregroundStyle(HistoryChartColor.power).lineStyle(StrokeStyle(lineWidth: 1.8))
                }
            }
            .chartXScale(domain: 0...100)
            .chartYScale(domain: 0...(((current + previous).map(\.y).max() ?? 1) * 1.15))
            .chartXAxis {
                AxisMarks(values: [0, 20, 40, 60, 80, 100]) { value in
                    AxisGridLine().foregroundStyle(HisingenTheme.hairline)
                    if let level = value.as(Int.self) {
                        AxisValueLabel(anchor: level == 0 ? .topLeading : level == 100 ? .topTrailing : .top) {
                            Text(Format.percent(Double(level), decimals: 0)).hisType(.caption)
                                .foregroundStyle(HisingenTheme.inkMuted).fixedSize()
                        }
                    }
                }
            }
            .historyYAxis("kW")
            .frame(height: chartHeight * 1.3)
            .accessibilityLabel(L10n.text("Power by charge level"))
            .accessibilityValue(chartAccessibilityValue(points: current.map(\.y)))
            .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
                title: L10n.text("Power by charge level"), xLabel: L10n.text("Charge level"), yLabel: "kW",
                series: [.init(name: L10n.text("This session"), points: current)]
                    + (previous.isEmpty ? [] : [.init(name: L10n.text("Previous"), points: previous)])))
            if !previous.isEmpty {
                HStack(spacing: 12) {
                    HistoryChartLegendItem(color: HistoryChartColor.power, label: L10n.text("This session"))
                    HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Previous"), dashed: true)
                    Spacer()
                }
            } else {
                ChartViewNote(text: L10n.text("Turn on the previous session below to compare the two."))
            }
        }
    }

    @ViewBuilder
    private func energyAndPriceView(_ slots: [HistoryInsights.PricedEnergy], currency: String) -> some View {
        let known = slots.compactMap(\.pricePerKwh)
        if slots.isEmpty {
            ChartViewUnavailable()
        } else {
            let low = known.min() ?? 0, high = known.max() ?? 0
            let money: (Double) -> String = { Format.currency($0, symbol: currency, decimals: 2) }
            let shade: (Double?) -> Double = { price in
                guard let price else { return 0.2 }
                return high > low ? 0.35 + 0.65 * (price - low) / (high - low) : 1
            }
            HistoryScrubChart(items: slots, date: { $0.start.addingTimeInterval(450) }, callout: { slot in
                [Format.shortTime(date: slot.start), Format.energyKwh(slot.kwh), slot.pricePerKwh.map { "\(money($0))/kWh" }]
                    .compactMap { $0 }.joined(separator: " · ")
            }, value: { $0.kwh }, source: L10n.text("Recorded charging sessions"), spacing: .every(900)) {
                ForEach(slots) { slot in
                    RectangleMark(xStart: .value(L10n.text("Time"), slot.start.addingTimeInterval(60)),
                                  xEnd: .value(L10n.text("Time"), slot.end.addingTimeInterval(-60)),
                                  yStart: .value(L10n.text("Energy"), 0.0), yEnd: .value(L10n.text("Energy"), slot.kwh))
                        .foregroundStyle(HisingenTheme.chartInfo.opacity(shade(slot.pricePerKwh)))
                }
            }
            .historyTimeAxis(domain: slots[0].start...max(slots[slots.count - 1].end, slots[0].start.addingTimeInterval(60)))
            .historyYAxis("kWh")
            .frame(height: chartHeight * 1.2)
            .accessibilityLabel(L10n.text("Energy and price"))
            .accessibilityValue(chartAccessibilityValue(points: slots.map(\.kwh)))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Energy and price"), yLabel: "kWh",
                series: [.init(name: L10n.text("Energy"), points: slots.map { ($0.start, $0.kwh) }),
                         .init(name: L10n.text("Price per kWh"), points: slots.compactMap { slot in slot.pricePerKwh.map { (slot.start, $0) } })]))
            if known.isEmpty {
                ChartViewNote(text: L10n.text("Energy per quarter hour. No price covers this session."))
            } else if high > low {
                HStack(spacing: 12) {
                    HistoryChartLegendItem(color: HisingenTheme.chartInfo.opacity(0.35), label: "\(money(low))/kWh", band: true)
                    HistoryChartLegendItem(color: HisingenTheme.chartInfo, label: "\(money(high))/kWh", band: true)
                    Spacer()
                }
                ChartViewNote(text: L10n.text("Energy per quarter hour, in a stronger shade where it cost more."))
            } else {
                ChartViewNote(text: L10n.format("Energy per quarter hour. The price stayed at %@ per kWh.", money(low)))
            }
        }
    }

    // MARK: - Charging by month

    @ViewBuilder
    func monthlyChargingAlternative(_ view: LogChartView, monthly: [HistoryInsights.MonthlyEnergy], currency: String, mixed: Bool) -> some View {
        if view == .homeAndPublic {
            let rows = HistoryInsights.homeAndPublicEnergy(chargingSessions)
            Chart(rows) { row in
                BarMark(x: .value(L10n.text("Month"), row.month, unit: .month), y: .value(L10n.text("Energy"), row.homeKwh))
                    .foregroundStyle(HisingenTheme.chartInfo)
                BarMark(x: .value(L10n.text("Month"), row.month, unit: .month), y: .value(L10n.text("Energy"), row.publicKwh))
                    .foregroundStyle(HisingenTheme.chartAttention)
            }
            .historyTimeAxis(spanning: rows.map(\.month), monthly: true)
            .historyYAxis("kWh")
            .frame(height: chartHeight)
            .accessibilityLabel(L10n.text("Home and public"))
            .accessibilityValue(chartAccessibilityValue(points: rows.map { $0.homeKwh + $0.publicKwh }))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Home and public"), yLabel: "kWh",
                series: [.init(name: L10n.text("Home"), points: rows.map { ($0.month, $0.homeKwh) }),
                         .init(name: L10n.text("Public"), points: rows.map { ($0.month, $0.publicKwh) })]))
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.chartInfo, label: L10n.text("Home"), band: true)
                HistoryChartLegendItem(color: HisingenTheme.chartAttention, label: L10n.text("Public"), band: true)
                Spacer()
            }
        } else {
            let priced = monthly.compactMap { row -> (month: Date, price: Double, kwh: Double)? in
                guard let cost = row.cost, row.energyKwh > 0 else { return nil }
                return (row.month, cost / row.energyKwh, row.energyKwh)
            }
            if mixed {
                ChartViewUnavailable(text: L10n.text("These months were paid in different currencies, so their prices cannot be compared."))
            } else if priced.count < 2 {
                ChartViewUnavailable()
            } else {
                let most = priced.map(\.kwh).max() ?? 1
                let low = priced.map(\.price).min() ?? 0, high = priced.map(\.price).max() ?? 1
                let pad = max((high - low) * 0.45, high * 0.15, 0.01)
                Chart {
                    ForEach(priced, id: \.month) { row in
                        LineMark(x: .value(L10n.text("Month"), row.month, unit: .month), y: .value(L10n.text("Price per kWh"), row.price))
                            .foregroundStyle(HisingenTheme.inkMuted.opacity(0.5)).lineStyle(StrokeStyle(lineWidth: 1))
                    }
                    ForEach(priced, id: \.month) { row in
                        PointMark(x: .value(L10n.text("Month"), row.month, unit: .month), y: .value(L10n.text("Price per kWh"), row.price))
                            .symbolSize(40 + 460 * row.kwh / most)
                            .foregroundStyle(HisingenTheme.chartInfo)
                            .annotation(position: .top, spacing: 3) {
                                if priced.count <= 10 {
                                    Text(Format.number(row.price, decimals: 2)).hisType(.caption).monospacedDigit()
                                        .foregroundStyle(HisingenTheme.inkMuted)
                                }
                            }
                    }
                }
                .chartYScale(domain: max(0, low - pad)...(high + pad))
                .historyTimeAxis(domain: monthSpan(priced.map(\.month)), monthly: true)
                .chartXScale(domain: monthSpan(priced.map(\.month)))
                .historyYAxis("\(currency)/kWh")
                .frame(height: chartHeight * 1.3)
                .accessibilityLabel(L10n.text("Price per kWh"))
                .accessibilityValue(priced.map { "\(monthName($0.month)) \(Format.currency($0.price, symbol: currency, decimals: 2))" }
                    .joined(separator: ", "))
                .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                    title: L10n.text("Price per kWh"), yLabel: "\(currency)/kWh", points: priced.map { ($0.month, $0.price) },
                    valueFormat: { String(format: "%.2f", locale: L10n.displayLocale, $0) }))
                ChartViewNote(text: L10n.text("Average price per kWh. A larger dot means more energy that month."))
            }
        }
    }

    private func monthSpan(_ months: [Date]) -> ClosedRange<Date> {
        let first = months.min() ?? Date(), last = months.max() ?? first
        return first...(Calendar.current.date(byAdding: .month, value: 1, to: last) ?? last.addingTimeInterval(86_400))
    }

    // MARK: - Locations

    @ViewBuilder
    func locationAlternative(_ view: LogChartView, rows: [HistoryInsights.LocationCostRow]) -> some View {
        let currency = rows.first { $0.averageCostPerKwh != nil }?.currency
        let priced = rows.filter { $0.currency == currency && $0.averageCostPerKwh != nil }
        if currency == nil || priced.count < 2 {
            ChartViewUnavailable()
        } else if view == .priceByPlace {
            HistoryRankedBars(rows: priced.sorted { ($0.averageCostPerKwh ?? 0) < ($1.averageCostPerKwh ?? 0) }.prefix(8).map { row in
                .init(id: row.id, title: row.name, value: row.averageCostPerKwh ?? 0,
                      text: Format.currency(row.averageCostPerKwh ?? 0, symbol: currency, decimals: 2) + "/kWh")
            })
            otherCurrencyNote(rows, currency: currency)
        } else {
            let ranked = priced.sorted { $0.energyKwh > $1.energyKwh }
            // Four places keep their own colour and the rest share one.
            let shares: ((HistoryInsights.LocationCostRow) -> Double) -> [HistoryShareBar.Share] = { value in
                ranked.prefix(4).enumerated().map { .init(title: $1.name, value: value($1), color: HistoryShareBar.colors[$0]) }
                    + (ranked.count > 4 ? [.init(title: L10n.text("Other"), value: ranked.dropFirst(4).reduce(0) { $0 + value($1) },
                                                 color: HistoryShareBar.colors[4])] : [])
            }
            HistoryShareBar(title: L10n.text("Energy"), shares: shares { $0.energyKwh })
            HistoryShareBar(title: L10n.text("Cost"), shares: shares { $0.totalCost ?? 0 })
            otherCurrencyNote(rows, currency: currency)
        }
    }

    @ViewBuilder
    private func otherCurrencyNote(_ rows: [HistoryInsights.LocationCostRow], currency: String?) -> some View {
        if rows.contains(where: { $0.currency != currency }), let currency {
            ChartViewNote(text: L10n.format("Only charging paid in %@ is compared.", currency))
        }
    }

    // MARK: - Battery

    @ViewBuilder
    func batteryLevelAlternative(_ view: LogChartView, levels: [VehicleMetricRecord]) -> some View {
        if view == .timeInRange {
            let time = HistoryInsights.timeByLevel(levels)
            if time.total <= 0 {
                ChartViewUnavailable()
            } else {
                HistoryRankedBars(rows: [
                    ("0–20%", time.low), ("20–80%", time.middle), ("80–100%", time.high)
                ].map { title, seconds in
                    .init(id: title, title: title, value: seconds, text: Format.percent(seconds / time.total * 100, decimals: 0))
                }, maximum: time.total)
                ChartViewNote(text: L10n.text("Share of the recorded time at each charge level. Gaps longer than 12 hours are left out."))
            }
        } else {
            let days = HistoryInsights.spread(levels.compactMap { record in record.value.map { (record.timestamp, $0) } }, by: .day)
            HistorySpanChart(title: L10n.text("Daily low and high"), spans: days, unit: .day, yUnit: "%", domain: 0...100,
                             color: HistoryChartColor.chargeLevel, height: chartHeight,
                             format: { Format.percent($0, decimals: 0) })
            ChartViewNote(text: L10n.text("The lowest and highest charge level recorded each day."))
        }
    }

    @ViewBuilder
    func batteryHealthAlternative(_ view: LogChartView, records: [BatteryHealthRecord]) -> some View {
        if view == .healthByDistance {
            healthByDistanceView(records)
        } else if view == .healthForecast {
            if let forecast = HistoryInsights.healthForecast(records) {
                healthForecastView(records, forecast: forecast)
            } else {
                // Too few estimates, or too little distance, to say how fast capacity falls.
                batteryHealthReadings(records)
            }
        } else if let trend = HistoryInsights.healthTrend(records) {
            let line = [(trend.start, trend.startPct), (trend.end, trend.endPct)]
            Chart {
                ForEach(line, id: \.0) { date, value in
                    AreaMark(x: .value(L10n.text("Date"), date),
                             yStart: .value(L10n.text("State of Health"), value - trend.deviation),
                             yEnd: .value(L10n.text("State of Health"), min(100, value + trend.deviation)))
                        .foregroundStyle(HisingenTheme.chartHealth.opacity(0.18))
                }
                ForEach(line, id: \.0) { date, value in
                    LineMark(x: .value(L10n.text("Date"), date), y: .value(L10n.text("State of Health"), value))
                        .foregroundStyle(HisingenTheme.chartHealth).lineStyle(StrokeStyle(lineWidth: 2))
                }
                ForEach(records) { record in
                    PointMark(x: .value(L10n.text("Date"), record.timestamp), y: .value(L10n.text("State of Health"), record.stateOfHealthPct))
                        .symbolSize(18).foregroundStyle(HisingenTheme.chartHealth.opacity(0.7))
                }
            }
            .chartYScale(domain: sohDomain(records))
            .historyTimeAxis(spanning: records.map(\.timestamp))
            .historyYAxis("%")
            .frame(height: chartHeight)
            .accessibilityLabel(L10n.text("Trend with spread"))
            .accessibilityValue(chartAccessibilityValue(points: records.map(\.stateOfHealthPct)))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Battery Health Trend"), yLabel: "%", points: records.map { ($0.timestamp, $0.stateOfHealthPct) }))
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.chartHealth, label: L10n.text("Trend"))
                HistoryChartLegendItem(color: HisingenTheme.chartHealth.opacity(0.18), label: L10n.text("Typical spread"), band: true)
                Spacer()
            }
        } else {
            ChartViewUnavailable(text: L10n.text("A trend needs at least four battery health estimates."))
        }
    }

    @ViewBuilder
    private func healthByDistanceView(_ records: [BatteryHealthRecord]) -> some View {
        let unit = preferences.distanceUnit
        let ordered = records.sorted { $0.odometerKm < $1.odometerKm }
        let latest = ordered.last?.odometerKm ?? 0
        let limit = max(state.maintenance.warranty?.batteryWarrantyKm.map(Double.init) ?? 0, latest * 1.25)
        let fit = Statistics.linearRegression(ordered.map { ($0.odometerKm, $0.stateOfHealthPct) })
        let falls = (fit?.slope ?? 0) < 0
        Chart {
            RuleMark(y: .value(L10n.text("State of Health"), 70))
                .foregroundStyle(HisingenTheme.inkMuted).lineStyle(StrokeStyle(lineWidth: 1, dash: [6, 4]))
            if let fit, falls, let first = ordered.first?.odometerKm {
                // Two segments that meet at the latest reading: recorded, then projected.
                let stops = [first, latest, latest, limit]
                ForEach(stops.indices, id: \.self) { index in
                    let x = stops[index]
                    LineMark(x: .value(L10n.text("Distance"), unit.convert(km: x)), y: .value(L10n.text("State of Health"), fit.value(at: x)),
                             series: .value(L10n.text("Series"), index < 2 ? "past" : "ahead"))
                        .foregroundStyle(HisingenTheme.chartHealth)
                        .lineStyle(StrokeStyle(lineWidth: index < 2 ? 2 : 1.4, dash: index < 2 ? [] : [4, 3]))
                }
            }
            ForEach(ordered) { record in
                PointMark(x: .value(L10n.text("Distance"), unit.convert(km: record.odometerKm)),
                          y: .value(L10n.text("State of Health"), record.stateOfHealthPct))
                    .symbolSize(18).foregroundStyle(HisingenTheme.chartHealth)
            }
        }
        .chartXScale(domain: 0...max(1, unit.convert(km: limit)))
        .chartYScale(domain: min(60, (ordered.map(\.stateOfHealthPct).min() ?? 60) - 5)...100)
        .chartXAxis {
            AxisMarks(values: .automatic(desiredCount: 4)) { value in
                AxisGridLine().foregroundStyle(HisingenTheme.hairline)
                if let distance = value.as(Double.self) {
                    AxisValueLabel(anchor: distance == 0 ? .topLeading : .top) {
                        Text("\(Format.count(Int(distance))) \(unit.suffix)").hisType(.caption)
                            .foregroundStyle(HisingenTheme.inkMuted).fixedSize()
                    }
                }
            }
        }
        .historyYAxis("%")
        .frame(height: chartHeight * 1.2)
        .accessibilityLabel(L10n.text("Health by distance"))
        .accessibilityValue(chartAccessibilityValue(points: ordered.map(\.stateOfHealthPct)))
        .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
            title: L10n.text("Health by distance"), xLabel: unit.suffix, yLabel: "%",
            series: [.init(name: L10n.text("State of Health"), points: ordered.map { (unit.convert(km: $0.odometerKm), $0.stateOfHealthPct) })]))
        HStack(spacing: 12) {
            if falls { HistoryChartLegendItem(color: HisingenTheme.chartHealth, label: L10n.text("Projected"), dashed: true) }
            HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.format("%@ of original capacity", Format.percent(70)), dashed: true)
            Spacer()
        }
        ChartViewNote(text: L10n.format("Many battery warranties are tied to %@ capacity. Check the terms for your car. The projection is a straight line, and real wear rarely is.",
                                        Format.percent(70)))
    }

    // MARK: - Tyres

    @ViewBuilder
    func tyreAlternative(_ view: LogChartView, records: [TyrePressureRecord], positions: [TyrePosition], leaking: TyrePosition?) -> some View {
        let unit = preferences.pressureUnit
        let values = records.map(\.kilopascals)
        if view == .tyreTargets {
            HistoryRankedBars(rows: positions.compactMap { position in
                guard let latest = records.last(where: { $0.position == position }) else { return nil }
                let reading = Format.pressure(kilopascals: latest.kilopascals, unit: unit)
                return .init(id: position.rawValue, title: position.displayName, value: latest.kilopascals,
                             text: latest.referenceKilopascals.map { "\(reading) / \(Format.pressure(kilopascals: $0, unit: unit))" } ?? reading,
                             color: position == leaking ? HisingenTheme.semanticWarning : HisingenTheme.chartInfo,
                             marker: latest.referenceKilopascals)
            }, maximum: (records.compactMap(\.referenceKilopascals) + values).max().map { $0 * 1.1 })
            ChartViewNote(text: records.contains { $0.referenceKilopascals != nil }
                ? L10n.text("The latest reading of each tyre. The upright line marks the recommended pressure.")
                : L10n.text("The latest reading of each tyre. This car does not report a recommended pressure."))
        } else {
            let references = records.compactMap(\.referenceKilopascals)
            let low = unit.convert(kilopascals: (values + references).min() ?? 0)
            let high = unit.convert(kilopascals: (values + references).max() ?? 1)
            let pad = max((high - low) * 0.15, unit.convert(kilopascals: 3))
            let dates = records.map(\.timestamp)
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 20), GridItem(.flexible())], spacing: 14) {
                ForEach(positions, id: \.self) { position in
                    let own = records.filter { $0.position == position }
                    let color = position == leaking ? HisingenTheme.semanticWarning : HisingenTheme.chartInfo
                    VStack(alignment: .leading, spacing: 4) {
                        HStack {
                            Text(position.displayName).hisType(.label, weight: .medium).foregroundStyle(HisingenTheme.ink)
                            Spacer()
                            if let latest = own.last {
                                Text(Format.pressure(kilopascals: latest.kilopascals, unit: unit))
                                    .hisType(.caption, weight: .medium).monospacedDigit().foregroundStyle(.secondary)
                            }
                        }
                        Chart {
                            if let reference = own.last?.referenceKilopascals {
                                RuleMark(y: .value(L10n.text("Recommended"), unit.convert(kilopascals: reference)))
                                    .foregroundStyle(HisingenTheme.inkMuted).lineStyle(StrokeStyle(lineWidth: 1, dash: [3, 3]))
                            }
                            ForEach(own) { record in
                                LineMark(x: .value(L10n.text("Date"), record.timestamp),
                                         y: .value(L10n.text("Tyre Pressure"), unit.convert(kilopascals: record.kilopascals)))
                                    .foregroundStyle(color)
                                    .lineStyle(StrokeStyle(lineWidth: position == leaking ? 2.4 : 1.6))
                            }
                        }
                        .chartXScale(domain: (dates.min() ?? Date())...max(dates.max() ?? Date(), (dates.min() ?? Date()).addingTimeInterval(60)))
                        .chartYScale(domain: (low - pad)...(high + pad))
                        .historyTimeAxis(spanning: dates)
                        .historyYAxis(values: .automatic(desiredCount: 3))
                        .frame(height: chartHeight * 0.75)
                        .accessibilityLabel(position.displayName)
                        .accessibilityValue(chartAccessibilityValue(points: own.map { unit.convert(kilopascals: $0.kilopascals) }))
                        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                            title: position.displayName, yLabel: unit.suffix,
                            points: own.map { ($0.timestamp, unit.convert(kilopascals: $0.kilopascals)) }))
                    }
                }
            }
            if !references.isEmpty {
                HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Recommended"), dashed: true)
            }
        }
    }

    // MARK: - Cabin

    @ViewBuilder
    func airQualityAlternative(_ view: LogChartView, points: [(date: Date, aqi: Double)]) -> some View {
        let color: (HistoryInsights.AirBand) -> Color = { band in
            switch band {
            case .good: return HisingenTheme.chartInfo
            case .moderate: return HisingenTheme.chartAttention
            case .poor: return HisingenTheme.semanticWarning
            }
        }
        let title: (HistoryInsights.AirBand) -> String = { band in
            switch band {
            case .good: return L10n.text("Good")
            case .moderate: return L10n.text("Moderate")
            case .poor: return L10n.text("Poor")
            }
        }
        if points.isEmpty {
            ChartViewUnavailable()
        } else if view == .airShares {
            HistoryShareBar(shares: HistoryInsights.AirBand.allCases.map { band in
                .init(title: title(band), value: Double(points.filter { HistoryInsights.AirBand(index: $0.aqi) == band }.count), color: color(band))
            })
            ChartViewNote(text: L10n.text("Good is an index up to 50, moderate up to 100, poor above."))
        } else {
            let calendar = HistoryDayCalendar.calendar
            let worst = Dictionary(points.map { (calendar.startOfDay(for: $0.date), $0.aqi) }, uniquingKeysWith: max)
            HistoryDayCalendar(
                title: L10n.text("Day by day"), summary: L10n.text("Highest index each day"),
                values: worst, maximum: 1,
                color: { color(HistoryInsights.AirBand(index: $0)) },
                format: { "\(L10n.format("%d AQI", Int($0.rounded()))), \(title(HistoryInsights.AirBand(index: $0)))" })
            HistoryShareLegend(items: HistoryInsights.AirBand.allCases.map { (title($0), color($0), nil) })
        }
    }

    @ViewBuilder
    func cabinTemperatureAlternative(_ view: LogChartView, records: [VehicleDatabase.CabinClimateRecord]) -> some View {
        let unit = preferences.temperatureUnit
        if view == .warmUpTime {
            let runs = HistoryInsights.warmUps(
                records.map { .init(timestamp: $0.timestamp, interiorCelsius: $0.interiorCelsius, requestedCelsius: $0.requestedCelsius) },
                outside: allTimeTelemetryRecords.compactMap { record in record.ambientTemperatureCelsius.map { (record.timestamp, $0) } })
            let bands = Dictionary(grouping: runs) { ($0.outsideCelsius / 10).rounded(.down) * 10 }
            if runs.isEmpty {
                ChartViewUnavailable(text: L10n.text("Nothing measured yet. Hisingen times each run that starts at least three degrees from the setpoint while it is open."))
            } else {
                HistoryRankedBars(rows: bands.keys.sorted().map { lower in
                    let minutes = Statistics.median((bands[lower] ?? []).map(\.minutes)) ?? 0
                    return .init(id: "\(lower)",
                                 title: L10n.format("%@ to %@ outside", Format.number(unit.convert(celsius: lower), decimals: 0),
                                                    Format.temperature(celsius: lower + 10, unit: unit, decimals: 0)),
                                 value: minutes, text: L10n.format("%d min", Int(minutes.rounded())), color: HisingenTheme.chartAttention)
                })
                ChartViewNote(text: L10n.text("The middle time to come within a degree of the setpoint. It can be no finer than how often the car reported."))
            }
        } else {
            let days = Array(HistoryInsights.spread(records.compactMap { record in
                record.interiorCelsius.map { (record.timestamp, unit.convert(celsius: $0)) }
            }, by: .day).suffix(90))
            HistorySpanChart(title: L10n.text("Daily low and high"), spans: days, unit: .day, yUnit: unit.suffix,
                             color: HisingenTheme.chartAttention, height: chartHeight,
                             format: { "\(Format.number($0, decimals: 1)) \(unit.suffix)" })
            ChartViewNote(text: L10n.text("The lowest and highest cabin temperature recorded each day."))
        }
    }

    // MARK: - Fuel

    @ViewBuilder
    func fuelCostView(_ points: [HistoryInsights.FuelEconomyPoint]) -> some View {
        let miles = preferences.distanceUnit == .miles
        let priced = Array(points.filter { $0.pricePerLiter > 0 }.suffix(12))
        if priced.isEmpty {
            ChartViewUnavailable()
        } else {
            let style = Date.FormatStyle().locale(L10n.dateLocale).month(.abbreviated).day()
            HistoryColumnChart(
                title: L10n.text("Cost per distance"), xLabel: L10n.text("Date"), yLabel: preferences.currencySymbol,
                columns: priced.enumerated().map { index, point in
                    let cost = point.litersPer100Km * point.pricePerLiter * (miles ? 1.609344 : 1)
                    return .init(id: index, title: point.date.formatted(style), value: cost, text: Format.number(cost, decimals: 0),
                                 color: HisingenTheme.chartAttention.opacity(index == priced.count - 1 ? 1 : 0.55))
                }, height: chartHeight)
            ChartViewNote(text: miles ? L10n.format("Fuel cost per 100 mi for each tank, in %@.", preferences.currencySymbol)
                                      : L10n.format("Fuel cost per 100 km for each tank, in %@.", preferences.currencySymbol))
        }
    }

    @ViewBuilder
    func fuelPriceAgainstAverageView(_ entries: [HistoryWorkspace.FuelEntry]) -> some View {
        let litres = entries.reduce(0) { $0 + $1.liters }
        if litres <= 0 {
            ChartViewUnavailable()
        } else {
            let average = entries.reduce(0) { $0 + $1.liters * $1.pricePerLiter } / litres
            let style = Date.FormatStyle().locale(L10n.dateLocale).month(.abbreviated).day()
            HistoryColumnChart(
                title: L10n.text("Against your average"), xLabel: L10n.text("Date"), yLabel: preferences.currencySymbol,
                columns: entries.suffix(12).enumerated().map { index, entry in
                    let difference = entry.pricePerLiter - average
                    return .init(id: index, title: entry.date.formatted(style), value: difference,
                                 text: Format.signedNumber(difference, decimals: 2),
                                 color: difference > 0 ? HisingenTheme.chartAttention : HisingenTheme.chartInfo)
                }, height: chartHeight * 0.8)
            ChartViewNote(text: L10n.format("Price per litre compared with your average of %@. Below the line is cheaper.",
                                            Format.currency(average, symbol: preferences.currencySymbol, decimals: 2)))
        }
    }

    // MARK: - Coverage

    @ViewBuilder
    var recordedHoursView: some View {
        let days = Array(HistoryInsights.recordedHours(snapshot.coverageTimestamps).suffix(14))
        let style = Date.FormatStyle().locale(L10n.dateLocale).month(.abbreviated).day()
        HistoryHeatGrid(
            title: L10n.text("Recording Coverage"), summary: L10n.text("Hours with a reading, latest 14 days"),
            rows: days.map { $0.day.formatted(style) }, columns: 24,
            columnLabels: [0, 6, 12, 18].map { ($0, Format.clockTime(hour: $0)) },
            level: { days[$0].hours.contains($1) ? 0.85 : 0 },
            readout: { row, hour in
                "\(days[row].day.formatted(style)) \(Format.clockTime(hour: hour)) · "
                    + (days[row].hours.contains(hour) ? L10n.text("Recorded") : L10n.text("No samples"))
            },
            spokenRow: { "\(days[$0].hours.count) h" })
    }
}
