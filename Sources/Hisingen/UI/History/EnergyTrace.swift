import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The level each charge started and ended at, drawn in the style chosen in Settings.
struct EnergyTrace: View {
    let sessions: [HistoricalChargingSession]
    let window: ClosedRange<Date>?
    var style: ChargeLevelChartStyle = .automatic
    @ScaledMetric(relativeTo: .caption) private var plotHeight: CGFloat = 154
    @State private var pointedDate: Date?
    @State private var pointedSlot: Double?

    /// More bars than this and each one is thinner than the gap beside it.
    static let perChargeLimit = 60

    struct Charge: Identifiable, Equatable {
        let id: String
        let start: Date
        let end: Date
        let from: Double
        let to: Double
    }

    nonisolated static func charges(_ sessions: [HistoricalChargingSession], in window: ClosedRange<Date>?) -> [Charge] {
        sessions.compactMap { session -> Charge? in
            guard let end = session.endedAt, let to = session.endSoc, end >= session.startedAt,
                  (0...100).contains(session.startSoc), (0...100).contains(to) else { return nil }
            if let window, !window.contains(session.startedAt) || !window.contains(end) { return nil }
            return Charge(id: session.id, start: session.startedAt, end: end, from: session.startSoc, to: to)
        }
        .sorted { $0.start < $1.start }
    }

