import Charts
import SwiftUI

/// Range stays in distance units so the same-temperature comparison reads separately from SoH.
@MainActor
struct TemperatureMatchedRangeSection: View {
    let trend: TemperatureMatchedRange?
    let distanceUnit: DistanceUnit
    let temperatureUnit: TemperatureUnit
    let chartHeight: CGFloat

    private var title: String { L10n.text("Full-charge range estimates") }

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
                rangeChart(trend.observations)
            } else {
                Text(L10n.text("Needs three full-charge readings at similar temperatures over at least 30 days."))
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func rangeChart(_ observations: [FullChargeRangeObservation]) -> some View {
        HistoryScrubChart(items: observations, date: { $0.timestamp }, callout: { reading in
            let date = Format.shortDate(date: reading.timestamp)
            let distance = Format.distance(km: reading.rangeKm, decimals: 0, unit: distanceUnit)
            let temperature = Format.temperature(celsius: reading.ambientCelsius, unit: temperatureUnit)
            return L10n.format("%@ · %@", date, L10n.format("%@ · %@", distance, temperature))
        }) {
            ForEach(observations) { reading in
                let value = distanceUnit.convert(km: reading.rangeKm)
                LineMark(x: .value(L10n.text("Date"), reading.timestamp), y: .value(L10n.text("Range"), value))
                    .foregroundStyle(HisingenTheme.chartInfo)
                    .lineStyle(StrokeStyle(lineWidth: 1.5))
                PointMark(x: .value(L10n.text("Date"), reading.timestamp), y: .value(L10n.text("Range"), value))
                    .foregroundStyle(HisingenTheme.chartInfo)
                    .symbolSize(16)
            }
        }
        .historyTimeAxis(spanning: observations.map(\.timestamp))
        .historyYAxis(distanceUnit.suffix)
        .frame(height: chartHeight)
        .accessibilityLabel(title)
        .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
            title: title, yLabel: distanceUnit.suffix,
            points: observations.map { ($0.timestamp, distanceUnit.convert(km: $0.rangeKm)) }
        ))
    }
}
