import SwiftUI
import Charts
@testable import HisingenDomain
@testable import HisingenSupport

/// One bar of the spot-price outlook. A published quarter-hour slot and a published hour both fold
/// into the resolution the reader's contract settles at, weighted by how long each lasted.
struct PriceHour: Identifiable, Equatable, Sendable {
    var start: Date
    var end: Date
    var price: Double

    var id: Date { start }
}

/// The arithmetic behind the price chart, kept apart from the view so it can be tested.
enum PriceOutlook {
    nonisolated static func bar(at date: Date, in bars: [PriceHour]) -> PriceHour? {
        bars.first { $0.start <= date && date < $0.end }
    }

    private static let hour: TimeInterval = 3_600

    /// Averages for every slot that has not ended yet, each `granularity` seconds wide. Slot
    /// boundaries follow the epoch, which lines up with local slots in every zone whose offset is a
    /// whole number of slots.
    nonisolated static func slots(_ points: [ElectricityPricePoint], after now: Date,
                                  granularity: TimeInterval) -> [PriceHour] {
        let width = max(60, granularity)
        var buckets: [TimeInterval: (weighted: Double, seconds: Double)] = [:]
        for point in points where point.endDate > now && point.endDate > point.startDate && point.sekPerKwh.isFinite {
            var cursor = point.startDate.timeIntervalSince1970
            let end = point.endDate.timeIntervalSince1970
            while cursor < end {
                let bucket = (cursor / width).rounded(.down) * width
                let sliceEnd = min(end, bucket + width)
                let overlap = sliceEnd - cursor
                var running = buckets[bucket] ?? (0, 0)
                running.weighted += overlap * point.sekPerKwh
                running.seconds += overlap
                buckets[bucket] = running
                cursor = sliceEnd
            }
        }
        return buckets.keys.sorted().compactMap { key in
            guard let total = buckets[key], total.seconds > 0 else { return nil }
            let start = Date(timeIntervalSince1970: key)
            let end = start.addingTimeInterval(width)
            return end > now ? PriceHour(start: start, end: end, price: total.weighted / total.seconds) : nil
        }
    }

    /// The start of each bar in the cheapest fifth of the outlook, at least one.
    nonisolated static func cheapest(_ bars: [PriceHour]) -> Set<Date> {
        let count = max(1, Int((Double(bars.count) / 5).rounded()))
        return Set(bars.sorted { ($0.price, $0.start) < ($1.price, $1.start) }.prefix(count).map(\.start))
    }

    struct Period: Equatable, Sendable {
        var start: Date
        var end: Date
        var average: Double
        var hours: Int { Int((end.timeIntervalSince(start) / 3_600).rounded()) }

        func contains(_ bar: PriceHour) -> Bool { bar.start >= start && bar.end <= end }
    }

    /// The unbroken stretch of `hours` with the lowest average price. `nil` when the outlook is
    /// shorter than twice that, or the price barely moves.
    nonisolated static func cheapestPeriod(_ bars: [PriceHour], hours: Int = 4) -> Period? {
        guard let first = bars.first, let low = bars.map(\.price).min(), let high = bars.map(\.price).max() else { return nil }
        let count = Int((Double(hours) * hour / max(60, first.end.timeIntervalSince(first.start))).rounded())
        guard count > 0, bars.count >= count * 2, high - low > max(abs(high), abs(low)) * 0.02 else { return nil }
        var best: Period?
        for index in 0...(bars.count - count) {
            let run = bars[index..<(index + count)]
            guard let start = run.first?.start, let end = run.last?.end,
                  abs(end.timeIntervalSince(start) - Double(hours) * hour) < 1 else { continue }
            let average = run.reduce(0) { $0 + $1.price } / Double(count)
            if best.map({ average < $0.average - 1e-9 }) ?? true { best = Period(start: start, end: end, average: average) }
        }
        return best
    }

    /// "Cheapest 4 hours: 23:00 to 03:00", with the weekday in front when it starts on a later day.
    @MainActor static func headline(for period: Period, now: Date, calendar: Calendar) -> String {
        let time: (Date) -> String = { Format.shortTime(date: $0, timeZone: calendar.timeZone) }
        let day = calendar.isDate(period.start, inSameDayAs: now) ? "" :
            period.start.formatted(Date.FormatStyle(timeZone: calendar.timeZone).weekday(.abbreviated).locale(L10n.displayLocale)) + " "
        return L10n.format("Cheapest %d hours: %@ to %@", period.hours, day + time(period.start), time(period.end))
    }

