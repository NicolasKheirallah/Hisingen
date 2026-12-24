import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The last plans Auto-Start ran for a car, and how each one ended.
@MainActor
struct PlannerResultList: View {
    let ledger: ChargingPlanLedger
    let vin: String
    let chargers: [HomeChargingPairing]

    @State private var records: [ChargingPlanRecord] = []
    @State private var expanded = false

    private nonisolated static let limit = 10

    var body: some View {
        Group {
            if records.isEmpty {
                EmptyView()
            } else {
                DisclosureGroup(isExpanded: $expanded) {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(records) { row($0) }
                    }
                    .padding(.top, 6)
                } label: {
                    Text(L10n.text("Plan Results")).hisType(.body)
                }
                .disclosureGroupStyle(WholeRowDisclosureStyle())
                .padding(.vertical, SettingsMetrics.rowPadding)
            }
        }
        .task(id: vin) {
            let ledger = ledger, vin = vin
            records = await Task.detached { ledger.records(for: vin, limit: Self.limit) }.value
        }
    }

    private func row(_ record: ChargingPlanRecord) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            HStack(alignment: .firstTextBaseline) {
                Text(record.resultText).hisType(.body)
                Spacer()
                Text(Self.executorName(record, chargers: chargers))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            ForEach(Array(record.windows.enumerated()), id: \.offset) { _, window in
                Text(Self.windowText(window))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if let why = ChargingPlanExplanation(record) {
                DisclosureGroup(record.outcome == .unknown ? L10n.text("What was seen") : L10n.text("Why it fell short")) {
                    VStack(alignment: .leading, spacing: 3) {
                        Text(L10n.text("Observed")).hisType(.label, weight: .medium)
                        ForEach(Array(why.evidence.enumerated()), id: \.offset) { _, item in
                            detail("\(Format.dateTimeFormatter.string(from: item.at)) · \(item.text)")
                        }
                        Text(L10n.text("Possible causes")).hisType(.label, weight: .medium)
                        ForEach(why.possibleCauses, id: \.self) { detail($0) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .hisType(.label)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .contain)
    }

    private func detail(_ text: String) -> some View {
        Text(text)
            .hisType(.label)
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    static func executorName(_ record: ChargingPlanRecord, chargers: [HomeChargingPairing]) -> String {
        PlannerExecutorRow.name(PlannerExecutor(storageValue: record.executor) ?? .vehicle, chargers: chargers)
    }

    static func windowText(_ window: ChargingPlanRecord.Window) -> String {
        let span = "\(Format.dateTimeFormatter.string(from: window.start))–\(Format.shortTime(date: window.end))"
        return [span, ChargingPlanRecord.text(for: window.status)].compactMap { $0 }.joined(separator: " · ")
    }
}