    var body: some View {
        let charges = Self.charges(sessions, in: window)
        VStack(alignment: .leading, spacing: 7) {
            Text(L10n.text("Charge level"))
                .hisType(.subhead, weight: .medium)
                .foregroundStyle(HisingenTheme.ink)
                .accessibilityAddTraits(.isHeader)
            if let first = charges.first, let latest = charges.max(by: { $0.end < $1.end }) {
                let lower = window?.lowerBound ?? first.start
                let upper = max(window?.upperBound ?? latest.end, lower.addingTimeInterval(5 * 60))
                let drawn = style.resolved(forDays: upper.timeIntervalSince(lower) / 86_400)
                Group {
                    switch drawn {
                    case .timeline: timelineChart(charges, lower: lower, upper: upper)
                    case .perCharge: perChargeChart(Array(charges.suffix(Self.perChargeLimit)))
                    case .habits: habitsChart(charges)
                    case .automatic, .dailyBars: dailyChart(charges, lower: lower, upper: upper)
                    }
                }
                .frame(height: plotHeight)
                .accessibilityLabel(L10n.text("Battery at the start and end of each charge."))
                .accessibilityValue(accessibilitySummary(charges))
                footer(latest: latest, drawn: drawn, count: charges.count)
            } else {
                Text(L10n.text(sessions.isEmpty ? "No charging sessions in this period." : "No complete charge readings in this period."))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .onChange(of: style) { _, _ in clearPointer() }
        .onChange(of: window) { _, _ in clearPointer() }
    }

    private func clearPointer() {
        pointedDate = nil
        pointedSlot = nil
    }

    // MARK: - Daily range bars

    /// A charge's place in its day. Charges whose levels overlap sit side by side, so one never
    /// hides the other; charges that follow on from each other share a column.
    struct DayBar: Identifiable, Equatable {
        let charge: Charge
        let day: Date
        let lane: Int
        let lanes: Int
        var id: String { charge.id }
    }

    nonisolated static func dayBars(_ charges: [Charge], calendar: Calendar = .current) -> [DayBar] {
        Dictionary(grouping: charges) { calendar.startOfDay(for: $0.start) }.flatMap { day, sameDay -> [DayBar] in
            var lanes: [[Charge]] = []
            let placed = sameDay.sorted { $0.start < $1.start }.map { charge -> (Charge, Int) in
                let free = lanes.firstIndex { lane in
                    lane.allSatisfy { max($0.from, $0.to) <= min(charge.from, charge.to)
                        || max(charge.from, charge.to) <= min($0.from, $0.to) }
                }
                if let free { lanes[free].append(charge) } else { lanes.append([charge]) }
                return (charge, free ?? lanes.count - 1)
            }
            return placed.map { DayBar(charge: $0.0, day: day, lane: $0.1, lanes: lanes.count) }
        }
        .sorted { $0.charge.start < $1.charge.start }
    }

    private func dailyChart(_ charges: [Charge], lower: Date, upper: Date) -> some View {
        let calendar = Calendar.current
        let first = calendar.startOfDay(for: lower)
        let last = calendar.date(byAdding: .day, value: 1, to: calendar.startOfDay(for: upper)) ?? upper
        let days = max(1, calendar.dateComponents([.day], from: first, to: last).day ?? 1)
        // Air between columns while there is room for it; a year of days needs every point.
        let inset = days > 120 ? 0 : days > 14 ? 0.15 : 0.3
        let step = max(1, Int((Double(days) / 5).rounded(.up)))
        let noons = stride(from: 0, to: days, by: step).compactMap {
            calendar.date(byAdding: .hour, value: 12, to: calendar.date(byAdding: .day, value: $0, to: first) ?? first)
        }
        let levels = levelDomain(charges)
        let pointed = pointedDate.map { calendar.startOfDay(for: $0) }
        let hits = pointed.map { day in charges.filter { calendar.isDate($0.start, inSameDayAs: day) } } ?? []

        return Chart {
            ForEach(Self.dayBars(charges)) { bar in
                // Side-by-side bars need a column wide enough to split.
                let lanes = days > 120 ? 1 : bar.lanes
                let width = 86_400 * (1 - 2 * inset) / Double(lanes)
                let left = bar.day.addingTimeInterval(86_400 * inset + (lanes > 1 ? width * Double(bar.lane) : 0))
                rangeBar(bar.charge, from: .value(L10n.text("Date"), left),
                         to: .value(L10n.text("Date"), left.addingTimeInterval(width * (lanes > 1 ? 0.88 : 1))),
                         dimmed: !hits.isEmpty && !hits.contains(bar.charge))
            }
            if let pointed, !hits.isEmpty {
                pointer(at: .value(L10n.text("Date"), pointed.addingTimeInterval(43_200)), hits)
            }
        }
        .chartXScale(domain: first...last)
        .chartXSelection(value: $pointedDate)
        .chartYScale(domain: levels, range: .plotDimension(startPadding: 2, endPadding: 6))
        .chartXAxis {
            AxisMarks(values: noons) {
                timeMark($0, domain: first...last,
                         format: HistoryTimeAxis.format(span: max(4 * 86_400, last.timeIntervalSince(first))))
            }
        }
        .chartYAxis { levelMarks(levels) }
        .accessibilityChartDescriptor(levelDescriptor(charges))
    }

    // MARK: - Battery timeline

    /// Neighbouring charges to join with an estimated line. The battery only falls between charges,
    /// so a later charge that starts higher means one went unrecorded and the line would be wrong.
    nonisolated static func drives(_ charges: [Charge]) -> [(from: Charge, to: Charge)] {
        zip(charges, charges.dropFirst()).filter { $1.from <= $0.to + 1 && $1.start >= $0.end }
            .map { (from: $0.0, to: $0.1) }
    }

    private func timelineChart(_ charges: [Charge], lower: Date, upper: Date) -> some View {
        let levels = levelDomain(charges)
        let span = upper.timeIntervalSince(lower)
        let hit = pointedDate.flatMap { date in
            charges.min { Self.distance(from: date, to: $0) < Self.distance(from: date, to: $1) }
        }
        return Chart {
            ForEach(Self.drives(charges), id: \.from.id) { pair in
                segment(pair.from.end, pair.from.to, pair.to.start, pair.to.from, series: "between-\(pair.from.id)")
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .lineStyle(StrokeStyle(lineWidth: 1, dash: [3, 3]))
                    .accessibilityHidden(true)
            }
            ForEach(charges) { charge in
                segment(charge.start, charge.from, charge.end, charge.to, series: charge.id)
                    .foregroundStyle(HisingenTheme.accent)
                    .lineStyle(StrokeStyle(lineWidth: 2.5))
                    .accessibilityLabel(Text(Format.dateTimeFormatter.string(from: charge.end)))
                    .accessibilityValue(Text(chargeRange(charge)))
            }
            if let hit { pointer(at: .value(L10n.text("Date"), hit.end), [hit]) }
        }
        .chartXScale(domain: lower...upper, range: .plotDimension(startPadding: 6, endPadding: 6))
        .chartXSelection(value: $pointedDate)
        .chartYScale(domain: levels, range: .plotDimension(startPadding: 2, endPadding: 6))
        .chartXAxis {
            AxisMarks(values: .automatic(desiredCount: 4)) {
                timeMark($0, domain: lower...upper, format: HistoryTimeAxis.format(span: span))
            }
        }
        .chartYAxis { levelMarks(levels) }
        .accessibilityChartDescriptor(levelDescriptor(charges))
    }

    private static func distance(from date: Date, to charge: Charge) -> TimeInterval {
        max(0, charge.start.timeIntervalSince(date), date.timeIntervalSince(charge.end))
    }

    @ChartContentBuilder
    private func segment(_ start: Date, _ from: Double, _ end: Date, _ to: Double, series: String) -> some ChartContent {
        LineMark(x: .value(L10n.text("Date"), start), y: .value(L10n.text("Charge level"), from),
                 series: .value(L10n.text("Session"), series))
        LineMark(x: .value(L10n.text("Date"), end), y: .value(L10n.text("Charge level"), to),
                 series: .value(L10n.text("Session"), series))
    }

    // MARK: - One bar per charge

    private func perChargeChart(_ charges: [Charge]) -> some View {
        let levels = levelDomain(charges)
        // A few charges keep the width they would have among a dozen, instead of filling the card.
        let slots = Double(max(charges.count, 12))
        let origin = slots - Double(charges.count)
        let hit = pointedSlot.flatMap { slot -> Int? in
            let index = Int((slot - origin).rounded(.down))
            return charges.indices.contains(index) ? index : nil
        }
        let labelled = Set([0, charges.count - 1])
        let format = HistoryTimeAxis.format(span: max(4 * 86_400, charges.last?.start.timeIntervalSince(charges[0].start) ?? 0))
        return Chart {
            ForEach(Array(charges.enumerated()), id: \.element.id) { index, charge in
                let left = origin + Double(index)
                rangeBar(charge, from: .value(L10n.text("Session"), left + 0.15),
                         to: .value(L10n.text("Session"), left + 0.85), dimmed: hit != nil && hit != index)
            }
            if let hit {
                pointer(at: .value(L10n.text("Session"), origin + Double(hit) + 0.5), [charges[hit]])
            }
        }
        .chartXScale(domain: 0...slots)
        .chartXSelection(value: $pointedSlot)
        .chartYScale(domain: levels, range: .plotDimension(startPadding: 2, endPadding: 6))
        .chartXAxis {
            AxisMarks(values: labelled.sorted().map { origin + Double($0) + 0.5 }) { value in
                if let slot = value.as(Double.self) {
                    let index = Int(slot - origin)
                    if charges.indices.contains(index) {
                        AxisValueLabel(anchor: slot / slots > 0.88 ? .topTrailing : slot / slots < 0.12 ? .topLeading : .top,
                                       collisionResolution: .greedy) {
                            axisText(charges[index].start.formatted(format))
                        }
                    }
                }
            }
        }
        .chartYAxis { levelMarks(levels) }
        .accessibilityChartDescriptor(levelDescriptor(charges))
    }

    // MARK: - Charging habits

    /// How many charges start and end in each fifth of the battery. 100% belongs to the top one.
    nonisolated static func habits(_ charges: [Charge]) -> (starts: [Int], ends: [Int]) {
        var starts = [Int](repeating: 0, count: 5), ends = starts
        for charge in charges {
            starts[min(4, Int(charge.from / 20))] += 1
            ends[min(4, Int(charge.to / 20))] += 1
        }
        return (starts, ends)
    }

    private func habitsChart(_ charges: [Charge]) -> some View {
        let counts = Self.habits(charges)
        let ranges = ["0–19%", "20–39%", "40–59%", "60–79%", "80–100%"]
        let top = max(counts.starts.max() ?? 0, counts.ends.max() ?? 0, 1)
        return Chart {
            ForEach(ranges.indices, id: \.self) { index in
                habitBar(ranges[index], count: counts.starts[index], role: L10n.text("Start"), color: HisingenTheme.inkMuted)
                habitBar(ranges[index], count: counts.ends[index], role: L10n.text("End"), color: HisingenTheme.accent)
            }
        }
        .chartXScale(domain: ranges)
        .chartYScale(domain: 0...Double(top) * 1.15)
        .chartXAxis {
            AxisMarks { value in
                AxisValueLabel { if let range = value.as(String.self) { axisText(range) } }
            }
        }
        .chartYAxis(.hidden)
        .accessibilityChartDescriptor(CategoricalSeriesAXDescriptor(
            title: L10n.text("Charging habits"), categoryLabel: L10n.text("Charge level"), valueLabel: L10n.text("Charges"),
            categories: ranges,
            series: [.init(name: L10n.text("Start"), values: counts.starts.map(Double.init)),
                     .init(name: L10n.text("End"), values: counts.ends.map(Double.init))],
            valueFormat: { String(format: "%.0f", locale: L10n.displayLocale, $0) }))
    }

    private func habitBar(_ range: String, count: Int, role: String, color: Color) -> some ChartContent {
        BarMark(x: .value(L10n.text("Charge level"), range), y: .value(L10n.text("Charges"), count), width: .fixed(26))
            .position(by: .value(L10n.text("Session"), role), span: .fixed(56))
            .foregroundStyle(color)
            .annotation(position: .top, spacing: 2) { axisText(Format.number(Double(count), decimals: 0)) }
            .accessibilityLabel(Text("\(role), \(range)"))
            .accessibilityValue(Text(Format.number(Double(count), decimals: 0)))
    }

    // MARK: - Shared marks

    private func rangeBar<X: Plottable>(_ charge: Charge, from: PlottableValue<X>, to: PlottableValue<X>,
                                        dimmed: Bool) -> some ChartContent {
        let low = min(charge.from, charge.to), high = max(charge.from, charge.to)
        // A hair off the top keeps a charge apart from the one that carried on from it, and a
        // charge of a percent or less still shows.
        return RectangleMark(xStart: from, xEnd: to,
                             yStart: .value(L10n.text("Start"), low),
                             yEnd: .value(L10n.text("End"), max(high - 0.8, low + 0.8)))
            .foregroundStyle(HisingenTheme.accent.opacity(dimmed ? 0.4 : 1))
            .accessibilityLabel(Text(Format.dateTimeFormatter.string(from: charge.end)))
            .accessibilityValue(Text(chargeRange(charge)))
    }

    private func pointer<X: Plottable>(at x: PlottableValue<X>, _ charges: [Charge]) -> some ChartContent {
        RuleMark(x: x)
            .foregroundStyle(Color.primary.opacity(0.25))
            .annotation(position: .top, spacing: 0, overflowResolution: .init(x: .fit(to: .chart), y: .disabled)) {
                VStack(alignment: .leading, spacing: 2) {
                    ForEach(charges) { charge in
                        Text("\(Format.dateTimeFormatter.string(from: charge.start)) · \(chargeRange(charge))")
                    }
                }
                .fixedSize()
                .historyScrubCallout()
            }
    }

    /// Charge-level range of the plot. A trace whose charges all sit between 40 and 80% used to
    /// spend half its height on empty 0-40 and 80-100; a trace that spans most of the range keeps
    /// the full 0-100 ruling.
    private func levelDomain(_ charges: [Charge]) -> ClosedRange<Double> {
        guard let low = charges.map({ min($0.from, $0.to) }).min(),
              let high = charges.map({ max($0.from, $0.to) }).max(), high - low < 60 else { return 0...100 }
        var lower = max(0, (low - 5) / 10).rounded(.down) * 10
        var upper = min(100, ((high + 5) / 10).rounded(.up) * 10)
        if upper - lower < 20 { lower = max(0, upper - 20); upper = lower + 20 }
        return lower...min(100, upper)
    }

    private func levelMarks(_ levels: ClosedRange<Double>) -> some AxisContent {
        AxisMarks(position: .trailing, values: levels == 0...100 ? .stride(by: 25.0) : .automatic(desiredCount: 4)) { value in
            AxisGridLine().foregroundStyle(HisingenTheme.hairline)
            AxisValueLabel {
                if let level = value.as(Double.self) { axisText(Format.percent(level)) }
            }
        }
    }

    @AxisMarkBuilder
    private func timeMark(_ value: AxisValue, domain: ClosedRange<Date>, format: Date.FormatStyle) -> some AxisMark {
        AxisTick().foregroundStyle(HisingenTheme.hairline)
        if let date = value.as(Date.self) {
            let fraction = date.timeIntervalSince(domain.lowerBound) / domain.upperBound.timeIntervalSince(domain.lowerBound)
            let anchor: UnitPoint = fraction < 0.05 ? .topLeading : fraction > 0.92 ? .topTrailing : .top
            AxisValueLabel(centered: false, anchor: anchor, collisionResolution: .greedy, horizontalSpacing: 0) {
                // Charts sets a label beside its tick. A one-point frame centres it under the column; at zero Charts drops the label.
                if anchor == .top {
                    axisText(date.formatted(format)).frame(width: 1)
                } else {
                    axisText(date.formatted(format))
                }
            }
        }
    }

    private func axisText(_ text: String) -> some View {
        Text(text)
            .hisType(.label)
            .monospacedDigit()
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize()
    }

    private func levelDescriptor(_ charges: [Charge]) -> TimeSeriesAXDescriptor {
        TimeSeriesAXDescriptor(
            title: L10n.text("Battery at the start and end of each charge."),
            yLabel: "%",
            points: charges.flatMap { [($0.start, $0.from), ($0.end, $0.to)] },
            valueFormat: { String(format: "%.0f", locale: L10n.displayLocale, $0) }
        )
    }

    // MARK: - Footer

    private func footer(latest: Charge, drawn: ChargeLevelChartStyle, count: Int) -> some View {
        let last = Text(L10n.format("%@ · %@", L10n.text("Last Charge"), chargeRange(latest)))
            .monospacedDigit()
        return ViewThatFits(in: .horizontal) {
            HStack(spacing: 12) {
                legend(drawn, count: count)
                Spacer(minLength: 12)
                last
            }
            VStack(alignment: .leading, spacing: 6) {
                legend(drawn, count: count)
                last
            }
        }
        .hisType(.label)
        .foregroundStyle(HisingenTheme.inkMuted)
    }

    @ViewBuilder
    private func legend(_ drawn: ChargeLevelChartStyle, count: Int) -> some View {
        HStack(spacing: 12) {
            switch drawn {
            case .habits:
                HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Start"), band: true)
                HistoryChartLegendItem(color: HisingenTheme.accent, label: L10n.text("End"), band: true)
            case .timeline:
                HistoryChartLegendItem(color: HisingenTheme.accent, label: L10n.text("Charging"))
                HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Between charges, estimated"), dashed: true)
            case .perCharge where count > Self.perChargeLimit:
                Text(L10n.format("Latest %d charges", Self.perChargeLimit))
            case .automatic, .dailyBars, .perCharge:
                Text(L10n.text("Each bar runs from start to end level"))
            }
        }
    }

    private func chargeRange(_ charge: Charge) -> String {
        L10n.format("%@ to %@", Format.percent(charge.from), Format.percent(charge.to))
    }

    private func accessibilitySummary(_ charges: [Charge]) -> String {
        guard let lowest = charges.map(\.from).min(), let last = charges.max(by: { $0.end < $1.end }) else { return "" }
        return L10n.format("%d charges, lowest start %@, last ended at %@",
                           charges.count,
                           Format.percent(lowest), Format.percent(last.to))
    }
}
