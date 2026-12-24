import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// A chart with a menu above it that names the current view and offers the others.
struct ChartSwitcher<Standard: View, Alternative: View>: View {
    let chart: LogChart
    let standard: () -> Standard
    let alternative: (LogChartView) -> Alternative
    @Environment(\.preferencesStore) private var preferences

    init(_ chart: LogChart, @ViewBuilder standard: @escaping () -> Standard,
         @ViewBuilder alternative: @escaping (LogChartView) -> Alternative) {
        self.chart = chart
        self.standard = standard
        self.alternative = alternative
    }

    var body: some View {
        StoredChartSwitcher(chart: chart, defaults: preferences.d, standard: standard, alternative: alternative)
    }
}

private struct StoredChartSwitcher<Standard: View, Alternative: View>: View {
    let chart: LogChart
    let standard: () -> Standard
    let alternative: (LogChartView) -> Alternative
    @AppStorage private var stored: String

    init(chart: LogChart, defaults: UserDefaults, standard: @escaping () -> Standard,
         alternative: @escaping (LogChartView) -> Alternative) {
        self.chart = chart
        self.standard = standard
        self.alternative = alternative
        _stored = AppStorage(wrappedValue: "", chart.storageKey, store: defaults)
    }

    var body: some View {
        let current = chart.view(stored: stored)
        VStack(alignment: .leading, spacing: 8) {
            Menu {
                Picker(L10n.text("Chart view"), selection: Binding(get: { current }, set: { stored = $0.rawValue })) {
                    ForEach(chart.views, id: \.self) { Text($0.title).tag($0) }
                }
                .pickerStyle(.inline)
                .labelsHidden()
            } label: {
                Text(current.title).hisType(.caption, weight: .medium)
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.visible)
            .fixedSize()
            // A borderless menu insets its label; this puts it back on the card's text edge.
            .padding(.leading, -3)
            .help(L10n.text("Chart view"))
            .accessibilityLabel(L10n.text("Chart view"))
            .accessibilityValue(current.title)
            if current == chart.views[0] { standard() } else { alternative(current) }
        }
    }
}

struct ChartViewUnavailable: View {
    var text = L10n.text("Not enough data for this view yet.")

    var body: some View {
        Text(text)
            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.vertical, 12)
    }
}

/// What the chart below it shows, in words, with the figures behind it.
struct ChartHeadline: View {
    let title: String
    var detail: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(title).hisType(.display).foregroundStyle(HisingenTheme.ink)
                .lineLimit(2).minimumScaleFactor(0.7)
            if let detail {
                Text(detail).hisType(.body).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted)
            }
        }
        .fixedSize(horizontal: false, vertical: true)
        .accessibilityElement(children: .combine)
    }
}

/// A caption under a chart view.
struct ChartViewNote: View {
    let text: String

    var body: some View {
        Text(text)
            .hisType(.micro).foregroundStyle(.secondary)
            .hisCaptionLeading()
            .fixedSize(horizontal: false, vertical: true)
    }
}

// MARK: - Heat grid

/// Rows by columns of blocks, a stronger shade for more. Pointing at a block replaces the summary line.
struct HistoryHeatGrid: View {
    let title: String
    let summary: String
    let rows: [String]
    let columns: Int
    let columnLabels: [(column: Int, text: String)]
    var rowHeight: CGFloat = 15
    var color: (Int, Int) -> Color = { _, _ in HisingenTheme.chartInfo }
    /// 0 to 1, or `nil` for a block that does not exist.
    let level: (Int, Int) -> Double?
    let readout: (Int, Int) -> String
    /// What VoiceOver says for a whole row.
    let spokenRow: (Int) -> String

    @State private var pointed: (row: Int, column: Int)?
    @ScaledMetric(relativeTo: .caption) private var scale: CGFloat = 1

