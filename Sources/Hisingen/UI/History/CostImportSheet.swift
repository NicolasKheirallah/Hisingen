import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// History → Import receipts, and History → Reconcile a bill. Both read a CSV file, ask which
/// column is which and show what would happen before anything is saved.
@MainActor
struct CostImportSheet: View {
    enum Mode: String, Identifiable {
        case receipts, bill
        var id: String { rawValue }
    }

    let mode: Mode
    let history: HistoryWorkspace
    let preferences: PreferencesStore
    let vin: String
    let onChange: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var table: StatementTable?
    @State private var fileName = ""
    @State private var mapping: [StatementField: Int] = [:]
    @State private var receipts: HistoryWorkspace.ReceiptPreview?
    /// Proposal id to the chosen session. An absent entry is left out of the import.
    @State private var choices: [Int: String] = [:]
    @State private var addsUnmatched = false
    @State private var billLines: [(line: BillLine, fingerprint: String)] = []
    @State private var billDuplicates = 0
    @State private var skippedRows = 0
    @State private var imports: [CostImportBatch] = []
    @State private var result: (BillReconciliation, batterySide: Int)?
    @State private var message: String?
    @State private var isWorking = false
    @State private var splitsCharges = true

    private static let listedRows = 200
    private var fields: [StatementField] {
        mode == .receipts ? [.start, .end, .energy, .amount, .currency] : StatementField.allCases
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(mode == .receipts ? L10n.text("Import charging receipts") : L10n.text("Reconcile a bill"))
                .hisType(.heading, weight: .semibold)
            Text(mode == .receipts
                 ? L10n.text("A CSV file with the time, energy and price of each public charge. Nothing is saved before you import.")
                 : L10n.text("A CSV export of your electricity bill. It is compared with the home charging of every vehicle."))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    Button(L10n.text("Choose CSV file…")) { chooseFile() }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                    if table != nil { mappingRows }
                    if receipts != nil { receiptRows }
                    if !billLines.isEmpty || billDuplicates > 0 { billRows }
                    if let result { reconciliation(result.0, batterySide: result.batterySide) }
                    if let message {
                        Text(message)
                            .hisType(.label)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    if !imports.isEmpty { previousImports }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            HStack {
                if isWorking { ProgressView().controlSize(.small) }
                Spacer()
                Button(L10n.text("Done")) { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(16)
        .frame(width: 440, height: 540)
        .onAppear { imports = history.costImports(mode == .receipts ? .receipts : .bill) }
    }

    // MARK: - File and columns

    private func chooseFile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.commaSeparatedText, .plainText]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.begin { response in
            guard response == .OK, let url = panel.url else { return }
            read(url)
        }
    }

    private func read(_ url: URL) {
        reset()
        let size = (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0
        guard size <= 5_000_000, let data = try? Data(contentsOf: url),
              let text = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1),
              let parsed = StatementTable.parse(text) else {
            message = L10n.text("This is not a CSV file with a header row, or it is larger than 5 MB.")
            return
        }
        table = parsed
        fileName = url.lastPathComponent
        mapping = StatementField.guess(header: parsed.header)
    }

    private func reset() {
        table = nil
        receipts = nil
        choices = [:]
        billLines = []
        billDuplicates = 0
        result = nil
        message = nil
    }

    @ViewBuilder
    private var mappingRows: some View {
        if let table {
            VStack(alignment: .leading, spacing: 6) {
                ForEach(fields) { field in
                    Picker(field.title, selection: Binding(
                        get: { mapping[field] },
                        set: { mapping[field] = $0; receipts = nil; billLines = []; billDuplicates = 0 }
                    )) {
                        Text(L10n.text("Not in file")).tag(Int?.none)
                        ForEach(table.header.indices, id: \.self) { index in
                            Text(verbatim: table.header[index]).tag(Int?.some(index))
                        }
                    }
                }
                Button(L10n.text("Preview")) { preview(table) }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .disabled(mapping[.start] == nil || mapping[.amount] == nil
                              || (mode == .receipts && mapping[.energy] == nil) || isWorking)
            }
        }
    }

    private func preview(_ table: StatementTable) {
        message = nil
        result = nil
        if mode == .bill {
            let read = StatementRow.read(table, mapping: mapping, defaultCurrency: preferences.currencySymbol)
            var known = history.importedBillFingerprints
            billDuplicates = 0
            billLines = read.rows.compactMap { row in
                guard known.insert(row.fingerprint).inserted else {
                    billDuplicates += 1
                    return nil
                }
                let category = BillLine.Category.guess(description: row.description, energyKwh: row.energyKwh)
                return (BillLine(start: row.start, end: row.end, energyKwh: row.energyKwh, amount: row.amount,
                                 currency: row.currency, category: category, description: row.description),
                        row.fingerprint)
            }
            skippedRows = read.skipped
            return
        }
        isWorking = true
        Task {
            let preview = await history.receiptPreview(table: table, mapping: mapping, vin: vin)
            receipts = preview
            skippedRows = preview.skippedRows
            choices = Dictionary(uniqueKeysWithValues: preview.proposals.compactMap { proposal in
                proposal.status == .matched ? (proposal.id, proposal.candidates[0]) : nil
            })
            isWorking = false
        }
    }

    // MARK: - Receipts

    private var plannedImports: [ReceiptImport] {
        guard let receipts else { return [] }
        return receipts.proposals.compactMap { proposal in
            if let session = choices[proposal.id] {
                return ReceiptImport(receipt: proposal.receipt, sessionID: session)
            }
            guard addsUnmatched, proposal.status == .unmatched, (proposal.receipt.energyKwh ?? 0) > 0 else { return nil }
            return ReceiptImport(receipt: proposal.receipt, sessionID: nil)
        }
    }

    @ViewBuilder
    private var receiptRows: some View {
        if let receipts {
            let claimed = plannedImports.compactMap(\.sessionID)
            let clash = Set(claimed).count != claimed.count
            VStack(alignment: .leading, spacing: 8) {
                skippedNote
                ForEach(receipts.proposals.prefix(Self.listedRows)) { proposal in
                    receiptRow(proposal, sessions: receipts.sessions)
                    PanelRule()
                }
                if receipts.proposals.count > Self.listedRows {
                    Text(L10n.format("And %d more.", receipts.proposals.count - Self.listedRows)).hisType(.caption)
                }
                if receipts.proposals.contains(where: { $0.status == .unmatched }) {
                    Toggle(L10n.text("Add unmatched receipts as public sessions"), isOn: $addsUnmatched)
                }
                if clash {
                    InlineValidationLabel(message: L10n.text("Two receipts point at the same session. Change one of them."))
                }
                Button(L10n.format("Import %d receipts", plannedImports.count)) { importReceipts() }
                    .buttonStyle(.hisProminent)
                    .controlSize(.small)
                    .disabled(plannedImports.isEmpty || clash)
            }
        }
    }

    private func receiptRow(
        _ proposal: ReceiptMatching.Proposal, sessions: [String: HistoricalChargingSession]
    ) -> some View {
        let receipt = proposal.receipt
        return VStack(alignment: .leading, spacing: 3) {
            Text([Format.dateTimeFormatter.string(from: receipt.start),
                  receipt.energyKwh.map { Format.energyKwh($0) },
                  Format.currency(receipt.amount, symbol: receipt.currency, decimals: 2)]
                .compactMap { $0 }.joined(separator: " · "))
                .hisType(.label, weight: .medium)
                .monospacedDigit()
            Text(status(proposal.status))
                .hisType(.caption)
                .foregroundStyle(.secondary)
            if !proposal.candidates.isEmpty {
                Picker(L10n.text("Session"), selection: Binding(
                    get: { choices[proposal.id] }, set: { choices[proposal.id] = $0 }
                )) {
                    Text(L10n.text("Skip")).tag(String?.none)
                    ForEach(proposal.candidates, id: \.self) { id in
                        if let session = sessions[id] {
                            Text(verbatim: "\(Format.dateTimeFormatter.string(from: session.startedAt)) · \(Format.energyKwh(session.energyDeliveredKwh))")
                                .tag(String?.some(id))
                        }
                    }
                }
                if let id = choices[proposal.id], sessions[id]?.costManuallyEdited == true {
                    Text(L10n.text("This session has a cost you typed. It stays; the receipt is only linked."))
                        .hisType(.caption)
                }
            }
        }
    }

    private func status(_ status: ReceiptMatching.Status) -> String {
        switch status {
        case .matched: L10n.text("Matches one session")
        case .competing: L10n.text("Competing matches. Choose the session.")
        case .currencyDiffers: L10n.text("The session was recorded in another currency. Choose it to confirm.")
        case .unmatched: L10n.text("No session matches the time and energy")
        case .duplicate: L10n.text("Already imported or repeated in the file")
        }
    }

    private func importReceipts() {
        guard let count = history.importReceipts(plannedImports, vin: vin, fileName: fileName) else {
            message = L10n.text("The receipts could not be saved.")
            return
        }
        reset()
        message = L10n.format("Imported %d receipts.", count)
        imports = history.costImports(.receipts)
        onChange()
    }

    // MARK: - Bill

    @ViewBuilder
    private var skippedNote: some View {
        if skippedRows > 0 {
            Text(L10n.format("%d rows could not be read and are left out.", skippedRows)).hisType(.caption)
        }
    }

    private var billRows: some View {
        VStack(alignment: .leading, spacing: 6) {
            skippedNote
            if billDuplicates > 0 {
                Text(L10n.format("Lines already imported or repeated: %d", billDuplicates)).hisType(.caption)
            }
            ForEach(billLines.indices.prefix(Self.listedRows), id: \.self) { index in
                let line = billLines[index].line
                Picker(selection: Binding(
                    get: { billLines[index].line.category },
                    set: { billLines[index].line.category = $0 }
                )) {
                    ForEach(BillLine.Category.allCases) { category in
                        Text(category.title).tag(category)
                    }
                } label: {
                    Text(verbatim: [Format.dateFormatter.string(from: line.start), line.description,
                                    line.energyKwh.map { Format.energyKwh($0) } ?? "",
                                    Format.currency(line.amount, symbol: line.currency, decimals: 2)]
                        .filter { !$0.isEmpty }.joined(separator: " · "))
                        .hisType(.caption)
                }
            }
            if billLines.count > Self.listedRows {
                Text(L10n.format("And %d more.", billLines.count - Self.listedRows)).hisType(.caption)
            }
            if !billLines.isEmpty {
                Button(L10n.format("Import %d lines and compare", billLines.count)) {
                    guard let batch = history.importBill(billLines, fileName: fileName) else {
                        message = L10n.text("The bill could not be saved.")
                        return
                    }
                    reset()
                    imports = history.costImports(.bill)
                    compare(batch)
                }
                .buttonStyle(.hisProminent)
                .controlSize(.small)
            }
        }
    }

    private func compare(_ batch: String) {
        isWorking = true
        message = nil
        Task {
            let comparison = await history.reconcileBill(batch: batch)
            switch comparison.0 {
            case .success(let value): result = (value, comparison.batterySideSessions)
            case .failure(.mixedCurrencies): message = L10n.text("The bill mixes currencies, so it cannot be totalled.")
            case .failure(.empty): message = L10n.text("This statement has no lines.")
            }
            isWorking = false
        }
    }

    private func reconciliation(_ bill: BillReconciliation, batterySide: Int) -> some View {
        func money(_ amount: Double) -> String { Format.currency(amount, symbol: bill.currency, decimals: 2) }
        return VStack(alignment: .leading, spacing: 4) {
            if let period = bill.period {
                Text(L10n.format("%@ to %@", Format.dateFormatter.string(from: period.lowerBound),
                                 Format.dateFormatter.string(from: period.upperBound)))
                    .hisType(.body, weight: .medium)
            }
            KVRow(L10n.text("Bill total"), money(bill.totalAmount))
            KVRow(L10n.text("Energy on the bill"),
                  "\(Format.energyKwh(bill.billedEnergyKwh)) · \(money(bill.energyAmount))")
            KVRow(L10n.text("Matched to charging"),
                  "\(Format.energyKwh(bill.chargedKwh)) · \(money(bill.chargedAmount))")
            KVRow(L10n.text("Taxes"), money(bill.taxAmount))
            KVRow(L10n.text("Standing fees"), money(bill.standingFeeAmount))
            if bill.otherAmount != 0 { KVRow(L10n.text("Other lines"), money(bill.otherAmount)) }
            KVRow(L10n.text("Billed energy with no session"), Format.energyKwh(bill.unmatchedBilledKwh))
            if bill.unmatchedChargedKwh > 0.005 {
                KVRow(L10n.text("Charging above the billed energy"), Format.energyKwh(bill.unmatchedChargedKwh))
            }
            KVRow(L10n.text("Missing intervals"), String(bill.missingIntervals.count))
            ForEach(bill.missingIntervals.prefix(10), id: \.start) { gap in
                Text(L10n.format("%@ to %@", Format.dateTimeFormatter.string(from: gap.start),
                                 Format.dateTimeFormatter.string(from: gap.end)))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            if bill.chargedInMissingKwh > 0.005 {
                KVRow(L10n.text("Charging in missing intervals"), Format.energyKwh(bill.chargedInMissingKwh))
            }
            splitRows(bill)
            Text(L10n.text("Session energy is spread evenly over each session."))
                .hisType(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            if batterySide > 0 {
                Text(L10n.format("Sessions measured at the battery, which reads below the meter: %d", batterySide))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder
    private func splitRows(_ bill: BillReconciliation) -> some View {
        if !bill.allocations.isEmpty {
            Text(L10n.text("Split by car")).hisType(.body, weight: .medium).padding(.top, 4)
            Toggle(L10n.text("Divide taxes and fees by energy"), isOn: $splitsCharges)
                .toggleStyle(.checkbox)
                .hisType(.caption)
            ForEach(bill.shares(includingCharges: splitsCharges)) { share in
                KVRow(ownerName(share.vin),
                      "\(Format.energyKwh(share.energyKwh)) · \(Format.currency(share.amount, symbol: bill.currency, decimals: 2))")
            }
        }
    }

    private func ownerName(_ vin: String?) -> String {
        guard let vin else { return L10n.text("Unassigned") }
        guard !vin.isEmpty else { return L10n.text("Guest") }
        let nickname = preferences.vehicleNickname(for: vin)
        if !nickname.isEmpty { return nickname }
        return preferences.privacyRedactionEnabled ? L10n.text("Car") : "…" + vin.suffix(6)
    }

    // MARK: - Earlier imports

    private var previousImports: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Earlier imports")).hisType(.body, weight: .medium)
            ForEach(imports) { batch in
                HStack(spacing: 8) {
                    Text(verbatim: "\(batch.fileName) · \(Format.dateFormatter.string(from: batch.importedAt)) · \(batch.rowCount)")
                        .hisType(.caption)
                        .lineLimit(1)
                        .truncationMode(.middle)
                    Spacer()
                    if mode == .bill {
                        Button(L10n.text("Compare")) { compare(batch.id) }
                    }
                    Button(mode == .bill ? L10n.text("Remove") : L10n.text("Undo import")) {
                        history.removeCostImport(id: batch.id)
                        imports = history.costImports(batch.kind)
                        receipts = nil
                        result = nil
                        onChange()
                    }
                    .accessibilityLabel(L10n.format("Remove %@", batch.fileName))
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
        }
    }
}
