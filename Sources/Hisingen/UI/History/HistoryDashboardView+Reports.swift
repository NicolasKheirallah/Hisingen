import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// One period's report: what the car drove, what that cost at the reader's rate, what was spent on
/// maintenance, and what the ownership assumption says the car lost in value.
///
/// Every figure is loaded from local history through `HistoryWorkspace`, and the same loader feeds
/// the recurring report notification, so the card and the banner cannot disagree. The card is its
/// own view with its own state: History's period picker scopes the charts, while this card steps
/// week by week so a reader can read last month's report without moving every other chart.
@MainActor
struct PeriodReportCard: View {
    let history: HistoryWorkspace
    let state: VehicleState
    var fleet = FleetSnapshot()
    /// Changes when the history behind the report does. The loaded report stays on screen until
    /// its replacement is ready.
    var revision = ""
    /// Owned by the dashboard: the Log's lazy stack may discard this card while it is off screen.
    @State var memory = PeriodReportMemory()
    /// Tells the cards beside this one which week or month is on screen.
    var onPeriodChange: (ReportPeriod) -> Void = { _ in }

    @Environment(\.preferencesStore) private var preferences

    @AppStorage(PreferencesStore.privacyRedactionKey) private var redacted = false
    @State private var cadence: ReportCadence = .monthly
    /// 0 is the window the reader is living in, 1 the one before it.
    @State private var periodsBack = 0
    @State private var showMaintenanceSheet = false
    @State private var showComparison = false
    @State private var showOwnershipSheet = false
    @State private var saveNotice: String?
    @State private var automaticFolder: String?

    var body: some View {
        HistoryCardSurface {
            VStack(alignment: .leading, spacing: 12) {
                header
                Button(L10n.text("Compare periods")) { showComparison = true }
                    .buttonStyle(.hisSecondary)
                    .keyboardShortcut("c", modifiers: [.command, .option])
                    .disabled(state.identity.vin.isEmpty)
                if isLoading {
                    ProgressView().controlSize(.small)
                } else if let report {
                    if report.incompleteHistory {
                        Label(L10n.text("Incomplete history"), systemImage: "exclamationmark.triangle")
                    }
                    totals(report)
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    depreciation(report)
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    trips(report)
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    maintenanceLog
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    actions(report)
                } else {
                    Text(L10n.text("Pick another week or month, or drive the car so there is something to report."))
                        .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                    maintenanceLog
                    Button(L10n.text("Ownership figures")) { showOwnershipSheet = true }
                        .buttonStyle(.hisSecondary)
                }
            }
        }
        .task(id: loadKey) { await load() }
        .onChange(of: windowKey, initial: true) { onPeriodChange(selectedPeriod) }
        .sheet(isPresented: $showComparison) {
            ReportComparison(history: history, fleet: fleet, vin: state.identity.vin, period: selectedPeriod)
                .defaultAppStorage(preferences.d)
        }
        .onAppear { automaticFolder = AutomaticReport.folder(in: preferences.d)?.lastPathComponent }
        .sheet(isPresented: $showMaintenanceSheet) { maintenanceSheet }
        .sheet(isPresented: $showOwnershipSheet) { ownershipSheet }
    }

    // MARK: - Header