    var body: some View {
        let height = rowHeight * scale
        VStack(alignment: .leading, spacing: 6) {
            Group {
                if let pointed, level(pointed.row, pointed.column) != nil {
                    Text(readout(pointed.row, pointed.column)).historyScrubCallout()
                } else {
                    Text(summary).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            .frame(maxWidth: .infinity, minHeight: 22, alignment: .leading)
            Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 4) {
                GridRow {
                    VStack(alignment: .leading, spacing: 0) {
                        ForEach(Array(rows.enumerated()), id: \.offset) { _, name in
                            Text(name).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                                .lineLimit(1).fixedSize().frame(height: height)
                        }
                    }
                    blocks.frame(height: height * CGFloat(rows.count))
                }
                GridRow {
                    Color.clear.frame(width: 0, height: 0)
                    GeometryReader { geometry in
                        let width = geometry.size.width / CGFloat(max(1, columns))
                        ForEach(Array(columnLabels.enumerated()), id: \.offset) { _, label in
                            Text(label.text).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                                .fixedSize()
                                .offset(x: width * CGFloat(label.column))
                        }
                    }
                    .frame(height: 14 * scale)
                }
            }
            .accessibilityHidden(true)
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(title)
        .accessibilityChildren {
            ForEach(rows.indices, id: \.self) { row in
                Text("\(rows[row]): \(spokenRow(row))")
            }
        }
    }

    private var blocks: some View {
        GeometryReader { geometry in
            let width = geometry.size.width / CGFloat(max(1, columns))
            let height = geometry.size.height / CGFloat(max(1, rows.count))
            let gap: CGFloat = width < 5 ? 0.5 : 2
            Canvas { context, _ in
                for row in rows.indices {
                    for column in 0..<columns {
                        guard let value = level(row, column) else { continue }
                        let block = CGRect(x: CGFloat(column) * width, y: CGFloat(row) * height,
                                           width: max(0.5, width - gap), height: max(0.5, height - 2))
                        context.fill(Path(block), with: .color(color(row, column).opacity(0.08 + 0.92 * min(1, max(0, value)))))
                        if let pointed, pointed.row == row, pointed.column == column {
                            context.stroke(Path(block), with: .color(HisingenTheme.ink), lineWidth: 1)
                        }
                    }
                }
            }
            .contentShape(Rectangle())
            .onContinuousHover { phase in
                guard case .active(let point) = phase, width > 0, height > 0 else { pointed = nil; return }
                let row = Int(point.y / height), column = Int(point.x / width)
                pointed = rows.indices.contains(row) && (0..<columns).contains(column) ? (row, column) : nil
            }
        }
    }
}

/// One block per day, a column per week and a row per weekday.
struct HistoryDayCalendar: View {
    let title: String
    let summary: String
    let values: [Date: Double]
    /// The value drawn at full strength.
    let maximum: Double
    var color: (Double) -> Color = { _ in HisingenTheme.chartInfo }
    let format: (Double) -> String
    var missing = L10n.text("No samples")

    static let longestSpan = 53

    var body: some View {
        let calendar = Self.calendar
        let days = values.keys.sorted()
        if let first = days.first, let last = days.last,
           let lastWeek = calendar.dateInterval(of: .weekOfYear, for: last)?.start,
           let firstWeek = calendar.dateInterval(of: .weekOfYear, for: first)?.start {
            let all = (calendar.dateComponents([.day], from: firstWeek, to: lastWeek).day ?? 0) / 7 + 1
            let weeks = min(Self.longestSpan, all)
            let start = calendar.date(byAdding: .day, value: (all - weeks) * 7, to: firstWeek) ?? firstWeek
            let date: (Int, Int) -> Date = { row, column in
                calendar.date(byAdding: .day, value: column * 7 + row, to: start) ?? start
            }
            HistoryHeatGrid(
                title: title, summary: summary, rows: HistoryDayCalendar.weekdays(calendar), columns: weeks,
                columnLabels: labels(weeks: weeks, date: date),
                color: { color(values[date($0, $1)] ?? 0) },
                level: { row, column in
                    let day = date(row, column)
                    guard day >= first, day <= last else { return nil }
                    return (values[day] ?? 0) / max(maximum, .ulpOfOne)
                },
                readout: { row, column in
                    let day = date(row, column)
                    return "\(Format.dateFormatter.string(from: day)) · \(values[day].map(format) ?? missing)"
                },
                spokenRow: { row in
                    let found = (0..<weeks).compactMap { values[date(row, $0)] }
                    return found.isEmpty ? missing : format(found.reduce(0, +) / Double(found.count))
                })
        }
    }

    /// The reader's own week start, with weekday names in the chosen language.
    static var calendar: Calendar {
        var calendar = Calendar.current
        let firstWeekday = calendar.firstWeekday
        calendar.locale = L10n.dateLocale
        calendar.firstWeekday = firstWeekday
        return calendar
    }

    static func weekdays(_ calendar: Calendar) -> [String] {
        let names = calendar.shortWeekdaySymbols
        return (0..<7).map { names[($0 + calendar.firstWeekday - 1) % 7] }
    }

    /// The date of each week while there is room, otherwise the month wherever a new one begins.
    private func labels(weeks: Int, date: (Int, Int) -> Date) -> [(column: Int, text: String)] {
        let style = Date.FormatStyle().locale(L10n.clockLocale)
        if weeks <= 8 { return (0..<weeks).map { ($0, date(0, $0).formatted(style.month(.abbreviated).day())) } }
        var result: [(column: Int, text: String)] = []
        var month = -1
        for column in 0..<weeks {
            let day = date(0, column)
            let current = Calendar.current.component(.month, from: day)
            if current != month, column - (result.last?.column ?? -10) >= 4 {
                result.append((column, day.formatted(style.month(.abbreviated))))
            }
            month = current
        }
        if let last = result.last, last.column > weeks - 3 { result.removeLast() }
        return result
    }
}

// MARK: - Horizontal bars

struct HistoryRankedBars: View {
    struct Row: Identifiable {
        let id: String
        let title: String
        let value: Double
        let text: String
        /// The chart's own colour when `nil`.
        var color: Color?
        var marker: Double?
    }

    let rows: [Row]
    var maximum: Double?

    @ScaledMetric(relativeTo: .caption) private var barHeight: CGFloat = 12

    var body: some View {
        let top = max(maximum ?? 0, rows.map { max($0.value, $0.marker ?? 0) }.max() ?? 0, .ulpOfOne)
        Grid(alignment: .leading, horizontalSpacing: 10, verticalSpacing: 8) {
            ForEach(rows) { row in
                GridRow {
                    Text(row.title).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                        .lineLimit(1).frame(maxWidth: 170, alignment: .leading).fixedSize(horizontal: true, vertical: false)
                    GeometryReader { geometry in
                        Rectangle().fill(row.color ?? HisingenTheme.chartInfo)
                            .frame(width: max(1, geometry.size.width * row.value / top))
                        if let marker = row.marker {
                            Rectangle().fill(HisingenTheme.ink).frame(width: 2, height: barHeight + 6)
                                .offset(x: geometry.size.width * marker / top - 1, y: -3)
                        }
                    }
                    .frame(height: barHeight)
                    Text(row.text).hisType(.caption, weight: .medium).monospacedDigit()
                        .foregroundStyle(HisingenTheme.ink).fixedSize()
                        .gridColumnAlignment(.trailing)
                }
                .accessibilityElement(children: .combine)
                .accessibilityLabel("\(row.title), \(row.text)")
            }
        }
        .padding(.vertical, 4)
    }
}

/// One bar cut into shares, with every share named below it in the same order.
struct HistoryShareBar: View {
    struct Share: Identifiable {
        let title: String
        let value: Double
        let color: Color
        var id: String { title }
    }

    var title: String?
    let shares: [Share]
    var showsLegend = true

    static var colors: [Color] {
        [HisingenTheme.chartInfo, HisingenTheme.chartAttention, HisingenTheme.chartPositive, HisingenTheme.chartHealth,
         HisingenTheme.inkMuted.opacity(0.4)]
    }

    var body: some View {
        let total = max(shares.reduce(0) { $0 + $1.value }, .ulpOfOne)
        VStack(alignment: .leading, spacing: 6) {
            if let title { Text(title).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted) }
            GeometryReader { geometry in
                let width = geometry.size.width - 2 * CGFloat(max(0, shares.count - 1))
                HStack(spacing: 2) {
                    ForEach(shares) { share in
                        Rectangle().fill(share.color).frame(width: max(0, width * share.value / total))
                    }
                }
            }
            .frame(height: 18)
            .accessibilityElement()
            .accessibilityLabel(title ?? "")
            .accessibilityValue(shares.map { "\($0.title) \(Format.percent($0.value / total * 100, decimals: 0))" }
                .joined(separator: ", "))
            if showsLegend { HistoryShareLegend(items: shares.map { ($0.title, $0.color, Format.percent($0.value / total * 100, decimals: 0)) }) }
        }
    }
}

struct HistoryShareLegend: View {
    let items: [(title: String, color: Color, text: String?)]

