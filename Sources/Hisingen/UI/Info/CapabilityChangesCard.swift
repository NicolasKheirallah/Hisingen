import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Features the car reported as gained or lost, and the routines a loss affects.
@MainActor
struct CapabilityChangesCard: View {
    let log: CapabilityChangeLog
    let routines: [CommandRoutine]
    var onOpenRoutines: (() -> Void)? = nil

    private var affected: [CommandRoutine] {
        let lost = log.lost.map(\.capability)
        return routines.filter { routine in lost.contains(where: routine.uses) }
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 8) {
                CardHeader(symbol: "clock.arrow.circlepath", title: L10n.text("Capability Changes"), color: .secondary)
                ForEach(log.changes) { change in
                    KVRow(change.capability.title,
                          L10n.format(change.isAvailable ? "Added %@" : "Removed %@",
                                      Format.dateTimeFormatter.string(from: change.at)),
                          symbol: change.isAvailable ? "plus.circle" : "minus.circle",
                          valueWarning: !change.isAvailable)
                }
                if !affected.isEmpty {
                    Text(L10n.format("These routines use a feature the car no longer offers: %@",
                                     affected.map(\.name).joined(separator: ", ")))
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.semanticWarning)
                        .fixedSize(horizontal: false, vertical: true)
                    if let onOpenRoutines {
                        Button(L10n.text("Show Routines"), action: onOpenRoutines)
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                    }
                }
            }
        }
    }
}
