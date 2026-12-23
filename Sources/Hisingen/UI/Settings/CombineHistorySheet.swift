import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What combining a backup from another Mac would add, and where the two disagree.
@MainActor
struct CombineHistorySheet: View {
    let report: VehicleDatabase.CombineReport
    let fileName: String
    let onCancel: () -> Void
    let onCombine: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("Combine History")).hisType(.heading, weight: .semibold)
            note(fileName)
            if report.addsNothing {
                Text(L10n.text("Everything in this backup is already on this Mac.")).hisType(.caption)
            } else {
                KVRow(L10n.text("Charging sessions"), "\(report.chargingSessions)")
                KVRow(L10n.text("Vehicle readings"), "\(report.readings)")
                KVRow(L10n.text("Trips you added"), "\(report.trips)")
                KVRow(L10n.text("Trip notes and purposes"), "\(report.tripNotes)")
                KVRow(L10n.text("Other records"), "\(report.otherRecords)")
                note(L10n.text("Nothing on this Mac is removed. A copy of the current history is kept first."))
            }
            if !report.conflicts.isEmpty {
                Divider().opacity(HisingenTheme.dividerOpacity)
                Text(L10n.format("%d differences between the two Macs", report.conflicts.count))
                    .hisType(.caption, weight: .semibold)
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 4) {
                        ForEach(report.conflicts) { note(Self.describe($0)) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(height: min(160, CGFloat(report.conflicts.count) * 32))
            }
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel, action: onCancel)
                Button(L10n.text("Combine"), action: onCombine)
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(report.addsNothing)
            }
        }
        .padding(16)
        .frame(width: 400)
    }

    static func describe(_ conflict: VehicleDatabase.CombineReport.Conflict) -> String {
        let when = conflict.date.map(Format.dateTimeFormatter.string(from:)) ?? L10n.text("Unknown time")
        let outcome = switch conflict.kind {
        case .chargingCost: L10n.text("Two typed charging costs differ. This Mac's cost stays.")
        case .tripNote: L10n.text("The trip notes differ. Both are kept.")
        case .tripPurpose: L10n.text("The trip purposes differ. This Mac's purpose stays.")
        case .tripExtra: L10n.text("The tolls or parking differ. This Mac's amount stays.")
        case .loggedTrip: L10n.text("One drive was added on both Macs. This Mac's trip stays.")
        }
        return L10n.format("%@: %@", when, outcome)
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