    private var header: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                CardHeader(symbol: "doc.text", title: L10n.text("Period Report"),
                           color: HisingenTheme.chartPrimary)
                Spacer()
            }
            HStack(spacing: 8) {
                Picker("", selection: Binding(
                    get: { cadence },
                    set: { value in
                        cadence = value
                        periodsBack = 0
                    }
                )) {
                    ForEach(ReportCadence.allCases) { option in
                        Text(option.title).tag(option)
                    }
                }
                .accessibilityLabel(L10n.text("Report period"))
                .pickerStyle(.segmented)
                .labelsHidden()
                .controlSize(.small)
                .fixedSize()
                .accessibilityLabel(L10n.text("Report period"))

                Spacer(minLength: 0)

                Button {
                    periodsBack += 1
                } label: {
                    Image(systemName: "chevron.left").hisType(.label)
                }
                .buttonStyle(.pressable)
                .help(L10n.text("Earlier period"))
                .accessibilityLabel(L10n.text("Earlier period"))

                Text(selectedPeriod.titleText())
                    .hisType(.caption, weight: .medium)
                    .lineLimit(1)
                    .frame(minWidth: 96)

                Button {
                    periodsBack = max(0, periodsBack - 1)
                } label: {
                    Image(systemName: "chevron.right").hisType(.label)
                }
                .buttonStyle(.pressable)
                .disabled(periodsBack == 0)
                .help(L10n.text("Later period"))
                .accessibilityLabel(L10n.text("Later period"))
            }
            if let saveNotice {
                Text(saveNotice)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .transition(.opacity)
            }
        }
    }

    // MARK: - Totals

    private func totals(_ report: PeriodReportInput) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            figureRow(L10n.text("Distance"), report.distanceText)
            if !report.charges.isEmpty {
                figureRow(L10n.text("Energy Delivered"), Format.energyKwh(report.chargingEnergyKwh))
            }
            figureRow(L10n.text("Trips"), Format.count(report.trips.count))
            figureRow(L10n.text("Charges"), Format.count(report.charges.count))
            if report.tripCostCoverage > 0 {
                figureRow(L10n.text("Estimated Trip Cost"),
                          Format.currency(report.tripCost, symbol: report.currencySymbol))
            }
            Divider().opacity(HisingenTheme.dividerOpacity)
            Text(L10n.text("Ownership costs"))
                .hisType(.body, weight: .semibold)
                .accessibilityAddTraits(.isHeader)
            ForEach(report.ownershipRows, id: \.label) { item in
                figureRow(item.label, item.value)
            }
        }
    }

    private func figureRow(_ label: String, _ value: String) -> some View {
        HStack(alignment: .firstTextBaseline) {
            Text(label).hisType(.label).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            Text(value).hisType(.label, weight: .semibold).monospacedDigit()
        }
        .accessibilityElement(children: .contain)
    }

    // MARK: - Depreciation

    private func depreciation(_ report: PeriodReportInput) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(L10n.text("Depreciation")).hisType(.caption, weight: .semibold)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                Button(L10n.text("Ownership figures")) { showOwnershipSheet = true }
                    .buttonStyle(.pressable)
                    .hisType(.label)
            }
            if let figure = report.depreciation {
                figureRow(L10n.text("Value at Start"),
                          Format.currency(figure.valueAtStart, symbol: report.currencySymbol, decimals: 0))
                figureRow(L10n.text("Value at End"),
                          Format.currency(figure.valueAtEnd, symbol: report.currencySymbol, decimals: 0))
                figureRow(L10n.text("Loss in Period"),
                          Format.currency(figure.periodLoss, symbol: report.currencySymbol, decimals: 0))
                if let basis = report.depreciationBasis, !basis.isEmpty {
                    Text(basis)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                }
            } else {
                Text(Depreciation.emptyHint)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    // MARK: - Trips

    private func trips(_ report: PeriodReportInput) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Trips")).hisType(.caption, weight: .semibold)
                .accessibilityAddTraits(.isHeader)
            if report.trips.isEmpty {
                Text(L10n.text("No trips in this period."))
                    .hisType(.label).foregroundStyle(.secondary)
            } else {
                ForEach(Array(report.trips.prefix(8).enumerated()), id: \.offset) { _, trip in
                    HStack(spacing: 8) {
                        Text(Format.shortDate(date: trip.endedAt))
                            .hisType(.label).foregroundStyle(.secondary)
                        Text(Format.distance(km: trip.distanceKm, decimals: 1, unit: report.distanceUnit))
                            .hisType(.caption)
                        Spacer(minLength: 6)
                        Text(tripCostText(trip, report: report))
                            .hisType(.caption, weight: .medium)
                            .monospacedDigit()
                    }
                }
                if report.trips.count > 8 {
                    Text(L10n.format("%d more in the exported report", report.trips.count - 8))
                        .hisType(.label).foregroundStyle(.secondary)
                }
            }
        }
    }

    /// A trip with no reported consumption has no honest cost, so it says so rather than printing
    /// a zero that would read as free.
    private func tripCostText(_ trip: PeriodReportTrip, report: PeriodReportInput) -> String {
        guard let cost = trip.cost else { return L10n.text("No consumption reading") }
        let amount = Format.currency(cost, symbol: report.currencySymbol)
        return trip.priceUsedFallback
            ? L10n.format("%@ · fixed rate", amount)
            : amount
    }

    // MARK: - Maintenance log

    private var maintenanceLog: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(L10n.text("Maintenance Log")).hisType(.caption, weight: .semibold)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                Button(L10n.text("Add entry")) {
                    entryDate = min(Date(), selectedPeriod.end.addingTimeInterval(-1))
                    showMaintenanceSheet = true
                }
                    .buttonStyle(.pressable)
                    .hisType(.label)
            }
            let entries = memory.maintenance(for: state.identity.vin).filter { selectedPeriod.contains($0.date) }
            if entries.isEmpty {
                Text(L10n.text("No maintenance entries in this period."))
                    .hisType(.label).foregroundStyle(.secondary)
            } else {
                ForEach(entries) { entry in
                    HStack(spacing: 8) {
                        Text(Format.shortDate(date: entry.date))
                            .hisType(.label).foregroundStyle(.secondary)
                        Text(entry.kind.title).hisType(.label).foregroundStyle(.secondary)
                        if !redacted { Text(entry.title).hisType(.caption).lineLimit(1) }
                        Spacer(minLength: 6)
                        if let cost = entry.cost {
                            Text(Format.currency(cost, symbol: preferences.currencySymbol))
                                .hisType(.caption, weight: .medium).monospacedDigit()
                        }
                        MaintenanceDeleteButton(history: history, entry: entry, activeVIN: state.identity.vin) {
                            memory.invalidate()
                        }
                    }
                }
            }
        }
    }

    // MARK: - Actions

    private func actions(_ report: PeriodReportInput) -> some View {
        HStack(spacing: 10) {
            Button(L10n.text("Copy")) { copyReport() }
                .help(L10n.text("Copy report"))
                .buttonStyle(.pressable)
                .hisType(.label)
            Menu(L10n.text("Export…")) {
                Button("PDF") { exportPDF(report) }
                Button(L10n.text("Plain Text")) { export(report) }
                Divider()
                if let folder = automaticFolder {
                    Button(L10n.format("Stop Saving to “%@”", folder)) { setAutomaticFolder(nil) }
                } else {
                    Button(L10n.text("Save Every Month as PDF…")) { chooseAutomaticFolder() }
                }
            }
            .menuStyle(.borderlessButton)
            .fixedSize()
            .hisType(.label)
            if let folder = automaticFolder {
                Text(AutomaticReport.lastFailed(in: preferences.d)
                     ? L10n.format("Last month could not be saved to “%@”. Trying again later.", folder)
                     : L10n.format("Each finished month is saved to “%@”.", folder))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
    }

    private func copyReport() {
        guard let report else { return }
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        pasteboard.setString(VehiclePeriodReport.text(report, redact: preferences.privacyRedactionEnabled),
                             forType: .string)
        announce(L10n.text("Report copied"))
    }

    static func exportData(for report: PeriodReportInput, preferences: PreferencesStore) -> @MainActor () -> Data {
        let redact = preferences.privacyRedactionEnabled
        return {
            Data(VehiclePeriodReport.text(report, redact: redact || preferences.privacyRedactionEnabled).utf8)
        }
    }

    private func export(_ report: PeriodReportInput) {
        FileExport.save(
            makeData: Self.exportData(for: report, preferences: preferences), type: .plainText,
            filename: VehiclePeriodReport.fileName(report)
        ) { url, error in
            if error != nil {
                announce(L10n.text("The report could not be saved."))
            } else {
                announce(L10n.format("Report saved to %@", url.lastPathComponent))
            }
        }
    }

    private func exportPDF(_ report: PeriodReportInput) {
        let document = LogDocument.periodReport(report)
        FileExport.save(document.pdfData(), type: .pdf, filename: document.fileName + ".pdf") { url, error in
            announce(error == nil ? L10n.format("Report saved to %@", url.lastPathComponent)
                     : L10n.text("The report could not be saved."))
        }
    }

    private func chooseAutomaticFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.message = L10n.text("Choose where Hisingen saves a PDF of each month when it ends.")
        panel.begin { result in
            guard result == .OK, let url = panel.url else { return }
            MainActor.assumeIsolated { setAutomaticFolder(url) }
        }
    }

    private func setAutomaticFolder(_ folder: URL?) {
        AutomaticReport.setFolder(folder, in: preferences.d)
        automaticFolder = folder?.lastPathComponent
        NotificationCenter.default.post(name: AutomaticReport.folderChanged, object: nil)
    }

    private func announce(_ text: String) {
        saveNotice = text
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(4))
            if saveNotice == text { saveNotice = nil }
        }
    }

    // MARK: - Sheets

    @State private var entryKind: MaintenanceKind = .service
    @State private var entryDate = Date()
    @State private var entryTitle = ""
    @State private var entryCost = ""
    @State private var entryOdometer = ""
    @State private var entryNotes = ""

    private var maintenanceSheet: some View {
        let validation = MaintenanceEntryValidation.validate(
            title: entryTitle, costText: entryCost, odometerText: entryOdometer)
        return VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Add Maintenance Entry")).hisType(.heading, weight: .semibold)
            Picker(L10n.text("Kind"), selection: $entryKind) {
                ForEach(MaintenanceKind.allCases) { kind in
                    Text(kind.title).tag(kind)
                }
            }
            .controlSize(.small)
            DatePicker(L10n.text("Date"), selection: $entryDate, displayedComponents: .date)
                .controlSize(.small)
            HistoryDashboardView.LabeledField(
                title: L10n.text("What was done"), text: $entryTitle,
                reason: validation.reason(for: .title))
            HistoryDashboardView.LabeledField(
                title: L10n.text("Cost, optional"), text: $entryCost,
                reason: validation.reason(for: .cost))
            HistoryDashboardView.LabeledField(
                title: L10n.text("Odometer (km), optional"), text: $entryOdometer,
                reason: validation.reason(for: .odometer))
            HistoryDashboardView.LabeledField(
                title: L10n.text("Notes, optional"), text: $entryNotes)
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { showMaintenanceSheet = false }
                Button(L10n.text("Save")) {
                    saveEntry(validation)
                }
                .buttonStyle(.hisProminent)
                .keyboardShortcut(.defaultAction)
                .disabled(!validation.isValid)
            }
            Text(L10n.text("Maintenance entries stay on this Mac and appear in the period report."))
                .hisType(.label).foregroundStyle(.secondary)
        }
        .padding(16)
        .frame(width: 320)
    }

    private func saveEntry(_ validation: MaintenanceEntryValidation) {
        guard validation.isValid else { return }
        let entry = MaintenanceEntry(
            vin: state.identity.vin, date: entryDate, odometerKm: validation.odometerKm,
            kind: entryKind, title: validation.title, notes: entryNotes, cost: validation.cost)
        guard history.addMaintenanceEntry(entry) != nil else {
            announce(L10n.text("The entry could not be saved."))
            return
        }
        entryTitle = ""; entryCost = ""; entryOdometer = ""; entryNotes = ""
        showMaintenanceSheet = false
        memory.invalidate()
        announce(L10n.text("Maintenance entry saved"))
    }

    @State private var purchasePrice = ""
    @State private var purchaseDate = Date()
    @State private var annualDecline = "15"

    private var ownershipSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Ownership Figures")).hisType(.heading, weight: .semibold)
            Text(Depreciation.emptyHint)
                .hisType(.label).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HistoryDashboardView.LabeledField(
                title: L10n.text("Purchase price"), text: $purchasePrice)
            DatePicker(L10n.text("Purchase date"), selection: $purchaseDate,
                       in: ...Date(), displayedComponents: .date)
                .controlSize(.small)
            HistoryDashboardView.LabeledField(
                title: L10n.text("Annual value decline (%)"), text: $annualDecline)
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { showOwnershipSheet = false }
                Button(L10n.text("Save")) { saveOwnership() }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(!ownershipInputIsValid)
            }
        }
        .padding(16)
        .frame(width: 320)
    }

    private var ownershipInputIsValid: Bool {
        guard let price = number(purchasePrice), price > 0,
              let decline = number(annualDecline), decline > 0,
              decline <= DepreciationAssumption.maximumAnnualDeclinePercent else { return false }
        return true
    }

    private func saveOwnership() {
        guard let price = number(purchasePrice), let decline = number(annualDecline) else { return }
        let ownership = VehicleOwnership(
            vin: state.identity.vin,
            assumption: DepreciationAssumption(
                purchasePrice: price, purchaseDate: purchaseDate,
                annualDeclinePercent: decline))
        guard history.saveOwnership(ownership) else {
            announce(L10n.text("The ownership figures could not be saved."))
            return
        }
        showOwnershipSheet = false
        memory.invalidate()
        announce(L10n.text("Ownership figures saved"))
    }

    private func number(_ text: String) -> Double? {
        Double(text.replacingOccurrences(of: ",", with: ".")
            .replacingOccurrences(of: " ", with: "")
            .trimmingCharacters(in: .whitespaces))
    }

    // MARK: - Loading

    /// Which window is on screen. `periodsBack` steps the selected window backwards, so "0" is the
    /// window the reader is living in.
    private var selectedPeriod: ReportPeriod {
        var period = cadence.period(containing: Date())
        for _ in 0..<periodsBack {
            period = cadence.completedPeriod(endingAt: period.start)
        }
        return period
    }

    /// What the report describes. A report for another window is never shown under this one.
    private var windowKey: String {
        "\(cadence.rawValue)|\(selectedPeriod.start.timeIntervalSince1970)|\(redacted)|\(state.identity.vin)"
    }

    private var loadKey: String { "\(windowKey)|\(revision)|\(memory.generation)" }

    private var report: PeriodReportInput? { memory.report(for: windowKey) }
    private var isLoading: Bool { !memory.hasReport(for: windowKey) }

    private func load() async {
        let vin = state.identity.vin
        let window = windowKey
        let key = loadKey
        guard !memory.isCurrent(key) else {
            seedOwnershipFields()
            return
        }
        let log = await history.ownershipLog(for: vin)
        guard !Task.isCancelled else { return }
        memory.store(log, for: vin)
        seedOwnershipFields()
        let period = selectedPeriod
        let name = preferences.formattedVehicleTitle(
            vin: state.identity.vin,
            modelName: state.identity.modelName,
            modelYear: state.identity.modelYear,
            registrationNo: state.identity.registrationNo)
        let loaded = await history.periodReport(
            vin: vin, vehicleName: name, period: period,
            redacted: preferences.privacyRedactionEnabled)
        guard !Task.isCancelled else { return }
        memory.store(
            loaded.isEmpty && !loaded.incompleteHistory && loaded.depreciation == nil ? nil : loaded,
            window: window, key: key)
    }

    /// A background reload must not replace figures the reader is typing.
    private func seedOwnershipFields() {
        guard !showOwnershipSheet,
              let assumption = memory.ownership(for: state.identity.vin)?.assumption else { return }
        purchasePrice = Format.number(assumption.purchasePrice, decimals: 0)
        purchaseDate = assumption.purchaseDate
        annualDecline = Format.number(assumption.annualDeclinePercent, decimals: 0)
    }
}

