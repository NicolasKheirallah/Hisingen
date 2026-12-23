import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// Shows the year's report exactly as it will be copied or saved.
@MainActor
struct YearInReviewSheet: View {
    let history: HistoryWorkspace
    let vin: String
    @Environment(\.dismiss) private var dismiss
    @State private var year = Calendar.current.component(.year, from: Date())
    @State private var loaded: YearInReview?
    @State private var notice: String?

    private var thisYear: Int { Calendar.current.component(.year, from: Date()) }
    private var review: YearInReview? { loaded?.year == year ? loaded : nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(L10n.text("Year in review")).hisType(.heading, weight: .semibold)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                Button(L10n.text("Done")) { dismiss() }.keyboardShortcut(.cancelAction)
            }
            Stepper(value: $year, in: (thisYear - 10)...thisYear) {
                Text(verbatim: String(year)).monospacedDigit()
            }
            .accessibilityLabel(L10n.text("Year"))
            .accessibilityValue(String(year))
            if let review {
                ScrollView {
                    Text(review.text())
                        .hisType(.caption)
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
            } else {
                ProgressView().controlSize(.small).frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            HStack(spacing: 10) {
                Button(L10n.text("Copy")) { copy() }.buttonStyle(.hisSecondary)
                Button(L10n.text("Export…")) { export() }.buttonStyle(.hisSecondary)
                if let notice { Text(notice).hisType(.micro).foregroundStyle(.secondary) }
            }
            .disabled(review == nil)
        }
        .padding(16)
        .frame(width: 360, height: 420)
        .task(id: year) { await load() }
    }

    private func load() async {
        let wanted = year
        notice = nil
        var months: [PeriodReportInput] = []
        for period in YearInReview.months(of: wanted, now: Date()) {
            months.append(await history.periodReport(vin: vin, vehicleName: "", period: period, redacted: true))
            guard !Task.isCancelled else { return }
        }
        loaded = YearInReview(year: wanted, months: months)
    }

    private func copy() {
        guard let review else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(review.text(), forType: .string)
        announce(L10n.text("Report copied"))
    }

    private func export() {
        guard let review else { return }
        let text = review.text()
        FileExport.save(makeData: { Data(text.utf8) }, type: .plainText,
                        filename: "hisingen-year-\(review.year).txt") { url, error in
            announce(error == nil ? L10n.format("Report saved to %@", url.lastPathComponent)
                                  : L10n.text("The report could not be saved."))
        }
    }

    private func announce(_ text: String) {
        notice = text
        AccessibilityNotification.Announcement(text).post()
    }
}
