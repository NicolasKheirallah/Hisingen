import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – chart views that lead with what the readings say.
extension HistoryDashboardView {
    // MARK: - Locations

    func placeTable(_ rows: [HistoryInsights.LocationCostRow]) -> some View {
        let currency = rows.first { $0.averageCostPerKwh != nil }?.currency
        let extremes = HistoryInsights.placeExtremes(rows, currency: currency, excluding: L10n.text("Unknown location"))
        // Places with a price in the main currency first, cheapest at the top; the rest keep their order.
        let priced = rows.filter { $0.currency == currency && $0.averageCostPerKwh != nil }
            .sorted { ($0.averageCostPerKwh ?? 0) < ($1.averageCostPerKwh ?? 0) }
        let shown = Array((priced + rows.filter { row in !priced.contains { $0.id == row.id } }).prefix(8))
        let largest = max(shown.map(\.energyKwh).max() ?? 0, .ulpOfOne)
        return VStack(alignment: .leading, spacing: 10) {
            if let extremes, let low = extremes.cheapest.averageCostPerKwh, let high = extremes.dearest.averageCostPerKwh {
                ChartHeadline(title: L10n.format("%@ is cheapest", extremes.cheapest.name),
                              detail: L10n.format("%@ per kWh, against %@ at %@", Format.currency(low, symbol: currency),
                                                  Format.currency(high, symbol: currency), extremes.dearest.name))
            }
            VStack(spacing: 0) {
                placeColumns(name: Text(L10n.text("Location")), energy: Text(L10n.text("Energy")),
                             cost: Text(L10n.text("Cost")), price: Text(L10n.text("Per kWh")))
                    .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted).padding(.bottom, 6)
                    .accessibilityHidden(true)
                ForEach(shown) { row in
                    Rectangle().fill(HisingenTheme.hairline).frame(height: 1)
                    if draws(.historyChargingSessions) {
                        Button { showSessions(matching: .place(row.name)) } label: {
                            placeRow(row, largest: largest, highlighted: row.id == extremes?.cheapest.id)
                        }
                        .buttonStyle(.pressable)
                        .help(L10n.format("View charging sessions at %@", row.name))
                        .accessibilityHint(L10n.format("View charging sessions at %@", row.name))
                    } else {
                        placeRow(row, largest: largest, highlighted: row.id == extremes?.cheapest.id)
                    }
                }
            }
        }
    }

    private func placeRow(_ row: HistoryInsights.LocationCostRow, largest: Double, highlighted: Bool) -> some View {
        placeColumns(
            name: VStack(alignment: .leading, spacing: 1) {
                Text(row.name).foregroundStyle(HisingenTheme.ink).lineLimit(1).truncationMode(.tail)
                Text(L10n.format("%d sessions", row.sessionCount)).hisType(.micro).foregroundStyle(HisingenTheme.inkMuted)
            },
            energy: GeometryReader { geometry in
                let label: CGFloat = 62
                HStack(spacing: 6) {
                    Rectangle().fill(highlighted ? HisingenTheme.chartAttention : HisingenTheme.inkMuted.opacity(0.6))
                        .frame(width: max(2, (geometry.size.width - label) * row.energyKwh / largest), height: 9)
                    Text(Format.energyKwh(row.energyKwh)).foregroundStyle(HisingenTheme.inkMuted).fixedSize()
                }
                .frame(height: geometry.size.height)
            },
            cost: Text(row.totalCost.map { Format.currency($0, symbol: row.currency, decimals: 0) } ?? L10n.text("Unknown currency"))
                .foregroundStyle(HisingenTheme.inkMuted),
            price: Text(row.averageCostPerKwh.map { Format.currency($0, symbol: row.currency) } ?? "–")
                .foregroundStyle(HisingenTheme.ink))
            .hisType(.body).monospacedDigit()
            .padding(.vertical, 7)
            .contentShape(Rectangle())
            .accessibilityElement(children: .combine)
    }

    private func placeColumns(name: some View, energy: some View, cost: some View, price: some View) -> some View {
        HStack(spacing: 10) {
            name.frame(width: 112, alignment: .leading)
            energy.frame(maxWidth: .infinity, alignment: .leading)
            cost.lineLimit(1).minimumScaleFactor(0.7).frame(width: 74, alignment: .trailing)
            price.lineLimit(1).minimumScaleFactor(0.7).frame(width: 66, alignment: .trailing)
        }
    }

    // MARK: - Tyres

    @ViewBuilder
    func tyreMap(records: [TyrePressureRecord]) -> some View {
        let unit = preferences.pressureUnit
        let finding = HistoryInsights.tyreFinding(records, reported: state.healthDetails?.tyres ?? [])
        VStack(alignment: .leading, spacing: 14) {
            switch finding {
            case .slowLeak(let position)?:
                ChartHeadline(title: L10n.format("Possible slow leak: %@", position.displayName),
                              detail: tyreShortfall(position, records: records, unit: unit))
            case .low(let position)?:
                ChartHeadline(title: L10n.format("Low pressure: %@", position.displayName),
                              detail: tyreShortfall(position, records: records, unit: unit))
            case .normal?:
                ChartHeadline(title: L10n.text("All tyres look normal"),
                              detail: L10n.text("Every tyre is close to its recommended pressure."))
            case nil:
                EmptyView()
            }
            HStack(alignment: .center, spacing: 16) {
                tyreColumn([.frontLeft, .rearLeft], records: records, flagged: finding?.position)
                CarPlan(flagged: finding?.position).frame(width: 84, height: 172).accessibilityHidden(true)
                tyreColumn([.frontRight, .rearRight], records: records, flagged: finding?.position)
            }
        }
    }

    private func tyreShortfall(_ position: TyrePosition, records: [TyrePressureRecord], unit: PressureUnit) -> String? {
        guard let latest = records.last(where: { $0.position == position }) else { return nil }
        let reading = Format.pressure(kilopascals: latest.kilopascals, unit: unit)
        guard let reference = latest.referenceKilopascals, reference > latest.kilopascals else { return reading }
        return L10n.format("%@, %@ below the recommended %@", reading,
                           Format.pressure(kilopascals: reference - latest.kilopascals, unit: unit),
                           Format.pressure(kilopascals: reference, unit: unit))
    }

    private func tyreColumn(_ positions: [TyrePosition], records: [TyrePressureRecord], flagged: TyrePosition?) -> some View {
        VStack(alignment: .leading, spacing: 26) {
            ForEach(positions, id: \.self) { position in
                tyreCell(position, records: records, flagged: position == flagged)
            }
        }
        .frame(maxWidth: .infinity)
    }

    private func tyreCell(_ position: TyrePosition, records: [TyrePressureRecord], flagged: Bool) -> some View {
        let unit = preferences.pressureUnit
        let own = records.filter { $0.position == position }
        // One scale for all four, so a flat line and a falling one compare honestly.
        let values = records.map { unit.convert(kilopascals: $0.kilopascals) }
        let low = values.min() ?? 0, high = values.max() ?? 1
        let pad = max((high - low) * 0.1, unit.convert(kilopascals: 3))
        let dates = records.map(\.timestamp)
        let start = dates.min() ?? Date()
        let color = flagged ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted
        return VStack(alignment: .leading, spacing: 3) {
            Text(position.displayName).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            Text(own.last.map { Format.pressure(kilopascals: $0.kilopascals, unit: unit) } ?? L10n.text("No samples"))
                .hisType(.title).monospacedDigit().foregroundStyle(HisingenTheme.ink)
            Chart(own) { record in
                LineMark(x: .value(L10n.text("Date"), record.timestamp),
                         y: .value(L10n.text("Tyre Pressure"), unit.convert(kilopascals: record.kilopascals)))
                    .foregroundStyle(color).lineStyle(StrokeStyle(lineWidth: flagged ? 2 : 1.4))
            }
            .chartXScale(domain: start...max(dates.max() ?? start, start.addingTimeInterval(60)))
            .chartYScale(domain: (low - pad)...(high + pad))
            .chartXAxis(.hidden).chartYAxis(.hidden)
            .frame(height: chartHeight * 0.3)
            .accessibilityLabel(position.displayName)
            .accessibilityValue(chartAccessibilityValue(points: own.map { unit.convert(kilopascals: $0.kilopascals) }))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: position.displayName, yLabel: unit.suffix,
                points: own.map { ($0.timestamp, unit.convert(kilopascals: $0.kilopascals)) }))
        }
    }

    // MARK: - Battery health

    func healthForecastView(_ records: [BatteryHealthRecord], forecast: HistoryInsights.HealthForecast) -> some View {
        let unit = preferences.distanceUnit
        let ordered = records.sorted { $0.odometerKm < $1.odometerKm }
        let end = forecast.untilKm ?? forecast.nowKm
        let edges = [forecast.fromKm, forecast.nowKm] + (forecast.untilKm.map { [$0] } ?? [])
        let low = min(ordered.map(\.stateOfHealthPct).min() ?? 0, forecast.value(atKm: end) - forecast.deviation)
        let high = max(ordered.map(\.stateOfHealthPct).max() ?? 100, forecast.value(atKm: forecast.fromKm) + forecast.deviation)
        let perStep = -forecast.slope * 10_000 / unit.convert(km: 10_000)
        let latest = records.max { $0.timestamp < $1.timestamp }
        return VStack(alignment: .leading, spacing: 8) {
            ChartHeadline(
                title: perStep >= 0.05
                    ? L10n.format("About %@ lost per %@ %@", Format.percent(perStep, decimals: 1), Format.count(10_000), unit.suffix)
                    : L10n.text("No measurable loss so far"),
                detail: latest.map {
                    L10n.format("%@ now, estimates vary by about %@", Format.percent($0.stateOfHealthPct, decimals: 1),
                                Format.percent(forecast.deviation, decimals: 1))
                })
            Chart {
                ForEach(edges, id: \.self) { km in
                    AreaMark(x: .value(L10n.text("Distance"), unit.convert(km: km)),
                             yStart: .value(L10n.text("State of Health"), forecast.value(atKm: km) - forecast.deviation),
                             yEnd: .value(L10n.text("State of Health"), forecast.value(atKm: km) + forecast.deviation))
                        .foregroundStyle(HisingenTheme.inkMuted.opacity(0.2))
                }
                ForEach([forecast.fromKm, forecast.nowKm], id: \.self) { km in
                    LineMark(x: .value(L10n.text("Distance"), unit.convert(km: km)),
                             y: .value(L10n.text("State of Health"), forecast.value(atKm: km)),
                             series: .value(L10n.text("Series"), "recorded"))
                        .foregroundStyle(HisingenTheme.ink).lineStyle(StrokeStyle(lineWidth: 2))
                }
                if let until = forecast.untilKm {
                    ForEach([forecast.nowKm, until], id: \.self) { km in
                        LineMark(x: .value(L10n.text("Distance"), unit.convert(km: km)),
                                 y: .value(L10n.text("State of Health"), forecast.value(atKm: km)),
                                 series: .value(L10n.text("Series"), "ahead"))
                            .foregroundStyle(HisingenTheme.inkMuted).lineStyle(StrokeStyle(lineWidth: 1.6, dash: [5, 4]))
                    }
                }
                ForEach(ordered) { record in
                    PointMark(x: .value(L10n.text("Distance"), unit.convert(km: record.odometerKm)),
                              y: .value(L10n.text("State of Health"), record.stateOfHealthPct))
                        .symbolSize(record.id == latest?.id ? 60 : 20)
                        .foregroundStyle(record.id == latest?.id ? HisingenTheme.chartAttention : HisingenTheme.inkMuted)
                }
            }
            .chartXScale(domain: unit.convert(km: forecast.fromKm)...unit.convert(km: end))
            .chartYScale(domain: (low - 0.4)...(high + 0.4))
            .chartXAxis {
                AxisMarks(values: edges.map { unit.convert(km: $0) }) { value in
                    AxisValueLabel(anchor: value.index == 0 ? .topLeading : value.index == edges.count - 1 ? .topTrailing : .top,
                                   collisionResolution: .disabled) {
                        if let distance = value.as(Double.self) {
                            Text("\(Format.count(Int(distance.rounded()))) \(unit.suffix)")
                                .hisType(.caption).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted).fixedSize()
                        }
                    }
                }
            }
            .historyYAxis("%")
            .frame(height: chartHeight * 1.1)
            .accessibilityLabel(L10n.text("Loss with distance"))
            .accessibilityValue(chartAccessibilityValue(points: ordered.map(\.stateOfHealthPct)))
            .accessibilityChartDescriptor(NumericSeriesAXDescriptor(
                title: L10n.text("Loss with distance"), xLabel: unit.suffix, yLabel: "%",
                series: [.init(name: L10n.text("State of Health"),
                               points: ordered.map { (unit.convert(km: $0.odometerKm), $0.stateOfHealthPct) })]))
            HStack(spacing: 12) {
                HistoryChartLegendItem(color: HisingenTheme.chartAttention, label: L10n.text("Latest estimate"), band: true)
                if forecast.untilKm != nil {
                    HistoryChartLegendItem(color: HisingenTheme.inkMuted, label: L10n.text("Projected"), dashed: true)
                }
                HistoryChartLegendItem(color: HisingenTheme.inkMuted.opacity(0.2), label: L10n.text("Typical spread"), band: true)
                Spacer()
            }
        }
    }
}