/// The last loaded period report, kept while the Log is open so scrolling the card away and back
/// neither re-reads the history nor collapses the card to a spinner.
@MainActor
@Observable
final class PeriodReportMemory {
    private var loaded: (window: String, key: String, report: PeriodReportInput?)?
    private var log: (vin: String, value: HistoryWorkspace.OwnershipLog)?
    /// Part of the card's load key, so an edit reloads the report while the old one stays visible.
    private(set) var generation = 0

    func hasReport(for window: String) -> Bool { loaded?.window == window }
    func report(for window: String) -> PeriodReportInput? { hasReport(for: window) ? loaded?.report : nil }
    func isCurrent(_ key: String) -> Bool { loaded?.key == key }
    func maintenance(for vin: String) -> [MaintenanceEntry] { log?.vin == vin ? log?.value.maintenance ?? [] : [] }
    func ownership(for vin: String) -> VehicleOwnership? { log?.vin == vin ? log?.value.ownership : nil }

    func store(_ report: PeriodReportInput?, window: String, key: String) {
        loaded = (window, key, report)
    }

    func store(_ log: HistoryWorkspace.OwnershipLog, for vin: String) {
        self.log = (vin, log)
    }

    func invalidate() { generation &+= 1 }
}

@MainActor
struct MaintenanceDeleteButton: View {
    let history: HistoryWorkspace
    let entry: MaintenanceEntry
    let activeVIN: String
    let didDelete: () -> Void
    @Environment(\.preferencesStore) private var preferences
    @State private var confirming = false
    @State private var failed = false

    private var identifier: String {
        var fields = [entry.kind.title, Format.dateFormatter.string(from: entry.date)]
        if let cost = entry.cost { fields.append(Format.currency(cost, symbol: preferences.currencySymbol)) }
        return fields.joined(separator: " · ")
    }

    var body: some View {
        Button {
            confirming = true
        } label: {
            Image(systemName: "trash").hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
                .frame(width: 24, height: 24)
                .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .disabled(activeVIN != entry.vin)
        .help(L10n.text("Delete"))
        .accessibilityLabel(L10n.format("%@, %@", L10n.text("Delete"), identifier))
        .confirmationDialog(L10n.text("Delete this entry?"), isPresented: $confirming, titleVisibility: .visible) {
            Button(L10n.text("Delete"), role: .destructive) {
                guard activeVIN == entry.vin else { return }
                if history.deleteMaintenanceEntry(id: entry.id, vin: entry.vin) {
                    didDelete()
                } else {
                    failed = true
                }
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(identifier)
        }
        .alert(L10n.text("The entry could not be deleted."), isPresented: $failed) {
            Button(L10n.text("OK")) { failed = false }
        }
        .onChange(of: activeVIN) { _, _ in
            confirming = false
            failed = false
        }
    }
}
