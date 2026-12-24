import Charts
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Something that can explain a step in a trend: a software update, or work on the tyres.
struct LogChartMarker: Identifiable, Equatable {
    let date: Date
    let label: String
    var id: String { "\(date.timeIntervalSince1970)|\(label)" }
}

extension HistoryDashboardView {
    func chartMarkers(spanning dates: [Date]) -> [LogChartMarker] {
        guard let first = dates.min(), let last = dates.max() else { return [] }
        let updates = HistoryInsights.softwareChanges(from: snapshot.softwareVersions).map { LogChartMarker(date: $0.date, label: $0.version) }
        let tyres = snapshot.tyreWork.map { LogChartMarker(date: $0, label: MaintenanceKind.tyres.title) }
        return (updates + tyres).filter { (first...last).contains($0.date) }.sorted { $0.date < $1.date }
    }

    @ChartContentBuilder
    func markerRules(_ markers: [LogChartMarker]) -> some ChartContent {
        ForEach(markers) { marker in
            RuleMark(x: .value(L10n.text("Date"), marker.date))
                .foregroundStyle(HisingenTheme.inkMuted)
                .lineStyle(StrokeStyle(lineWidth: 1, dash: [3, 3]))
                .annotation(position: .top, alignment: .leading, spacing: 1) {
                    Text(marker.label).hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                }
        }
    }
}
