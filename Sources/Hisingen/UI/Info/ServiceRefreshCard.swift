import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// When each service last answered, which values are older copies, and what the last good refresh
/// changed.
@MainActor
struct ServiceRefreshCard: View {
    let log: ServiceRefreshLog
    let state: VehicleState
    var diagnostics: DiagnosticsSnapshot? = nil

    @Environment(\.preferencesStore) private var preferences
    @State private var showsChanges = false

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 4) {
                    CardHeader(symbol: "arrow.clockwise", title: L10n.text("Service Refresh"), color: .secondary)
                    InformationButton(
                        message: L10n.text("A service that fails keeps its last values. The time shows when it last answered."),
                        subject: L10n.text("Service Refresh")
                    )
                }
                ForEach(ServiceRefreshLog.tracked, id: \.self) { feature in
                    if let record = log.records[feature], let text = Self.rowText(record) {
                        KVRow(feature.title, text, symbol: "clock", valueWarning: record.failingSince != nil,
                              info: record.failingSince == nil ? nil : (record.cause ?? .unknown).explanation)
                    }
                }
                if let live = diagnostics?.liveConnection {
                    KVRow(L10n.text("Live connection"), live.title, symbol: "dot.radiowaves.left.and.right",
                          valueWarning: live.needsAttention, info: live.explanation)
                    if let retry = live.retryAt, retry > Date() {
                        KVRow(L10n.text("Next live attempt"), Format.dateTimeFormatter.string(from: retry), symbol: "clock")
                    }
                    if live != .connected, let next = diagnostics?.nextRefresh, next > Date() {
                        KVRow(L10n.text("Next timed update"), Format.dateTimeFormatter.string(from: next), symbol: "clock",
                              info: L10n.text("Hisingen keeps fetching on a timer while the live connection is down."))
                    }
                }
                if !changes.isEmpty {
                    DisclosureGroup(isExpanded: $showsChanges) {
                        VStack(spacing: 6) {
                            ForEach(changes) { change in
                                KVRow(change.title, change.summary, symbol: "clock",
                                      info: L10n.format("Compared with %@", Format.dateTimeFormatter.string(from: change.since)))
                            }
                        }
                        .padding(.top, 6)
                    } label: {
                        Text(L10n.format("%d changed in the last refresh", changes.count)).hisType(.label, weight: .medium)
                    }
                    .disclosureGroupStyle(WholeRowDisclosureStyle())
                }
            }
        }
    }

    private var changes: [ServiceRefreshLog.Change] { log.changes(to: state, unit: preferences.distanceUnit) }

    /// Nil for a service that has never answered: there is no value on screen to explain.
    static func rowText(_ record: ServiceRefreshLog.Record, now: Date = Date()) -> String? {
        guard let last = record.lastSuccess else { return nil }
        let age = Format.relativeAge(since: last, now: now)
        guard record.failingSince != nil else { return age }
        return L10n.format("Saved values, %@", age)
    }
}