    var body: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 120), alignment: .leading)], alignment: .leading, spacing: 4) {
            ForEach(Array(items.enumerated()), id: \.offset) { _, item in
                HistoryChartLegendItem(color: item.color, label: item.text.map { "\(item.title) \($0)" } ?? item.title, band: true)
                    .lineLimit(1)
            }
        }
        .accessibilityHidden(items.contains { $0.text != nil })
    }
}

// MARK: - Vertical charts

/// Lowest to highest per day or week, with a line at the typical value when asked for.
struct HistorySpanChart: View {
    let title: String
    let spans: [HistoryInsights.Spread]
    let unit: Calendar.Component
    let yUnit: String
    var domain: ClosedRange<Double>?
    var showsTypical = false
    var color: Color = HisingenTheme.chartInfo
    let height: CGFloat
    let format: (Double) -> String

    var body: some View {
        let low = spans.map(\.low).min() ?? 0, high = spans.map(\.high).max() ?? 1
        let pad = max((high - low) * 0.1, 0.5)
        HistoryScrubChart(items: spans, date: { $0.start }, ruleUnit: unit, callout: { span in
            "\(Format.dateFormatter.string(from: span.start)) · \(L10n.format("%@ to %@", format(span.low), format(span.high)))"
        }, value: { $0.high },
           source: L10n.text("Calculated from recorded readings"),
           spacing: .every(unit == .day ? 86_400 : 604_800)) {
            ForEach(spans) { span in
                BarMark(x: .value(L10n.text("Date"), span.start, unit: unit),
                        yStart: .value(title, span.low), yEnd: .value(title, max(span.high, span.low + (high - low) * 0.008)),
                        width: .ratio(0.7))
                    .foregroundStyle(color.opacity(showsTypical ? 0.4 : 1))
                if showsTypical {
                    RuleMark(xStart: .value(L10n.text("Date"), edge(span, 0.1)), xEnd: .value(L10n.text("Date"), edge(span, 0.9)),
                             y: .value(title, span.typical))
                        .foregroundStyle(HisingenTheme.ink)
                        .lineStyle(StrokeStyle(lineWidth: 2))
                }
            }
        }
        .chartYScale(domain: domain ?? (low - pad)...(high + pad))
        .historyTimeAxis(spanning: spans.map(\.start))
        .historyYAxis(yUnit)
        .frame(height: height)
        .accessibilityLabel(title)
        .accessibilityValue(chartAccessibilityValue(points: spans.map(\.typical)))
        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(title: title, yLabel: yUnit, series: [
            .init(name: L10n.text("Low"), points: spans.map { ($0.start, $0.low) }),
            .init(name: L10n.text("High"), points: spans.map { ($0.start, $0.high) })
        ]))
    }

    private func edge(_ span: HistoryInsights.Spread, _ fraction: Double) -> Date {
        let length = Calendar.current.dateInterval(of: unit, for: span.start)?.duration ?? 86_400
        return span.start.addingTimeInterval(length * fraction)
    }
}

