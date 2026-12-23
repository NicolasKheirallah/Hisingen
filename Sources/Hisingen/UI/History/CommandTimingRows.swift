import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Provider response and observed effect, each with its own sample count.
struct CommandTimingRows: View {
    let history: HistoryWorkspace
    let commands: [RemoteCommandAuditRecord]

    @State private var seconds: [String: Double] = [:]

    var body: some View {
        let timing = CommandTiming.summarize(commands, confirmationSeconds: seconds)
        VStack(alignment: .leading, spacing: 2) {
            row(L10n.text("Service answer"), timing.response)
            row(L10n.text("Effect seen in the car"), timing.observed)
            if let rate = timing.confirmationRatePct {
                Text(L10n.format("Confirmed %d of %d observable commands (%@).", timing.confirmed,
                                 timing.confirmed + timing.unconfirmed, Format.percent(rate, decimals: 0)))
                    .hisType(.micro).foregroundStyle(.secondary)
            }
            if timing.unobservable > 0 {
                Text(L10n.format("%d commands cannot be observed and are not in the rate.", timing.unobservable))
                    .hisType(.micro).foregroundStyle(.secondary)
            }
        }
        .fixedSize(horizontal: false, vertical: true)
        .task(id: commands.map(\.id)) {
            var found: [String: Double] = [:]
            for vin in Set(commands.map(\.vin)) {
                for record in history.database.history.metrics(for: vin, metric: .commandConfirmation) {
                    if let ref = record.ref, let value = record.value { found[ref] = value }
                }
            }
            seconds = found
        }
    }

    @ViewBuilder
    private func row(_ title: String, _ latency: CommandTiming.Latency?) -> some View {
        if let latency {
            Text(L10n.format("%@: median %@ s, slowest 5%% above %@ s (%d samples)", title,
                             Self.number(latency.median), Self.number(latency.tail), latency.samples))
                .hisType(.micro).monospacedDigit()
        }
    }

    private static func number(_ value: Double) -> String {
        String(format: "%.1f", locale: L10n.displayLocale, value)
    }
}
