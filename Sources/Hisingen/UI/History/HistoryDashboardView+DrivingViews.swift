import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – the alternative views of the driving, distance and consumption charts.

extension HistoryDashboardView {
    // MARK: - Driving patterns

    @ViewBuilder
    func drivingPatternsAlternative(_ view: LogChartView) -> some View {
        let calendar = HistoryDayCalendar.calendar
        if view == .dayParts {
            let parts = HistoryInsights.tripsByDayPart(aggregateTrips, calendar: calendar)
            let top = Double(parts.map { max($0.weekday, $0.weekend) }.max() ?? 1)
            ForEach([false, true], id: \.self) { weekend in
                VStack(alignment: .leading, spacing: 2) {
                    Text(weekend ? L10n.text("Weekends") : L10n.text("Weekdays")).hisType(.label, weight: .medium)
                        .foregroundStyle(HisingenTheme.ink)
                    HistoryRankedBars(rows: parts.map { part in
                        let count = weekend ? part.weekend : part.weekday
                        return .init(id: part.part.rawValue, title: L10n.text(part.part.rawValue), value: Double(count),
                                     text: Format.count(count))
                    }, maximum: top)
                }
            }
            ChartViewNote(text: L10n.text("Trips by the time they started. Morning is 6 to 12, afternoon 12 to 18, evening 18 to 24."))
        } else {
            let grid = HistoryInsights.tripsByWeekdayAndHour(aggregateTrips, calendar: calendar)
            let names = HistoryDayCalendar.weekdays(calendar)
            let top = Double(grid.flatMap { $0 }.max() ?? 1)
            HistoryHeatGrid(
                title: L10n.text("Trips by weekday and hour"),
                summary: L10n.text("Trips by weekday and hour, in a stronger shade for more"),
                rows: names, columns: 24,
                columnLabels: [0, 6, 12, 18].map { ($0, Format.clockTime(hour: $0)) },
                level: { Double(grid[$0][$1]) / max(1, top) },
                readout: { "\(names[$0]) \(Format.clockTime(hour: $1)) · \(L10n.format("%d trips", grid[$0][$1]))" },
                spokenRow: { row in
                    let total = grid[row].reduce(0, +)
                    guard total > 0, let busiest = grid[row].indices.max(by: { grid[row][$0] < grid[row][$1] }) else {
                        return L10n.format("%d trips", 0)
                    }
                    return "\(L10n.format("%d trips", total)), \(L10n.text("Busiest hour")) \(Format.clockTime(hour: busiest))"
                })
        }
    }

    // MARK: - Distance

    @ViewBuilder
    func distanceAlternative(_ view: LogChartView, daily: [HistoryInsights.DailyDistance]) -> some View {
        let unit = preferences.distanceUnit
        if view == .runningTotal {
            let now = Date()
            let start = HistoryInsights.monthBucket(now)
            let previous = Calendar.current.date(byAdding: .month, value: -1, to: start) ?? start
            let current = HistoryInsights.runningDistance(from: allTimeOdometerPoints, start: start, end: now.addingTimeInterval(1))
            let before = HistoryInsights.runningDistance(from: allTimeOdometerPoints, start: previous, end: start)
            if current.isEmpty && before.count < 2 {
                ChartViewUnavailable()
            } else {
                HistoryRunningChart(
                    title: L10n.text("Running total this month"),
                    current: (monthName(start), current), previous: (monthName(previous), before), length: 31,
                    ticks: [1, 8, 15, 22, 29].map { ($0 - 1, Format.count($0)) }, unit: unit, height: chartHeight)
                ChartViewNote(text: L10n.text("From the odometer, independent of the period selector above."))
            }
        } else {
            let values = Dictionary(daily.map { ($0.day, $0.distanceKm) }, uniquingKeysWith: +)
            // One long journey would otherwise leave every other day nearly blank.
            let strong = Statistics.percentile(daily.map(\.distanceKm), 90) ?? 1
            HistoryDayCalendar(
                title: L10n.text("Distance per day"), summary: L10n.text("Distance per day, in a stronger shade for farther"),
                values: values, maximum: strong,
                format: { Format.distance(km: $0, decimals: 0, unit: unit) },
                missing: Format.distance(km: 0, decimals: 0, unit: unit))
        }
    }

    func monthName(_ date: Date) -> String {
        date.formatted(Date.FormatStyle().locale(L10n.dateLocale).month(.wide))
    }

