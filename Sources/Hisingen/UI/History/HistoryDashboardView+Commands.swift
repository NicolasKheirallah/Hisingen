import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – what was sent to the car, and what came of it.

extension HistoryDashboardView {
    var automationHistoryCard: some View {
        let stats = commandStatistics
        let failed = commands.count { $0.status == "failed" }
        return HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HistorySectionHeading(symbol: "command", title: L10n.text("Automation & Commands"), color: HisingenTheme.semanticWarning)
                HStack(spacing: 12) {
                    curveStat(L10n.text("Commands"), Format.count(stats.totalCount))
                    if let rate = stats.successRatePct { curveStat(L10n.text("Confirmed"), Format.percent(rate)) }
                    if failed > 0 { curveStat(L10n.text("Failed"), Format.count(failed)) }
                    if let mostUsed = stats.mostUsedCommand {
                        curveStat(L10n.text("Most Used"), RemoteCommand.title(forIdentifier: mostUsed))
                    }
                }
                CommandTimingRows(history: history, commands: commands)
                PaginatedSection(items: LogCommandRun.build(commands), pageSize: preferences.historyPageSize(for: .historyAutomations),
                                 resetKeys: [periodScopeKey],
                                 emptyMessage: L10n.text("No automations ran in this period.")) { runs, footer in
                    ForEach(runs) { commandRow($0) }
                    footer
                }
            }
        }
    }

    private func commandRow(_ run: LogCommandRun) -> some View {
        let outcome = auditOutcome(run.latest.status)
        return HStack(alignment: .firstTextBaseline, spacing: 8) {
            HisSymbol(outcome.symbol)
                .hisType(.label)
                .foregroundStyle(outcome.color)
                .frame(width: 16)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 1) {
                HStack(spacing: 6) {
                    Text(RemoteCommand.title(forIdentifier: run.latest.command)).hisType(.body).foregroundStyle(HisingenTheme.ink)
                    if run.count > 1 {
                        Text("× \(Format.count(run.count))").hisType(.label).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted)
                    }
                }
                Text(outcome.label).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                if let message = run.latest.errorMessage, !message.isEmpty {
                    Text(message).hisType(.label).foregroundStyle(HisingenTheme.inkMuted).lineLimit(2).help(message)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            Text(Format.dateTimeFormatter.string(from: run.latest.executedAt))
                .hisType(.label).monospacedDigit().foregroundStyle(HisingenTheme.inkMuted)
        }
        .padding(.vertical, 3)
        .accessibilityElement(children: .combine)
    }
}
