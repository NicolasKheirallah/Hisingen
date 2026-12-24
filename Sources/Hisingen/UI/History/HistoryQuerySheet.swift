import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// A typed question that fills two filters. The filters work without it.
@MainActor
struct HistoryQuerySheet: View {
    let history: HistoryWorkspace
    let vin: String
    @Environment(\.dismiss) private var dismiss
    @State private var question = ""
    @State private var metric: HistoryQuery.Metric = .distance
    @State private var span: HistoryQuery.Span = .thisMonth
    @State private var notice: String?
    @State private var loaded: (key: Key, answer: HistoryQueryAnswer)?

    private struct Key: Hashable {
        let metric: HistoryQuery.Metric
        let span: HistoryQuery.Span
    }

    private static let listed = 100
    private var key: Key { Key(metric: metric, span: span) }
    private var answer: HistoryQueryAnswer? { loaded?.key == key ? loaded?.answer : nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(L10n.text("Ask your history")).hisType(.heading, weight: .semibold)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                Button(L10n.text("Done")) { dismiss() }.keyboardShortcut(.cancelAction)
            }
            HStack(spacing: 8) {
                TextField(L10n.text("How far did I drive last month?"), text: $question)
                    .textFieldStyle(.roundedBorder)
                    .onSubmit(ask)
                Button(L10n.text("Ask"), action: ask).buttonStyle(.hisSecondary)
                    .disabled(question.trimmingCharacters(in: .whitespaces).isEmpty)
            }
            if let notice {
                Text(notice).hisType(.micro).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                Picker(L10n.text("Figure"), selection: $metric) {
                    ForEach(HistoryQuery.Metric.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Picker(L10n.text("Period"), selection: $span) {
                    ForEach(spans, id: \.self) { Text($0.title).tag($0) }
                }
            }
            results
        }
        .padding(16)
        .frame(width: 380, height: 440)
        .task(id: key) { await load() }
    }

    private var spans: [HistoryQuery.Span] {
        HistoryQuery.Span.fixed.contains(span) ? HistoryQuery.Span.fixed : HistoryQuery.Span.fixed + [span]
    }

    @ViewBuilder private var results: some View {
        let interval = span.interval(now: Date())
        Text(L10n.format("%@–%@", Format.shortDate(date: interval.start),
                         Format.shortDate(date: interval.end.addingTimeInterval(-1))))
            .hisType(.micro).foregroundStyle(.secondary)
        if let answer {
            Text(answer.figure).hisType(.heading, weight: .semibold).monospacedDigit()
                .accessibilityLabel("\(metric.title): \(answer.figure)")
            if let note = answer.note { Text(note).hisType(.micro).foregroundStyle(.secondary) }
            Text(L10n.format("Records used: %d", answer.records.count)).hisType(.micro, weight: .semibold)
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 3) {
                    ForEach(Array(answer.records.prefix(Self.listed).enumerated()), id: \.offset) { _, record in
                        Text(record).hisType(.caption).monospacedDigit()
                    }
                    if answer.records.count > Self.listed {
                        Text(L10n.format("%d older records are counted but not listed.",
                                         answer.records.count - Self.listed))
                            .hisType(.micro).foregroundStyle(.secondary)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        } else {
            ProgressView().controlSize(.small).frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private func ask() {
        let query = HistoryQuery.parse(question)
        if query.unsupported || query.metric == nil {
            notice = L10n.text("That question cannot be answered. Choose a figure and a period below.")
        } else {
            metric = query.metric ?? metric
            if let named = query.span {
                span = named
                notice = nil
            } else {
                notice = L10n.format("No period recognised, so this shows %@.", span.title)
            }
        }
        if let notice { AccessibilityNotification.Announcement(notice).post() }
    }

    private func load() async {
        let wanted = key
        let interval = wanted.span.interval(now: Date())
        let report = await history.periodReport(
            vin: vin, vehicleName: "",
            period: ReportPeriod(cadence: .monthly, start: interval.start, end: interval.end),
            redacted: true)
        guard !Task.isCancelled else { return }
        let answer = HistoryQueryAnswer(metric: wanted.metric, report: report)
        loaded = (wanted, answer)
        AccessibilityNotification.Announcement("\(wanted.metric.title): \(answer.figure)").post()
    }
}