    @ViewBuilder
    var yearAgainstYearView: some View {
        let now = Date()
        let calendar = Calendar.current
        let start = calendar.dateInterval(of: .year, for: now)?.start ?? now
        let previous = calendar.date(byAdding: .year, value: -1, to: start) ?? start
        let current = HistoryInsights.runningDistance(from: allTimeOdometerPoints, start: start, end: now.addingTimeInterval(1))
        let before = HistoryInsights.runningDistance(from: allTimeOdometerPoints, start: previous, end: start)
        if current.count < 2 {
            ChartViewUnavailable()
        } else {
            let style = Date.FormatStyle().locale(L10n.dateLocale)
            HistoryRunningChart(
                title: L10n.text("This year and last year"),
                current: (start.formatted(style.year()), current), previous: (previous.formatted(style.year()), before),
                length: 366,
                ticks: [0, 3, 6, 9].compactMap { month in
                    calendar.date(byAdding: .month, value: month, to: start).map {
                        (calendar.dateComponents([.day], from: start, to: $0).day ?? 0, $0.formatted(style.month(.abbreviated)))
                    }
                }, unit: preferences.distanceUnit, height: chartHeight)
            ChartViewNote(text: L10n.text("From the odometer, independent of the period selector above."))
        }
    }

    @ViewBuilder
    func sameMonthLastYearView(_ monthly: [HistoryInsights.MonthlyMileage]) -> some View {
        let calendar = Calendar.current
        let unit = preferences.distanceUnit
        let known = Dictionary(monthly.map { ($0.month, $0.distanceKm) }, uniquingKeysWith: { first, _ in first })
        let shown = monthly.suffix(12)
        let pairs = shown.compactMap { row -> (month: Date, now: Double, before: Double?)? in
            let earlier = calendar.date(byAdding: .year, value: -1, to: row.month).flatMap { known[HistoryInsights.monthBucket($0)] }
            return (row.month, row.distanceKm, earlier)
        }
        if pairs.allSatisfy({ $0.before == nil }) {
            ChartViewUnavailable(text: L10n.text("This view needs mileage from the same month a year apart."))
        } else {
            let recent = L10n.text("Month shown"), earlier = L10n.text("A year earlier")
            Chart {
                ForEach(pairs, id: \.month) { pair in
                    if let before = pair.before {
                        BarMark(x: .value(L10n.text("Month"), pair.month, unit: .month), y: .value(L10n.text("Distance"), unit.convert(km: before)))
                            .foregroundStyle(HisingenTheme.inkMuted.opacity(0.45))
                            .position(by: .value(L10n.text("Series"), "0"))
                    }
                    BarMark(x: .value(L10n.text("Month"), pair.month, unit: .month), y: .value(L10n.text("Distance"), unit.convert(km: pair.now)))
                        .foregroundStyle(HisingenTheme.chartInfo)
                        .position(by: .value(L10n.text("Series"), "1"))
                }
            }
            .historyTimeAxis(spanning: pairs.map(\.month), monthly: true)
            .historyYAxis(unit.suffix)
            .frame(height: chartHeight * 0.8)
            .accessibilityLabel(L10n.text("Same month last year"))
            .accessibilityValue(chartAccessibilityValue(points: pairs.map { unit.convert(km: $0.now) }))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Same month last year"), yLabel: unit.suffix, series: [
                    .init(name: recent, points: pairs.map { ($0.month, unit.convert(km: $0.now)) }),
                    .init(name: earlier, points: pairs.compactMap { pair in pair.before.map { (pair.month, unit.convert(km: $0)) } })
                ]))
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.inkMuted.opacity(0.45), label: earlier, band: true)
                HistoryChartLegendItem(color: HisingenTheme.chartInfo, label: recent, band: true)
                Spacer()
            }
        }
    }

    // MARK: - Consumption

    /// The weekly range and the distribution of electric or fuel consumption, already in the reader's unit.
    @ViewBuilder
    func consumptionAlternative(_ view: LogChartView, values: [(date: Date, value: Double)], unit: String, color: Color) -> some View {
        let format: (Double) -> String = { "\(Format.number($0, decimals: 1)) \(unit)" }
        if view == .weeklyRange {
            let weeks = HistoryInsights.spread(values, by: .weekOfYear)
            if weeks.count >= 2 {
                HistorySpanChart(title: L10n.text("Range by week"), spans: weeks, unit: .weekOfYear, yUnit: unit,
                                 showsTypical: true, color: color, height: chartHeight, format: format)
                HStack(spacing: 12) {
                    HistoryChartLegendItem(color: color.opacity(0.4), label: L10n.text("Lowest to highest"), band: true)
                    HistoryChartLegendItem(color: HisingenTheme.ink, label: L10n.text("Middle reading"))
                    Spacer()
                }
            } else {
                ChartViewUnavailable()
            }
        } else {
            let bins = HistoryInsights.distribution(values.map(\.value))
            let most = bins.map(\.count).max() ?? 0
            if bins.count >= 2 {
                HistoryColumnChart(
                    title: L10n.text("Distribution"), xLabel: unit, yLabel: L10n.text("Readings"),
                    columns: bins.enumerated().map { index, bin in
                        .init(id: index, title: binTitle(bin), value: Double(bin.count),
                              text: Format.count(bin.count), color: bin.count == most ? color : color.opacity(0.5))
                    }, height: chartHeight)
                ChartViewNote(text: L10n.format("Number of readings at each level, in %@.", unit))
            } else {
                ChartViewUnavailable()
            }
        }
    }

    private func binTitle(_ bin: HistoryInsights.Bin) -> String {
        let decimals = bin.upper - bin.lower < 1 ? 1 : 0
        return "\(Format.number(bin.lower, decimals: decimals))–\(Format.number(bin.upper, decimals: decimals))"
    }

    // MARK: - Temperature

    @ViewBuilder
    func temperatureAlternative(_ view: LogChartView, points: [(temperature: Double, consumption: Double)]) -> some View {
        let bands = HistoryInsights.consumptionByTemperature(points)
        let tempUnit = preferences.temperatureUnit
        let unit = preferences.energyConsumptionUnit
        if bands.count < 2 {
            ChartViewUnavailable()
        } else if view == .rangeByTemperature {
            let capacity = history.usableCapacityKwh(vin: state.identity.vin, state: state)
            HistoryColumnChart(
                title: L10n.text("Range by temperature"), xLabel: tempUnit.suffix, yLabel: preferences.distanceUnit.suffix,
                columns: bands.enumerated().map { index, band in
                    let range = capacity / band.average * 100
                    return .init(id: index, title: bandTitle(band, tempUnit), value: preferences.distanceUnit.convert(km: range),
                                 text: Format.distance(km: range, decimals: 0, unit: preferences.distanceUnit))
                }, height: chartHeight)
            ChartViewNote(text: L10n.text("A full battery divided by your average consumption in each temperature band. Not a route prediction."))
        } else {
            let coldest = bands.first, warmest = bands.last
            HistoryColumnChart(
                title: L10n.text("Average by temperature"), xLabel: tempUnit.suffix, yLabel: unit.title,
                columns: bands.enumerated().map { index, band in
                    .init(id: index, title: bandTitle(band, tempUnit), value: unit.plotValue(kwhPer100Km: band.average),
                          text: Format.number(unit.plotValue(kwhPer100Km: band.average), decimals: 1))
                }, height: chartHeight)
            if let coldest, let warmest, coldest.average > warmest.average {
                ChartViewNote(text: L10n.format("Average %@ in each temperature band. The coldest band used %@ more than the warmest.",
                                                unit.title, Format.percent((coldest.average / warmest.average - 1) * 100, decimals: 0)))
            } else {
                ChartViewNote(text: L10n.format("Average %@ in each temperature band.", unit.title))
            }
        }
    }

    private func bandTitle(_ band: HistoryInsights.TemperatureBand, _ unit: TemperatureUnit) -> String {
        L10n.format("%@ to %@", Format.number(unit.convert(celsius: band.lowerCelsius), decimals: 0),
                    Format.temperature(celsius: band.lowerCelsius + 5, unit: unit, decimals: 0))
    }

    @ViewBuilder
    func adjustedConsumptionAlternative(_ view: LogChartView, months: [HistoryInsights.MonthlyConsumption]) -> some View {
        let unit = preferences.energyConsumptionUnit
        let style = Date.FormatStyle().locale(L10n.dateLocale).month(.abbreviated)
        if view == .weatherExtra {
            HistoryColumnChart(
                title: L10n.text("Extra use from weather"), xLabel: L10n.text("Month"), yLabel: unit.title,
                columns: months.enumerated().map { index, month in
                    let extra = unit.plotValue(kwhPer100Km: month.raw) - unit.plotValue(kwhPer100Km: month.normalised)
                    return .init(id: index, title: month.month.formatted(style), value: extra,
                                 text: Format.signedNumber(extra, decimals: 1),
                                 color: month.raw > month.normalised ? HisingenTheme.chartAttention : HisingenTheme.chartInfo)
                }, height: chartHeight * 0.8)
            ChartViewNote(text: L10n.format("%@ compared with the same driving at %@.", unit.title,
                                            Format.temperature(celsius: 15, unit: preferences.temperatureUnit, decimals: 0)))
        } else {
            let adjusted = L10n.format("Normalised to %@", Format.temperature(celsius: 15, unit: preferences.temperatureUnit))
            Chart(months) { month in
                RuleMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                         yStart: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.raw)),
                         yEnd: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.normalised)))
                    .foregroundStyle(HisingenTheme.inkMuted.opacity(0.4)).lineStyle(StrokeStyle(lineWidth: 3))
                PointMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                          y: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.raw)))
                    .symbol(.square).symbolSize(60).foregroundStyle(HisingenTheme.chartAttention)
                PointMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                          y: .value(L10n.text("Consumption"), unit.plotValue(kwhPer100Km: month.normalised)))
                    .symbolSize(60).foregroundStyle(HisingenTheme.chartInfo)
            }
            .chartYScale(domain: .automatic(includesZero: false))
            .historyTimeAxis(spanning: months.map(\.month), monthly: true)
            .historyYAxis(unit.title)
            .frame(height: chartHeight * 0.8)
            .accessibilityLabel(L10n.text("Actual and adjusted"))
            .accessibilityValue(chartAccessibilityValue(points: months.map { unit.plotValue(kwhPer100Km: $0.raw) }))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Actual and adjusted"), yLabel: unit.title, series: [
                    .init(name: L10n.text("Average consumption"), points: months.map { ($0.month, unit.plotValue(kwhPer100Km: $0.raw)) }),
                    .init(name: adjusted, points: months.map { ($0.month, unit.plotValue(kwhPer100Km: $0.normalised)) })
                ]))
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.chartAttention, label: L10n.text("Average consumption"), band: true)
                HStack(spacing: 4) {
                    Circle().fill(HisingenTheme.chartInfo).frame(width: 9, height: 9).accessibilityHidden(true)
                    Text(adjusted).hisType(.caption).foregroundStyle(.secondary)
                }
                Spacer()
            }
        }
    }

    // MARK: - Energy use

    typealias EnergyPart = (kind: String, color: Color, value: (HistoryInsights.MonthlyEnergySplit) -> Double)

    @ViewBuilder
    func energyUseAlternative(_ view: LogChartView, months: [HistoryInsights.MonthlyEnergySplit], parts: [EnergyPart]) -> some View {
        let style = Date.FormatStyle().locale(L10n.dateLocale).month(.abbreviated)
        if view == .energyShares {
            VStack(alignment: .leading, spacing: 10) {
                ForEach(months.suffix(12)) { month in
                    HistoryShareBar(title: month.month.formatted(style.year()),
                                    shares: parts.map { .init(title: $0.kind, value: $0.value(month), color: $0.color) },
                                    showsLegend: false)
                }
                HistoryShareLegend(items: parts.map { ($0.kind, $0.color, nil) })
            }
        } else {
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 20), GridItem(.flexible())], spacing: 14) {
                ForEach(parts, id: \.kind) { part in
                    VStack(alignment: .leading, spacing: 4) {
                        Text(part.kind).hisType(.label, weight: .medium).foregroundStyle(HisingenTheme.ink)
                        Chart(months) { month in
                            BarMark(x: .value(L10n.text("Month"), month.month, unit: .month),
                                    y: .value(L10n.text("Energy"), part.value(month) / 1_000))
                                .foregroundStyle(part.color)
                        }
                        .historyTimeAxis(spanning: months.map(\.month), monthly: true)
                        .historyYAxis("kWh", values: .automatic(desiredCount: 3))
                        .frame(height: chartHeight * 0.75)
                        .accessibilityLabel(part.kind)
                        .accessibilityValue(chartAccessibilityValue(points: months.map { part.value($0) / 1_000 }))
                        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                            title: part.kind, yLabel: "kWh", points: months.map { ($0.month, part.value($0) / 1_000) }))
                    }
                }
            }
            ChartViewNote(text: L10n.text("Each chart has its own scale."))
        }
    }
}
