import Charts
import SwiftUI

@MainActor
struct TemperatureMatchedRangeSection: View {
    let trend: TemperatureMatchedRange?
    let referenceRangeKm: Double?
    let distanceUnit: DistanceUnit
    let temperatureUnit: TemperatureUnit
    let chartHeight: CGFloat

    private var title: String {
        referenceRangeKm == nil
            ? L10n.text("Full-charge range estimates")
            : L10n.text("Estimated battery health at similar temperatures")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            PanelRule()
            Text(title)
                .hisType(.body, weight: .medium)
                .fixedSize(horizontal: false, vertical: true)
            if let trend {
                Text(L10n.format("%@ to %@",
                                 Format.temperature(celsius: trend.lowerCelsius, unit: temperatureUnit, decimals: 0),
                                 Format.temperature(celsius: trend.upperCelsius, unit: temperatureUnit, decimals: 0)))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                if let referenceRangeKm {
                    chart(trend.estimatedStateOfHealth(referenceRangeKm: referenceRangeKm).map {
                        ChartPoint(observation: $0.observation, value: $0.percent)
                    }, yLabel: "%", metric: L10n.text("State of Health"), color: HisingenTheme.chartHealth)
                    Text(L10n.text("Vehicle-reported range at 100% charge, divided by the WLTP reference."))
                        .hisType(.micro)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                } else {
                    chart(trend.observations.map {
                        ChartPoint(observation: $0, value: distanceUnit.convert(km: $0.rangeKm))
                    }, yLabel: distanceUnit.suffix, metric: L10n.text("Range"), color: HisingenTheme.chartInfo)
                }
            } else {
                Text(L10n.text("Needs three full-charge readings at similar temperatures over at least 30 days."))
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private struct ChartPoint: Identifiable {
        let observation: FullChargeRangeObservation
        let value: Double
        var id: String { observation.id }
        var timestamp: Date { observation.timestamp }
    }

    private func chart(_ points: [ChartPoint], yLabel: String, metric: String, color: Color) -> some View {
        HistoryScrubChart(items: points, date: { $0.timestamp }, callout: { point in
            let reading = point.observation
            let date = Format.shortDate(date: point.timestamp)
            let distance = Format.distance(km: reading.rangeKm, decimals: 0, unit: distanceUnit)
            let temperature = Format.temperature(celsius: reading.ambientCelsius, unit: temperatureUnit)
            let context = L10n.format("%@ · %@", distance, temperature)
            let value = referenceRangeKm == nil ? context : L10n.format(
                "%@ · %@", Format.percent(point.value, decimals: 1), context
            )
            return L10n.format("%@ · %@", date, value)
        }) {
            ForEach(points) { point in
                LineMark(x: .value(L10n.text("Date"), point.timestamp), y: .value(metric, point.value))
                    .foregroundStyle(color)
                    .lineStyle(StrokeStyle(lineWidth: 1.5))
                PointMark(x: .value(L10n.text("Date"), point.timestamp), y: .value(metric, point.value))
                    .foregroundStyle(color)
                    .symbolSize(16)
            }
        }
        .chartYScale(domain: .automatic(includesZero: false))
        .historyTimeAxis(spanning: points.map(\.timestamp))
        .historyYAxis(yLabel)
        .frame(height: chartHeight)
        .accessibilityLabel(title)
        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
            title: title, yLabel: yLabel, points: points.map { ($0.timestamp, $0.value) }
        ))
    }
}
