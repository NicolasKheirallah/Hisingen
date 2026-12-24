import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – tyre pressure over the selected period. Only numeric readings are
// drawn. Vehicles that report warning levels alone (indirect TPMS) store no rows here, so the
// card stays hidden for them rather than showing an empty chart.
extension HistoryDashboardView {
    var tyreRecords: [TyrePressureRecord] { snapshot.tyrePressureRecords }

    /// The four tyres in a fixed order, with theme chart colours. Four series is the most the
    /// palette can separate, so no further hues are introduced here.
    private var tyreSeriesColors: [TyrePosition: Color] {
        [
            .frontLeft: HisingenTheme.chartInfo,
            .frontRight: HisingenTheme.chartPositive,
            .rearLeft: HisingenTheme.chartAttention,
            .rearRight: HisingenTheme.chartHealth
        ]
    }

    var tyrePressureCard: some View {
        let chronological = tyreRecords.sorted { $0.timestamp < $1.timestamp }
        let leak = TyrePressureTrend.slowLeak(in: tyreRecords)
        let positions = TyrePosition.allCases.filter { position in
            chronological.contains { $0.position == position }
        }
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "gauge.medium", title: L10n.text("Tyre Pressure"), color: HisingenTheme.chartInfo)
                // One or two readings a tyre are figures, not a trend.
                if !positions.contains(where: { position in chronological.count { $0.position == position } >= 3 }) {
                    ForEach(positions, id: \.self) { KVRow($0.displayName, latestPressure($0, in: chronological)) }
                } else {
                ChartSwitcher(.tyres) {
                    leakNotice(leak)
                    tyreTrendChart(chronological, positions: positions, leaking: leak?.position)
                    tyreLegend(chronological, positions: positions)
                } alternative: { view in
                    if view == .tyreMap {
                        tyreMap(records: chronological)
                    } else {
                        leakNotice(leak)
                        tyreAlternative(view, records: chronological, positions: positions, leaking: leak?.position)
                    }
                }
                }
                Text(L10n.text("A reading is kept when a tyre's pressure changes or once an hour. A possible slow leak is a pattern to check, not a diagnosis."))
                    .hisType(.label).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

extension HistoryDashboardView {
    private func tyreTrendChart(_ chronological: [TyrePressureRecord], positions: [TyrePosition],
                                leaking: TyrePosition?) -> some View {
        let unit: PressureUnit = preferences.pressureUnit
        let values: [Double] = chronological.map { unit.convert(kilopascals: $0.kilopascals) }
        let timestamps: [Date] = chronological.map(\.timestamp)
        return Chart {
            ForEach(positions, id: \.self) { position in
                tyreLine(position, records: chronological, unit: unit, leaking: leaking == position)
            }
        }
        .chartYScale(domain: .automatic(includesZero: false))
        .historyTimeAxis(spanning: timestamps)
        .historyYAxis(unit.suffix)
        .frame(height: chartHeight)
        .accessibilityLabel(L10n.text("Tyre pressure trend chart"))
        .accessibilityValue(chartAccessibilityValue(points: values))
        .accessibilityChartDescriptor(tyreDescriptor(chronological, positions: positions, unit: unit))
        .hisAnimation(Motion.progress, value: periodDataKey)
    }

    @ChartContentBuilder
    private func tyreLine(_ position: TyrePosition, records: [TyrePressureRecord], unit: PressureUnit,
                          leaking: Bool) -> some ChartContent {
        let own: [TyrePressureRecord] = records.filter { $0.position == position }
        let color: Color = tyreSeriesColors[position] ?? HisingenTheme.chartInfo
        let stroke: StrokeStyle = tyreStroke(position, leaking: leaking)
        ForEach(own, id: \.id) { record in
            LineMark(
                x: .value(L10n.text("Date"), record.timestamp),
                y: .value(L10n.text("Tyre Pressure"), unit.convert(kilopascals: record.kilopascals)),
                series: .value(L10n.text("Tyre"), position.displayName)
            )
            .foregroundStyle(color)
            .lineStyle(stroke)
            .interpolationMethod(.linear)
        }
    }

    private func tyreDescriptor(_ chronological: [TyrePressureRecord], positions: [TyrePosition],
                                unit: PressureUnit) -> TimeSeriesAXDescriptor {
        var series: [TimeSeriesAXDescriptor.Series] = []
        for position in positions {
            var points: [(date: Date, value: Double)] = []
            for record in chronological where record.position == position {
                points.append((date: record.timestamp, value: unit.convert(kilopascals: record.kilopascals)))
            }
            series.append(TimeSeriesAXDescriptor.Series(name: position.displayName, points: points))
        }
        return TimeSeriesAXDescriptor(title: L10n.text("Tyre pressure trend chart"), yLabel: unit.suffix, series: series)
    }

    /// Each line's latest value stands with its name. Labels at the line ends would
    /// overlap: four tyres sit within a few kilopascals of each other.
    private func tyreLegend(_ chronological: [TyrePressureRecord], positions: [TyrePosition]) -> some View {
        Grid(alignment: .leading, horizontalSpacing: 20, verticalSpacing: 4) {
            ForEach(Array(stride(from: 0, to: positions.count, by: 2)), id: \.self) { row in
                GridRow {
                    ForEach(positions[row..<min(row + 2, positions.count)], id: \.self) { position in
                        legendSwatch(tyreSeriesColors[position] ?? HisingenTheme.chartInfo,
                                     "\(position.displayName) \(latestPressure(position, in: chronological))",
                                     dashed: tyreIsRear(position))
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func leakNotice(_ leak: TyrePressureTrend.SlowLeak?) -> some View {
        if let leak {
            if let days = TyrePressureTrend.projectedDays(for: leak.position, in: tyreRecords) {
                Text(L10n.format("At this rate it would be 20%% below the other tyres in about %d days.", days))
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Text(L10n.format("Possible slow leak: %@", leak.position.displayName))
                .hisType(.caption, weight: .semibold)
                .foregroundStyle(HisingenTheme.semanticWarning)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func latestPressure(_ position: TyrePosition, in records: [TyrePressureRecord]) -> String {
        records.last { $0.position == position }
            .map { Format.pressure(kilopascals: $0.kilopascals, unit: preferences.pressureUnit) } ?? "–"
    }

    func tyreIsRear(_ position: TyrePosition) -> Bool {
        position == .rearLeft || position == .rearRight
    }

    /// Front tyres draw solid and rear tyres dashed, always. Two of the four theme colours are
    /// near-identical greys in Monochrome Precision, so colour alone cannot carry the identity;
    /// the pair that shares a grey differs in stroke. The tyre the leak check suspects is
    /// drawn heavier.
    func tyreStroke(_ position: TyrePosition, leaking: Bool) -> StrokeStyle {
        let width: CGFloat = leaking ? 2.6 : 1.4
        if tyreIsRear(position) { return StrokeStyle(lineWidth: width, dash: [5, 3]) }
        if differentiateWithoutColor, position == .frontRight { return StrokeStyle(lineWidth: width, dash: [2, 2]) }
        return StrokeStyle(lineWidth: width)
    }
}