/// Bars over named buckets with the value written above each. Values may be negative, for
/// differences around a zero line.
struct HistoryColumnChart: View {
    struct Column: Identifiable {
        let id: Int
        let title: String
        let value: Double
        let text: String
        /// The chart's own colour when `nil`.
        var color: Color?
    }

    let title: String
    let xLabel: String
    let yLabel: String
    let columns: [Column]
    let height: CGFloat

    var body: some View {
        let low = min(0, columns.map(\.value).min() ?? 0), high = max(0, columns.map(\.value).max() ?? 1)
        let reach = max(high - low, .ulpOfOne)
        let every = max(1, Int((Double(columns.count) / 10).rounded(.up)))
        Chart {
            ForEach(columns) { column in
                // A ratio width has no meaning on a numeric axis: the bar would be drawn with none.
                RectangleMark(xStart: .value(xLabel, Double(column.id) - 0.35), xEnd: .value(xLabel, Double(column.id) + 0.35),
                              yStart: .value(yLabel, 0), yEnd: .value(yLabel, column.value))
                    .foregroundStyle(column.color ?? HisingenTheme.chartInfo)
                    .annotation(position: column.value < 0 ? .bottom : .top, spacing: 2) {
                        if column.id.isMultiple(of: every) {
                            Text(column.text).hisType(.caption).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted).fixedSize()
                        }
                    }
            }
            if low < 0 { RuleMark(y: .value(yLabel, 0)).foregroundStyle(HisingenTheme.inkMuted).lineStyle(StrokeStyle(lineWidth: 1)) }
        }
        .chartXScale(domain: -0.5...(Double(max(1, columns.count)) - 0.5))
        .chartYScale(domain: (low < 0 ? low - reach * 0.2 : 0)...(high + reach * 0.2))
        .chartYAxis(.hidden)
        .chartXAxis {
            AxisMarks(values: columns.filter { $0.id.isMultiple(of: every) }.map { Double($0.id) }) { value in
                if let index = value.as(Double.self).map({ Int($0) }), columns.indices.contains(index) {
                    AxisTick().foregroundStyle(HisingenTheme.hairline)
                    AxisValueLabel(centered: false, anchor: .top, collisionResolution: .greedy, horizontalSpacing: 0) {
                        Text(columns[index].title).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                            .fixedSize().frame(width: 1)
                    }
                }
            }
        }
        .frame(height: height)
        .accessibilityLabel(title)
        .accessibilityValue(chartAccessibilityValue(points: columns.map(\.value)))
        .accessibilityChartDescriptor(CategoricalSeriesAXDescriptor(
            title: title, categoryLabel: xLabel, valueLabel: yLabel, categories: columns.map(\.title),
            series: [.init(name: yLabel, values: columns.map(\.value))]))
    }
}