/// A plain outline of a car seen from above, with the flagged tyre filled in the warning colour.
private struct CarPlan: View {
    let flagged: TyrePosition?

    var body: some View {
        Canvas { context, size in
            let line = GraphicsContext.Shading.color(HisingenTheme.inkMuted)
            let body = CGRect(x: 10, y: 1, width: size.width - 20, height: size.height - 2)
            context.stroke(Path(roundedRect: body, cornerRadius: 20), with: line, lineWidth: 1.2)
            func glass(_ top: CGFloat, _ bottom: CGFloat, _ topInset: CGFloat, _ bottomInset: CGFloat, curve: CGFloat) -> Path {
                var path = Path()
                path.move(to: CGPoint(x: body.minX + topInset, y: size.height * top))
                path.addQuadCurve(to: CGPoint(x: body.maxX - topInset, y: size.height * top),
                                  control: CGPoint(x: size.width / 2, y: size.height * (top - curve)))
                path.addLine(to: CGPoint(x: body.maxX - bottomInset, y: size.height * bottom))
                path.addQuadCurve(to: CGPoint(x: body.minX + bottomInset, y: size.height * bottom),
                                  control: CGPoint(x: size.width / 2, y: size.height * (bottom - curve)))
                path.closeSubpath()
                return path
            }
            context.stroke(glass(0.30, 0.41, 8, 13, curve: 0.06), with: line, lineWidth: 1)
            context.stroke(glass(0.76, 0.86, 13, 8, curve: -0.04), with: line, lineWidth: 1)
            let wheel = CGSize(width: 11, height: 34)
            for (position, x, y) in [(TyrePosition.frontLeft, CGFloat(3), CGFloat(0.13)), (.frontRight, size.width - 14, 0.13),
                                     (.rearLeft, 3, 0.66), (.rearRight, size.width - 14, 0.66)] {
                let rect = CGRect(origin: CGPoint(x: x, y: size.height * y), size: wheel)
                context.fill(Path(roundedRect: rect, cornerRadius: 3),
                             with: .color(position == flagged ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted))
            }
        }
    }
}
