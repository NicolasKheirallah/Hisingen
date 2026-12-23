import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What the Log can write to a file, with the formats each thing has.
enum LogExportItem: String, CaseIterable, Identifiable, Sendable {
    case trips, chargingSessions, homeStatement, summary, sessionSamples, sessionPrices
    case batteryHealth, airQuality, cabinClimate, telemetry, commands, fuel, completedSessions, backup

    enum Format: String, CaseIterable, Identifiable, Sendable {
        case pdf, xlsx, csv, gpx, json
        var id: String { rawValue }
        var title: String {
            switch self {
            case .pdf: "PDF"
            case .xlsx: "Excel"
            case .csv: "CSV"
            case .gpx: "GPX"
            case .json: "JSON"
            }
        }
    }

    var id: String { rawValue }

    var title: String {
        switch self {
        case .trips: L10n.text("Trips")
        case .chargingSessions: L10n.text("Charging Sessions")
        case .homeStatement: L10n.text("Home Charging Statement")
        case .summary: L10n.text("Period Summary")
        case .sessionSamples: L10n.text("Selected Session Samples")
        case .sessionPrices: L10n.text("Selected Session Prices")
        case .batteryHealth: L10n.text("Battery Health")
        case .airQuality: L10n.text("Air Quality")
        case .cabinClimate: L10n.text("Cabin Climate")
        case .telemetry: L10n.text("Telemetry")
        case .commands: L10n.text("Automation Log")
        case .fuel: L10n.text("Fuel Fill-Ups")
        case .completedSessions: L10n.text("Recent Completed Charging Sessions")
        case .backup: L10n.text("Full Backup")
        }
    }

    var formats: [Format] {
        switch self {
        case .trips: [.pdf, .xlsx, .csv, .gpx]
        case .chargingSessions: [.pdf, .xlsx, .csv]
        case .homeStatement, .summary: [.pdf]
        case .sessionPrices: [.csv]
        case .completedSessions, .backup: [.json]
        default: [.xlsx, .csv]
        }
    }

    /// Whether the reader picks between the shown period and everything. A PDF is always the period.
    func offersScope(as format: Format) -> Bool { [.trips, .chargingSessions].contains(self) && format != .pdf }

    /// Items that only ever hold the shown period.
    func isPeriodOnly(as format: Format) -> Bool { format == .pdf }

    var detail: String? {
        switch self {
        case .homeStatement: L10n.text("One line per charge at home with its energy, price and who measured it, for an expense claim.")
        case .backup: L10n.text("Everything in the Log. Attached receipts are not included.")
        default: nil
        }
    }
}

/// One place for every export: what, how much of it, and as what.
@MainActor
struct LogExportSheet: View {
    let periodTitle: String
    /// Why an item cannot be exported right now, or nil when it can.
    let unavailable: (LogExportItem, HistoryWorkspace.ExportScope) -> String?
    let items: [LogExportItem]
    let export: (LogExportItem, LogExportItem.Format, HistoryWorkspace.ExportScope) -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var item: LogExportItem = .trips
    @State private var format: LogExportItem.Format = .pdf
    @State private var scope: HistoryWorkspace.ExportScope = .selectedPeriod

    private var reason: String? { unavailable(item, item.offersScope(as: format) || item.isPeriodOnly(as: format) ? scope : .fullHistory) }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(L10n.text("Export")).hisType(.heading, weight: .semibold)
            Picker(L10n.text("What"), selection: $item) {
                ForEach(items) { Text($0.title).tag($0) }
            }
            Picker(L10n.text("Format"), selection: $format) {
                ForEach(item.formats) { Text($0.title).tag($0) }
            }
            .disabled(item.formats.count == 1)
            if item.offersScope(as: format) {
                Picker(L10n.text("Time"), selection: $scope) {
                    Text(periodTitle).tag(HistoryWorkspace.ExportScope.selectedPeriod)
                    Text(L10n.text("Full History")).tag(HistoryWorkspace.ExportScope.fullHistory)
                }
            } else {
                LabeledContent(L10n.text("Time"), value: item.isPeriodOnly(as: format) ? periodTitle : L10n.text("Full History"))
            }
            if let text = reason ?? item.detail {
                Text(text)
                    .hisType(.label)
                    .foregroundStyle(reason == nil ? HisingenTheme.inkMuted : HisingenTheme.semanticWarning)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { dismiss() }
                Button(L10n.text("Export…")) {
                    dismiss()
                    export(item, format, item.offersScope(as: format) || item.isPeriodOnly(as: format) ? scope : .fullHistory)
                }
                .buttonStyle(.hisProminent)
                .keyboardShortcut(.defaultAction)
                .disabled(reason != nil)
            }
        }
        .hisType(.body)
        .padding(16)
        .frame(width: 380)
        .onChange(of: item) { _, item in
            if !item.formats.contains(format) { format = item.formats[0] }
        }
        .onChange(of: format) { _, format in
            if item.isPeriodOnly(as: format) { scope = .selectedPeriod }
        }
    }
}
