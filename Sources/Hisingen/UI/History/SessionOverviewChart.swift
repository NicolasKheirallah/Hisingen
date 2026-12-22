import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// One charging session as a single chart: power as the shape, charge level and clock time under it,
/// and the price as a strip on the same time axis.
struct SessionOverviewChart: View {
    let curve: [HistoryInsights.ChargingCurvePoint]
    let prices: SessionPriceSeries?
    let currencySymbol: String
    let chartHeight: CGFloat

    @State private var scrub: Date?

    private static let gap = HistoryInsights.chargingCurveGapThreshold

    static func canDraw(_ curve: [HistoryInsights.ChargingCurvePoint]) -> Bool {
        curve.filter { ($0.powerKw ?? 0) > 0 }.count >= 3
    }

    var body: some View {
        let first = curve.first?.timestamp ?? Date()
        let domain = first...max(curve.last?.timestamp ?? first, first.addingTimeInterval(60))
        let shape = HistoryInsights.chargeShape(curve)
        let slots = SessionCurveCharts.visibleSlots(prices?.slots ?? [], in: domain)
        let hit = scrub.flatMap { HistoryInsights.sampleIndex(at: $0, in: curve) }.map { curve[$0] }
        VStack(alignment: .leading, spacing: 8) {
            ChartHeadline(title: L10n.format("%@ to %@", Format.percent(curve.first?.soc ?? 0), Format.percent(curve.last?.soc ?? 0)))
            // The reading under the pointer takes the summary's line, so the chart does not move.
            Group {
                if let hit {
                    Text(SessionCurveCharts.reading(hit, prices: prices, currencySymbol: currencySymbol)).historyScrubCallout()
                } else if let shape {
                    Text(Self.summary(shape)).hisType(.body).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            .frame(maxWidth: .infinity, minHeight: 22, alignment: .leading)
            powerChart(domain: domain, shape: shape, hit: hit)
            if !slots.isEmpty, let prices {
                priceStrip(slots, domain: domain, hit: hit)
                Text(SessionCurveCharts.priceBasisNote(prices.basis))
                    .hisType(.micro).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    static func summary(_ shape: HistoryInsights.ChargeShape) -> String {
        switch shape {
        case .steady(let power, let soc?, _):
            return L10n.format("Steady at %@, slower from %@", Format.powerKw(power), Format.percent(soc))
        case .steady(let power, nil, _):
            return L10n.format("Steady at %@", Format.powerKw(power))
        case .peak(let power, let soc):
            return L10n.format("Peaked at %@ with the battery at %@", Format.powerKw(power), Format.percent(soc))
        }
    }

    private func powerChart(domain: ClosedRange<Date>, shape: HistoryInsights.ChargeShape?,
                            hit: HistoryInsights.ChargingCurvePoint?) -> some View {
        let points = curve.filter { $0.powerKw != nil }
        let runs = HistoryInsights.segments(of: points, maxGap: Self.gap, timestamp: { $0.timestamp })
        let peak = points.compactMap(\.powerKw).max() ?? 1
        let span = domain.upperBound.timeIntervalSince(domain.lowerBound)
        let ticks = (0...3).map { domain.lowerBound.addingTimeInterval(span * Double($0) / 3) }
        return Chart {
            ForEach(Array(runs.enumerated()), id: \.offset) { index, run in
                ForEach(run) { point in
                    powerMarks(point, run: index)
                }
            }
            if case .steady(_, _, let slows?) = shape {
                RuleMark(x: .value(L10n.text("Time"), slows))
                    .foregroundStyle(HisingenTheme.inkMuted).lineStyle(StrokeStyle(lineWidth: 1, dash: [2, 3]))
            }
            if let hit {
                RuleMark(x: .value(L10n.text("Time"), hit.timestamp)).foregroundStyle(HisingenTheme.ink.opacity(0.4))
            }
        }
        .chartXScale(domain: domain)
        .chartYScale(domain: 0...(peak * 1.05))
        .chartXSelection(value: $scrub)
        .chartYAxis(.hidden)
        .chartXAxis {
            AxisMarks(values: ticks) { value in
                AxisValueLabel(anchor: value.index == 0 ? .topLeading : value.index == 3 ? .topTrailing : .top,
                               collisionResolution: .disabled) {
                    if let date = value.as(Date.self) {
                        tickLabel(date, alignment: value.index == 0 ? .leading : value.index == 3 ? .trailing : .center)
                    }
                }
            }
        }
        .frame(height: chartHeight * 1.2)
        .accessibilityLabel(L10n.text("Charging curve power chart"))
        .accessibilityValue(chartAccessibilityValue(points: points.map { $0.powerKw ?? 0 }))
        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
            title: L10n.text("Power"), yLabel: "kW", points: points.map { ($0.timestamp, $0.powerKw ?? 0) }))
    }

    @ChartContentBuilder
    private func powerMarks(_ point: HistoryInsights.ChargingCurvePoint, run: Int) -> some ChartContent {
        AreaMark(x: .value(L10n.text("Time"), point.timestamp), y: .value(L10n.text("Power"), point.powerKw ?? 0),
                 series: .value(L10n.text("Segment"), run))
            .foregroundStyle(HistoryChartColor.power.opacity(0.2)).interpolationMethod(.stepEnd)
        LineMark(x: .value(L10n.text("Time"), point.timestamp), y: .value(L10n.text("Power"), point.powerKw ?? 0),
                 series: .value(L10n.text("Segment"), run))
            .foregroundStyle(HistoryChartColor.power).lineStyle(StrokeStyle(lineWidth: 2)).interpolationMethod(.stepEnd)
    }

    private func tickLabel(_ date: Date, alignment: HorizontalAlignment) -> some View {
        VStack(alignment: alignment, spacing: 1) {
            if let index = HistoryInsights.sampleIndex(at: date, in: curve) {
                Text(Format.percent(curve[index].soc)).foregroundStyle(HisingenTheme.ink)
            }
            Text(Format.shortTime(date: date)).foregroundStyle(HisingenTheme.inkMuted)
        }
        .hisType(.caption).monospacedDigit().fixedSize()
    }

    private func priceStrip(_ slots: [HomePricePoint], domain: ClosedRange<Date>,
                            hit: HistoryInsights.ChargingCurvePoint?) -> some View {
        let low = slots.map(\.pricePerKwh).min() ?? 0, high = slots.map(\.pricePerKwh).max() ?? 0
        let unit = currencySymbol.isEmpty ? L10n.text("Price") : "\(currencySymbol)/kWh"
        let gap = domain.upperBound.timeIntervalSince(domain.lowerBound) * 0.002
        return VStack(alignment: .leading, spacing: 5) {
            Chart {
                ForEach(Array(slots.enumerated()), id: \.offset) { _, slot in
                    RectangleMark(xStart: .value(L10n.text("Time"), max(slot.start, domain.lowerBound)),
                                  xEnd: .value(L10n.text("Time"), min(slot.end, domain.upperBound).addingTimeInterval(-gap)),
                                  yStart: .value(L10n.text("Price"), 0), yEnd: .value(L10n.text("Price"), 1))
                        .foregroundStyle(HisingenTheme.chartInfo.opacity(high > low ? 0.18 + 0.82 * (slot.pricePerKwh - low) / (high - low) : 0.5))
                }
                if let hit {
                    RuleMark(x: .value(L10n.text("Time"), hit.timestamp)).foregroundStyle(HistoryChartColor.power)
                }
            }
            .chartXScale(domain: domain)
            .chartYScale(domain: 0...1)
            .chartXSelection(value: $scrub)
            .chartXAxis(.hidden).chartYAxis(.hidden)
            .frame(height: 12)
            .accessibilityLabel(L10n.text("Price per kWh"))
            .accessibilityValue(chartAccessibilityValue(points: slots.map(\.pricePerKwh)))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("Price"), yLabel: unit, points: slots.map { ($0.start, $0.pricePerKwh) },
                valueFormat: { Format.number($0, decimals: 2) }))
            HStack {
                Text(high > low ? L10n.text("Price per kWh, a stronger shade for a higher price") : L10n.text("Price per kWh"))
                Spacer(minLength: 8)
                Text(high > low ? L10n.format("%@ to %@", Format.number(low, decimals: 2), Format.currency(high, symbol: currencySymbol))
                    : Format.currency(high, symbol: currencySymbol)).monospacedDigit()
            }
            .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
        }
    }
}
