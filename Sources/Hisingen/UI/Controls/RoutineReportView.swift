import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// How the last run went, step by step. Steps that never reached the car can be picked and run
/// again; a sent or uncertain step is never offered, because the car may already have acted.
@MainActor
struct RoutineReportView: View {
    let report: CommandRoutineReport
    let isBusy: Bool
    let onRunSelected: (CommandRoutine) -> Void

    @State private var selected: Set<Int> = []

    private var showsSelection: Bool {
        report.outcome != .declined && report.steps.contains { $0.result.canRunAgain }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                Text(summary)
                    .hisType(.caption, weight: .medium)
                    .foregroundStyle(summaryStyle)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 6)
                Button { CommandRoutineRunner.shared.dismissReport() } label: {
                    Image(systemName: "xmark").hisType(.caption)
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(L10n.text("Dismiss"))
            }
            if let reason {
                Text(reason)
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if report.outcome != .declined {
                ForEach(Array(report.steps.enumerated()), id: \.offset) { index, step in
                    row(index: index, step: step)
                }
            }
            if showsSelection {
                Button(L10n.text("Run Selected Steps")) {
                    onRunSelected(report.routine.keeping(selected))
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(selected.isEmpty || isBusy)
            }
        }
    }

    @ViewBuilder
    private func row(index: Int, step: CommandRoutineStepReport) -> some View {
        let title = "\(index + 1). \(step.command.title)"
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            if step.result.canRunAgain {
                Toggle(title, isOn: Binding(
                    get: { selected.contains(index) },
                    set: { if $0 { selected.insert(index) } else { selected.remove(index) } }))
                    .toggleStyle(.checkbox)
            } else {
                Text(title)
            }
            Spacer(minLength: 6)
            Text(status(step.result))
                .foregroundStyle(.secondary)
        }
        .hisType(.caption)
        .accessibilityElement(children: .combine)
    }

    private func status(_ result: CommandRoutineStepResult) -> String {
        switch result {
        case .observed: return L10n.text("Confirmed by the car")
        case .sent: return L10n.text("Sent")
        case .uncertain: return L10n.text("Uncertain")
        case .notSent: return L10n.text("Not sent")
        case .skipped: return L10n.text("Skipped")
        }
    }

    private var summary: String {
        let name = report.routineName
        switch report.outcome {
        case .declined: return L10n.format("%@ was not started.", name)
        case .completed:
            return L10n.format("%@ finished. %d of %d steps sent.", name, report.sentSteps.count, report.totalSteps)
        case .blocked(let index, _):
            return L10n.format("%@ was not started. Step %d of %d cannot run now.", name, index + 1, report.totalSteps)
        case .stopped(let index, _):
            return L10n.format("%@ stopped at step %d of %d. %d steps were sent before it.",
                               name, index + 1, report.totalSteps, report.sentSteps.count)
        case .unconfirmed(let index, _):
            return L10n.format("%@ stopped after step %d of %d, which was sent but not confirmed.",
                               name, index + 1, report.totalSteps)
        case .cancelled(let index):
            return L10n.format("You stopped %@ before step %d of %d.", name, index + 1, report.totalSteps)
        }
    }

    private var reason: String? {
        switch report.outcome {
        case .blocked(_, let reason), .stopped(_, let reason), .unconfirmed(_, let reason): return reason
        case .declined, .completed, .cancelled: return nil
        }
    }

    private var summaryStyle: Color {
        switch report.outcome {
        case .completed: return HisingenTheme.semanticGood
        case .blocked, .stopped, .unconfirmed: return HisingenTheme.semanticWarning
        case .declined, .cancelled: return .secondary
        }
    }
}