    /// Hourly averages, for callers that always want one bar per hour.
    nonisolated static func hourly(_ points: [ElectricityPricePoint], after now: Date) -> [PriceHour] {
        slots(points, after: now, granularity: hour)
    }

    /// Value-axis range and gridlines. The bars always start at zero so their heights compare
    /// honestly, a negative spot price extends below it, and the gridline step is the smallest
    /// round number that keeps the count at four or fewer.
    nonisolated static func priceAxis(minimum: Double, maximum: Double) -> (domain: ClosedRange<Double>, ticks: [Double], step: Double) {
        let lower = min(0, minimum)
        let upper = max(maximum, 0)
        let range = upper - lower
        guard range > 0 else { return (0...1, [0, 0.5, 1], 0.5) }
        let step = [0.05, 0.1, 0.2, 0.25, 0.5, 1, 2, 2.5, 5, 10, 20, 50]
            .first { range / $0 <= 4 } ?? 100
        let domain = (lower < 0 ? lower * 1.06 : 0)...(upper * 1.06)
        var ticks: [Double] = []
        var value = (domain.lowerBound / step).rounded(.up) * step
        while value <= domain.upperBound + step * 1e-9 {
            ticks.append((value / step).rounded() * step)
            value += step
        }
        return (domain, ticks, step)
    }

    /// Decimals that show every gridline value exactly: none for whole amounts, one for tenths.
    nonisolated static func decimals(forStep step: Double) -> Int {
        if step >= 1 { return 0 }
        return abs(step * 10 - (step * 10).rounded()) < 1e-9 ? 1 : 2
    }

    /// Time-axis ticks on whole local hours, spaced so the labels never touch: every six hours
    /// across a full outlook, every three or two as it shortens. A tick closer than half a
    /// stride to either end is left out, because its label would be clipped by the chart edge.
    nonisolated static func timeTicks(from start: Date, to end: Date, hourCount: Int, calendar: Calendar = .current) -> [Date] {
        let stride = hourCount > 26 ? 6 : (hourCount > 12 ? 3 : 2)
        let margin = Double(stride) / 2 * hour
        var ticks: [Date] = []
        var cursor = start
        while cursor <= end {
            let parts = calendar.dateComponents([.hour, .minute], from: cursor)
            if parts.minute == 0, let clock = parts.hour, clock % stride == 0,
               cursor.timeIntervalSince(start) >= margin, end.timeIntervalSince(cursor) >= margin {
                ticks.append(cursor)
            }
            cursor = cursor.addingTimeInterval(hour)
        }
        return ticks
    }
}

/// The spot-price outlook for the Charging Planner. Height is the only encoding of price, and
/// the gridlines show amounts in the selected price currency. The planned hours
/// take the live colour on a faint band of the same colour; everything else is one grey.
@MainActor
struct PriceCurveView: View {
    let points: [ElectricityPricePoint]
    let plan: ChargingPlan?
    let currencySymbol: String
    /// The width of one bar, and the resolution the reader's contract settles at: a quarter hour
    /// for a 15-minute contract, a whole hour for an hourly one or a flat rate.
    var granularity: TimeInterval = 3_600
    /// What the chart calls that resolution.
    var caption: String = L10n.text("Hourly price")
    /// The instant the series should reach by now (end of tomorrow once tomorrow's prices are due).
    /// Where the series stops short of it, the chart keeps the room and says the prices are missing,
    /// so a short outlook reads as "not published yet" and not as a plan with no later hours.
    var expectedEnd: Date?
    /// Hourly sun for the strip view, when a forecast is loaded.
    var solar: [SolarForecastPoint] = []
    var now: Date = Date()
    var calendar: Calendar = .current
    @State private var scrubDate: Date?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var rateUnit: String { L10n.format("%@ per kWh", currencySymbol) }

    /// A gap between neighbouring bars, split across both sides of each. It shrinks with the bar so
    /// a quarter-hour bar keeps most of its width as bar rather than as gap.
    private var barInset: TimeInterval { min(5 * 60, granularity / 6) }