/// Distance since the start of a month or year, against the period before it.
struct HistoryRunningChart: View {
    let title: String
    let current: (name: String, points: [HistoryInsights.RunningDistance])
    let previous: (name: String, points: [HistoryInsights.RunningDistance])
    let length: Int
    let ticks: [(day: Int, text: String)]
    let unit: DistanceUnit
    let height: CGFloat

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Chart {
                ForEach(previous.points, id: \.day) { point in
                    LineMark(x: .value(L10n.text("Day"), point.day), y: .value(L10n.text("Distance"), unit.convert(km: point.distanceKm)),
                             series: .value(L10n.text("Series"), "previous"))
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .lineStyle(StrokeStyle(lineWidth: 1.4, dash: [4, 3]))
                }
                ForEach(current.points, id: \.day) { point in
                    LineMark(x: .value(L10n.text("Day"), point.day), y: .value(L10n.text("Distance"), unit.convert(km: point.distanceKm)),
                             series: .value(L10n.text("Series"), "current"))
                        .foregroundStyle(HisingenTheme.chartInfo)
                        .lineStyle(StrokeStyle(lineWidth: 2))
                }
                if let last = current.points.last {
                    PointMark(x: .value(L10n.text("Day"), last.day), y: .value(L10n.text("Distance"), unit.convert(km: last.distanceKm)))
                        .symbolSize(28).foregroundStyle(HisingenTheme.chartInfo)
                }
            }
            .chartXScale(domain: 0...max(1, length - 1))
            .chartXAxis {
                AxisMarks(values: ticks.map(\.day)) { value in
                    AxisGridLine().foregroundStyle(HisingenTheme.hairline)
                    if let day = value.as(Int.self), let tick = ticks.first(where: { $0.day == day }) {
                        AxisValueLabel(anchor: day == 0 ? .topLeading : day >= length - 2 ? .topTrailing : .top,
                                       collisionResolution: .greedy) {
                            Text(tick.text).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted).fixedSize()
                        }
                    }
                }
            }
            .historyYAxis(unit.suffix)
            .frame(height: height)
            .accessibilityLabel(title)
            .accessibilityValue(chartAccessibilityValue(points: current.points.map { unit.convert(km: $0.distanceKm) }))
            .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
                title: title, xLabel: L10n.text("Day"), yLabel: unit.suffix,
                series: [current, previous].map { line in
                    .init(name: line.name, points: line.points.map { (Double($0.day + 1), unit.convert(km: $0.distanceKm)) })
                }))
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.chartInfo, label: legend(current))
                if !previous.points.isEmpty { HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: legend(previous), dashed: true) }
                Spacer()
            }
        }
    }

    private func legend(_ line: (name: String, points: [HistoryInsights.RunningDistance])) -> String {
        "\(line.name) \(Format.distance(km: line.points.last?.distanceKm ?? 0, decimals: 0, unit: unit, grouped: true))"
    }
}
