import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The last month of house energy against its own average, and where the next day's cheap hours are.
struct HouseEnergyOverview: View {
    let content: TibberEnergyModel.Content
    let currency: String
    let chartHeight: CGFloat
    var now = Date()

    private struct Day: Identifiable {
        let start: Date
        let kwh: Double
        var id: Date { start }
    }

    var body: some View {
        // Today's total is still growing, so it would read as a drop.
        let days = content.days.filter { $0.end <= now }.map { Day(start: $0.start, kwh: $0.kwh) }
        VStack(alignment: .leading, spacing: 10) {
            if days.count >= 2, let use = HistoryInsights.dailyUse(days.map { ($0.start, $0.kwh) }) {
                ChartHeadline(title: L10n.format("%@ a day", Format.energyKwh(use.average, decimals: 0)), detail: detail(use))
                dayChart(days, use: use)
                let production = content.productionDays.filter { $0.end <= now }
                if !production.isEmpty {
                    ChartViewNote(text: L10n.format("Production averaged %@ a day.", Format.energyKwh(
                        production.reduce(0) { $0 + $1.kwh } / Double(production.count), decimals: 1)))
                }
            }
            priceStrip
        }
    }

    private func detail(_ use: HistoryInsights.DailyUse) -> String {
        guard let usual = use.usual else { return L10n.format("Average of %d days", use.days) }
        let difference = use.average - usual
        guard abs(difference) >= max(0.5, usual * 0.05) else { return L10n.text("Last 7 days, about the same as usual") }
        let amount = Format.energyKwh(abs(difference), decimals: abs(difference) < 10 ? 1 : 0)
        return difference > 0 ? L10n.format("Last 7 days, %@ more than usual", amount) : L10n.format("Last 7 days, %@ less than usual", amount)
    }

    private func dayChart(_ days: [Day], use: HistoryInsights.DailyUse) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HistoryScrubChart(items: days, date: { $0.start }, ruleUnit: .day,
                              callout: { "\(Format.shortDate(date: $0.start)) · \(Format.energyKwh($0.kwh))" },
                              value: { $0.kwh }, source: L10n.text("House meter"), spacing: .every(86_400)) {
                ForEach(days) { day in
                    BarMark(x: .value(L10n.text("Date"), day.start, unit: .day), y: .value(L10n.text("Energy"), day.kwh))
                        .foregroundStyle(use.weekStart.map { day.start >= $0 } == true
                            ? HisingenTheme.chartAttention : HisingenTheme.inkMuted.opacity(0.6))
                }
                if let usual = use.usual {
                    RuleMark(y: .value(L10n.text("Usual"), usual))
                        .foregroundStyle(HisingenTheme.ink).lineStyle(StrokeStyle(lineWidth: 1.2, dash: [5, 4]))
                }
            }
            .historyTimeAxis(spanning: days.map(\.start))
            .historyYAxis("kWh", values: .automatic(desiredCount: 3))
            .frame(height: chartHeight)
            .accessibilityLabel(L10n.text("House Energy"))
            .accessibilityValue(chartAccessibilityValue(points: days.map(\.kwh)))
            .accessibilityChartDescriptor(TimeSeriesAXDescriptor(
                title: L10n.text("House Energy"), yLabel: "kWh", points: days.map { ($0.start, $0.kwh) }))
            if let usual = use.usual {
                HStack(spacing: 12) {
                    HistoryChartLegendItem(color: HisingenTheme.chartAttention, label: L10n.text("Last 7 days"), band: true)
                    HistoryChartLegendItem(color: HisingenTheme.ink, label: "\(L10n.text("Usual")) \(Format.energyKwh(usual, decimals: 0))", dashed: true)
                    Spacer()
                }
            }
        }
    }

    @ViewBuilder
    private var priceStrip: some View {
        let points = content.prices.map { ElectricityPricePoint(startDate: $0.start, endDate: $0.end, sekPerKwh: $0.pricePerKwh) }
        let hours = Array(PriceOutlook.hourly(points, after: now).prefix(24))
        if hours.count >= 2, let low = hours.map(\.price).min(), let high = hours.map(\.price).max() {
            let calendar = Calendar.current
            let period = PriceOutlook.cheapestPeriod(hours)
            let title = period.map { PriceOutlook.headline(for: $0, now: now, calendar: calendar) } ?? L10n.text("Price per kWh")
            let range = L10n.format("Between %@ and %@ %@ per kWh. %@", Format.number(low, decimals: 2), Format.number(high, decimals: 2), currency, "")
            VStack(alignment: .leading, spacing: 2) {
                Text(title).hisType(.subhead).foregroundStyle(HisingenTheme.ink)
                HistoryHeatGrid(
                    title: title, summary: range.trimmingCharacters(in: .whitespaces),
                    rows: [L10n.text("Price")], columns: hours.count,
                    columnLabels: hours.indices.filter { calendar.component(.hour, from: hours[$0].start).isMultiple(of: 6) && $0 <= hours.count - 3 }
                        .map { ($0, Format.shortTime(date: hours[$0].start)) },
                    rowHeight: 20,
                    color: { _, column in period?.contains(hours[column]) == true ? HisingenTheme.chartAttention : HisingenTheme.chartInfo },
                    level: { _, column in
                        if period?.contains(hours[column]) == true { return 1 }
                        return high > low ? 0.1 + 0.7 * (hours[column].price - low) / (high - low) : 0.5
                    },
                    readout: { _, column in
                        "\(Format.shortTime(date: hours[column].start)) · \(Format.currency(hours[column].price, symbol: "\(currency)/kWh"))"
                    },
                    spokenRow: { _ in range })
            }
        }
    }
}