    var body: some View {
        let bars = PriceOutlook.slots(points, after: now, granularity: granularity)
        if let first = bars.first, let last = bars.last,
           let low = bars.map(\.price).min(), let high = bars.map(\.price).max() {
            ChartSwitcher(.electricityPrice) {
                chart(bars: bars, domainStart: first.start, dataEnd: last.end,
                      domainEnd: max(last.end, expectedEnd ?? last.end), low: low, high: high)
            } alternative: { view in
                if view == .planStrip {
                    strip(PriceOutlook.hourly(points, after: now))
                } else if view == .cheapestPeriod {
                    let period = PriceOutlook.cheapestPeriod(bars)
                    if let period {
                        ChartHeadline(title: PriceOutlook.headline(for: period, now: now, calendar: calendar),
                                      detail: periodDetail(period, current: PriceOutlook.bar(at: now, in: bars)))
                    }
                    chart(bars: bars, domainStart: first.start, dataEnd: last.end,
                          domainEnd: max(last.end, expectedEnd ?? last.end), low: low, high: high, period: period)
                } else {
                    chart(bars: bars, domainStart: first.start, dataEnd: last.end,
                          domainEnd: max(last.end, expectedEnd ?? last.end), low: low, high: high,
                          cheapest: PriceOutlook.cheapest(bars))
                }
            }
        }
    }

    private func chart(bars: [PriceHour], domainStart: Date, dataEnd: Date, domainEnd: Date, low: Double, high: Double,
                       cheapest: Set<Date>? = nil, period: PriceOutlook.Period? = nil) -> some View {
        let axis = PriceOutlook.priceAxis(minimum: low, maximum: high)
        let hourCount = Int((domainEnd.timeIntervalSince(domainStart) / 3_600).rounded())
        let ticks = PriceOutlook.timeTicks(from: domainStart, to: domainEnd, hourCount: hourCount, calendar: calendar)
        let missing = domainEnd.timeIntervalSince(dataEnd) >= 3_600
        let selected = scrubDate.flatMap { PriceOutlook.bar(at: $0, in: bars) }
        return VStack(alignment: .leading, spacing: 6) {
            // The caption and the readout share one line, so the chart does not move when a bar
            // is picked and the readout never clips against the card above the plot.
            Group {
                if let selected {
                    let text = readout(for: selected)
                    Text(text)
                        .hisTelemetryValue(text, reduceMotion: reduceMotion)
                        .historyScrubCallout()
                } else {
                    Text(L10n.format("%@ · %@", caption, rateUnit))
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            .frame(maxWidth: .infinity, minHeight: 22, alignment: .leading)

            Chart {
                ForEach(plan?.chargingWindows.filter { $0.start < domainEnd } ?? [], id: \.start) { window in
                    RectangleMark(
                        xStart: .value("Window start", max(window.start, domainStart)),
                        xEnd: .value("Window end", min(window.end, domainEnd)),
                        yStart: .value("Floor", axis.domain.lowerBound),
                        yEnd: .value("Ceiling", axis.domain.upperBound)
                    )
                    .foregroundStyle(HisingenTheme.liveSignal.opacity(0.14))
                }
                if missing {
                    RectangleMark(
                        xStart: .value("Missing from", dataEnd),
                        xEnd: .value("Missing to", domainEnd),
                        yStart: .value("Floor", axis.domain.lowerBound),
                        yEnd: .value("Ceiling", axis.domain.upperBound)
                    )
                    .foregroundStyle(HisingenTheme.inkMuted.opacity(0.08))
                    .annotation(position: .overlay, alignment: .center) {
                        Text(L10n.text("Not published yet"))
                            .hisType(.caption)
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                }
                ForEach(bars) { bar in
                    RectangleMark(
                        xStart: .value("Bar start", bar.start.addingTimeInterval(barInset)),
                        xEnd: .value("Bar end", bar.end.addingTimeInterval(-barInset)),
                        yStart: .value("Zero", 0),
                        yEnd: .value("Price", bar.price)
                    )
                    .foregroundStyle(barColor(for: bar, selected: selected, cheapest: cheapest, period: period))
                .accessibilityLabel(Text(readout(for: bar)))
                .accessibilityValue(Text(verbatim: ""))
                }
                if now > domainStart && now < domainEnd {
                    RuleMark(x: .value("Now", now))
                        .lineStyle(StrokeStyle(lineWidth: 1))
                        .foregroundStyle(HisingenTheme.ink)
                }
            }
            .chartXScale(domain: domainStart...domainEnd)
            .chartYScale(domain: axis.domain)
            .chartXSelection(value: $scrubDate)
            .chartKeyboardNavigation(selection: $scrubDate, source: L10n.text("Published electricity prices"),
                                     spacing: .every(bars.first.map { $0.end.timeIntervalSince($0.start) } ?? 3_600)) {
                bars.map { ChartReading(date: $0.start, value: $0.price, text: "\(Format.shortDate(date: $0.start)) · \(readout(for: $0))") }
            }
            .chartXAxis {
                AxisMarks(values: ticks) { value in
                    if let date = value.as(Date.self), calendar.component(.hour, from: date) == 0 {
                        AxisGridLine(stroke: StrokeStyle(lineWidth: 0.5))
                            .foregroundStyle(HisingenTheme.hairline)
                    }
                    AxisValueLabel(anchor: .top) {
                        if let date = value.as(Date.self) {
                            Text(timeLabel(for: date, calendar: calendar))
                                .hisType(.caption)
                                .monospacedDigit()
                                .foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                }
            }
            .chartYAxis {
                AxisMarks(position: .leading, values: axis.ticks) { value in
                    AxisGridLine(stroke: StrokeStyle(lineWidth: 0.5))
                        .foregroundStyle(HisingenTheme.hairline)
                    AxisValueLabel(anchor: .trailing) {
                        if let price = value.as(Double.self) {
                            Text(Format.number(price, decimals: PriceOutlook.decimals(forStep: axis.step)))
                                .hisType(.caption)
                                .monospacedDigit()
                                .foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                }
            }
            .frame(height: 112)
            .accessibilityLabel(L10n.text("Electricity price outlook"))
            .accessibilityValue(accessibilitySummary(minimum: low, maximum: high)
                + (missing ? " " + L10n.text("Later prices are not published yet.") : ""))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Electricity price outlook"),
                yLabel: rateUnit,
                points: bars.map { ($0.start, $0.price) },
                valueFormat: { String(format: "%.2f", locale: L10n.displayLocale, $0) }
            ))

            legend(cheapest: cheapest != nil, period: period)
        }
    }

    /// Price, sun and the plan as three rows of blocks on one clock.
    private func strip(_ hours: [PriceHour]) -> some View {
        let low = hours.map(\.price).min() ?? 0, high = hours.map(\.price).max() ?? 0
        let sun = hours.map { hour in SolarForecastChart.point(at: hour.start, in: solar)?.wattsPerSquareMeter }
        let brightest = max(sun.compactMap { $0 }.max() ?? 0, 100)
        let kinds: [StripRow] = [.price] + (sun.contains { $0 != nil } ? [.sun] : []) + (plan == nil ? [] : [.plan])
        let stride = hours.count > 26 ? 6 : 3
        return HistoryHeatGrid(
            title: L10n.text("Price, sun and plan"),
            summary: L10n.format("%@ · %@", L10n.text("Stronger shade for a higher price and more sun"), rateUnit),
            rows: kinds.map(\.title), columns: hours.count,
            columnLabels: hours.indices.filter { calendar.component(.hour, from: hours[$0].start) % stride == 0 && $0 <= hours.count - 3 }
                .map { ($0, timeLabel(for: hours[$0].start, calendar: calendar)) },
            rowHeight: 20,
            color: { row, _ in kinds[row] == .plan ? HisingenTheme.liveSignal : kinds[row] == .sun ? HisingenTheme.chartAttention : HisingenTheme.chartInfo },
            level: { row, column in
                switch kinds[row] {
                case .price: return high > low ? (hours[column].price - low) / (high - low) : 0.5
                case .sun: return sun[column].map { $0 / brightest }
                case .plan: return inWindow(hours[column]) ? 1 : 0
                }
            },
            readout: { _, column in
                [readout(for: hours[column]), sun[column].map { "\(Format.number($0, decimals: 0)) W/m²" }]
                    .compactMap { $0 }.joined(separator: " · ")
            },
            spokenRow: { row in
                switch kinds[row] {
                case .price: return accessibilitySummary(minimum: low, maximum: high)
                case .sun: return "\(Format.number(sun.compactMap { $0 }.max() ?? 0, decimals: 0)) W/m²"
                case .plan: return L10n.format("%d h", hours.filter(inWindow).count)
                }
            })
    }

    private enum StripRow {
        case price, sun, plan

        @MainActor var title: String {
            switch self {
            case .price: return L10n.text("Price")
            case .sun: return L10n.text("Sun")
            case .plan: return L10n.text("Plan")
            }
        }
    }

    private func periodDetail(_ period: PriceOutlook.Period, current: PriceHour?) -> String {
        let average = Format.currency(period.average, symbol: "\(currencySymbol)/kWh")
        guard let current else { return L10n.format("%@ on average", average) }
        return L10n.format("%@ on average, %@ now", average, Format.currency(current.price, symbol: "\(currencySymbol)/kWh"))
    }

    private func legend(cheapest: Bool, period: PriceOutlook.Period?) -> some View {
        HStack(spacing: 14) {
            if let period {
                legendItem(HisingenTheme.chartAttention, title: L10n.format("Cheapest %d hours", period.hours), width: 10, height: 8)
            }
            if cheapest {
                legendItem(HisingenTheme.ink, title: L10n.text("Cheapest fifth"), width: 10, height: 8)
            }
            if plan != nil {
                legendItem(HisingenTheme.liveSignal, title: L10n.text("Charging Window"), width: 10, height: 8)
            }
            legendItem(HisingenTheme.ink, title: L10n.text("Now"), width: 1, height: 12)
        }
        .accessibilityHidden(true)
    }

    private func legendItem(_ color: Color, title: String, width: CGFloat, height: CGFloat) -> some View {
        HStack(spacing: 5) {
            Rectangle().fill(color).frame(width: width, height: height)
            Text(title)
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
        }
    }

    private func inWindow(_ hour: PriceHour) -> Bool {
        plan?.chargingWindows.contains { hour.start < $0.end && hour.end > $0.start } ?? false
    }

    private func barColor(for hour: PriceHour, selected: PriceHour?, cheapest: Set<Date>?, period: PriceOutlook.Period?) -> Color {
        if hour == selected { return HisingenTheme.ink }
        if let period { return period.contains(hour) ? HisingenTheme.chartAttention : HisingenTheme.inkMuted.opacity(0.55) }
        // The planned hours keep their band, so the bars are free to show which are cheapest.
        if let cheapest { return cheapest.contains(hour.start) ? HisingenTheme.ink : HisingenTheme.inkMuted.opacity(0.55) }
        return inWindow(hour) ? HisingenTheme.liveSignal : HisingenTheme.inkMuted
    }

    /// Hour labels use the reader's clock style; the label at midnight names the weekday that
    /// starts there, which is what marks the change of day.
    private func timeLabel(for date: Date, calendar: Calendar) -> String {
        if calendar.component(.hour, from: date) == 0 {
            return date.formatted(Date.FormatStyle(timeZone: calendar.timeZone).weekday(.abbreviated).locale(L10n.displayLocale))
        }
        return Format.localizedDateFormatter(timeZone: calendar.timeZone, hourOnly: true).string(from: date)
    }

    /// The hour and price of one bar, in the unit the caption already names. Says so when the
    /// bar falls inside the planned window, the same test that colours it.
    func readout(for hour: PriceHour) -> String {
        let start = Format.shortTime(date: hour.start, timeZone: calendar.timeZone)
        let end = Format.shortTime(date: hour.end, timeZone: calendar.timeZone)
        let time = "\(start)–\(end)"
        let price = Format.number(hour.price, decimals: 2)
        guard inWindow(hour) else {
            return L10n.format("%@ · %@ %@ per kWh", time, price, currencySymbol)
        }
        return L10n.format("%@ · %@ %@ per kWh · planned charging", time, price, currencySymbol)
    }

    func accessibilitySummary(minimum: Double, maximum: Double) -> String {
        let range = plan.map { plan in
            L10n.format("Planned window from %@", Format.shortTime(date: plan.start, timeZone: calendar.timeZone))
        } ?? ""
        return L10n.format("Between %@ and %@ %@ per kWh. %@",
                           Format.number(minimum, decimals: 2), Format.number(maximum, decimals: 2), currencySymbol, range)
    }
}
