import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct WarrantyView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var terms: [WarrantyTerm] = []
    @State private var component: WarrantyTerm.Component = .vehicle
    @State private var start = Date()
    @State private var months = ""
    @State private var limit = ""
    @State private var threshold = ""
    @State private var verified = false

    private var unit: DistanceUnit { preferences.distanceUnit }

    var body: some View {
        ForEach(terms) { row($0) }
        Picker(L10n.text("Component"), selection: $component) {
            ForEach(WarrantyTerm.Component.allCases) { Text(title($0)).tag($0) }
        }
        DatePicker(L10n.text("Coverage start"), selection: $start, displayedComponents: .date)
        HistoryDashboardView.LabeledField(title: L10n.text("Months of coverage"), text: $months)
        HistoryDashboardView.LabeledField(title: L10n.format("Ends at odometer (%@)", unit.suffix), text: $limit)
        if component == .battery {
            HistoryDashboardView.LabeledField(title: L10n.text("Promised capacity (%)"), text: $threshold)
        }
        Toggle(L10n.text("I checked these terms against my contract"), isOn: $verified)
            .toggleStyle(.checkbox)
        Button(L10n.text("Add warranty limit")) { add() }
            .buttonStyle(.hisSecondary)
            .disabled(Int(months) == nil && OwnershipInput.km(limit, unit: unit) == nil)
            .task(id: context.vin) { reload() }
    }

    private func title(_ component: WarrantyTerm.Component) -> String {
        switch component {
        case .vehicle: return L10n.text("Whole car")
        case .battery: return L10n.text("Traction battery")
        case .drivetrain: return L10n.text("Drivetrain")
        case .corrosion: return L10n.text("Corrosion")
        case .other: return L10n.text("Other")
        }
    }

    @ViewBuilder
    private func row(_ term: WarrantyTerm) -> some View {
        HStack {
            Text(title(term.component)).hisType(.caption, weight: .semibold)
            Spacer()
            Button(L10n.text("Delete"), role: .destructive) {
                history.database.deleteOwnershipRecord(kind: .warranty, id: term.id, vin: context.vin)
                reload()
            }
            .buttonStyle(.pressable)
            .accessibilityLabel(L10n.format("Delete warranty limit %@", title(term.component)))
        }
        if let deadline = term.deadline(latest: context.latest, kmPerDay: context.kmPerDay) {
            KVRow(deadline.limit == .time ? L10n.text("Ends by time") : L10n.text("Distance reached around"),
                  Format.shortDate(date: deadline.date), valueWarning: deadline.date < Date().addingTimeInterval(90 * 86_400))
        }
        Text(term.verified ? L10n.text("You checked this against your contract.")
                           : L10n.text("Your own record. Coverage is not confirmed."))
            .ownershipNote()
        if let margin = term.healthMarginPercent(estimatedHealth: context.estimatedHealth),
           let health = context.estimatedHealth, let promised = term.capacityThresholdPercent {
            KVRow(L10n.text("Estimated health"), L10n.format("%@ against %@ promised",
                Format.percent(health, decimals: 1), Format.percent(promised, decimals: 0)),
                  valueWarning: margin < 0)
            Text(L10n.text("Hisingen estimates health itself. Only the maker's own test decides a claim."))
                .ownershipNote()
        } else if term.component == .battery, term.capacityThresholdPercent != nil, !term.verified {
            Text(L10n.text("Check the terms against your contract to compare them with the health estimate."))
                .ownershipNote()
        }
    }

    private func add() {
        let term = WarrantyTerm(
            component: component, start: start, months: Int(months),
            odometerLimitKm: OwnershipInput.km(limit, unit: unit),
            capacityThresholdPercent: component == .battery
                ? OwnershipInput.number(threshold).flatMap { (1...100).contains($0) ? $0 : nil } : nil,
            verified: verified)
        history.database.saveOwnershipRecord(term, kind: .warranty, id: term.id, vin: context.vin)
        months = ""; limit = ""; threshold = ""; verified = false
        reload()
    }

    private func reload() {
        terms = history.database.ownershipRecords(WarrantyTerm.self, kind: .warranty, vin: context.vin)
    }
}

struct ServiceVisitView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var items: [ServiceVisit.Item] = []
    @State private var selected: Set<String> = []
    @State private var includesOdometer = true
    @State private var exportError: String?

    private var lines: [String] {
        ServiceVisit.lines(items: items, selected: selected,
                           odometer: includesOdometer ? context.latest.map {
                               Format.distance(km: $0.km, decimals: 0, unit: preferences.distanceUnit)
                           } : nil,
                           date: Format.shortDate(date: Date()))
    }

    var body: some View {
        Toggle(L10n.text("Include the odometer reading"), isOn: $includesOdometer)
            .toggleStyle(.checkbox)
        ForEach(items) { item in
            Toggle(item.text, isOn: Binding(
                get: { selected.contains(item.id) },
                set: { if $0 { selected.insert(item.id) } else { selected.remove(item.id) } }))
                .toggleStyle(.checkbox)
        }
        if items.isEmpty {
            Text(L10n.text("No warnings or maintenance entries yet.")).ownershipNote()
        }
        Text(L10n.text("Preview")).hisType(.caption, weight: .semibold)
        Text(lines.joined(separator: "\n")).ownershipNote().textSelection(.enabled)
        Text(L10n.text("The PDF contains exactly these lines. It has no location and no VIN."))
            .ownershipNote()
        if let exportError {
            Text(exportError).hisType(.micro).foregroundStyle(HisingenTheme.semanticCritical)
        }
        Button(L10n.text("Save PDF")) { export() }
            .buttonStyle(.hisSecondary)
            .disabled(selected.isEmpty)
            .task(id: context.vin) { reload() }
    }

    private func reload() {
        let warnings = history.database.history.recentWarningEvents(for: context.vin, limit: 100).map { event in
            ServiceVisit.Item(id: "w\(event.id)", text: L10n.format("Warning: %@, first seen %@, %@",
                event.warning.displayName, Format.shortDate(date: event.firstSeen),
                event.clearedAt.map { L10n.format("cleared %@", Format.shortDate(date: $0)) }
                    ?? L10n.text("still active")))
        }
        let maintenance = history.maintenanceEntries(for: context.vin).map { entry in
            ServiceVisit.Item(id: "m\(entry.id)", text: ServiceVisit.maintenanceText(
                entry, date: Format.shortDate(date: entry.date), unit: preferences.distanceUnit))
        }
        items = warnings + maintenance
        selected = []
    }

    private func export() {
        exportError = nil
        FileExport.save(ServiceVisit.pdf(lines), type: .pdf, filename: "Hisingen-service-visit.pdf") { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }
}

/// The service visit sheet: only what the reader selected, with no location and no VIN.
enum ServiceVisit {
    struct Item: Identifiable, Equatable {
        let id: String
        let text: String
    }

    static func maintenanceText(_ entry: MaintenanceEntry, date: String, unit: DistanceUnit) -> String {
        var parts = [date, entry.title]
        if let odometer = entry.odometerKm {
            parts.append(Format.distance(km: Double(odometer), decimals: 0, unit: unit))
        }
        if let notes = entry.notes, !notes.isEmpty { parts.append(notes) }
        return parts.joined(separator: " · ")
    }

    static func lines(items: [Item], selected: Set<String>, odometer: String?, date: String) -> [String] {
        var lines = [L10n.format("Service visit, prepared %@", date)]
        if let odometer { lines.append(L10n.format("Odometer: %@", odometer)) }
        return lines + items.filter { selected.contains($0.id) }.map(\.text)
    }

    @MainActor
    static func pdf(_ lines: [String]) -> Data {
        let view = NSTextView(frame: NSRect(x: 0, y: 0, width: 500, height: 10))
        view.string = lines.joined(separator: "\n\n")
        view.font = NSFont(name: "HelveticaNeue", size: 11)
        view.textColor = .black
        view.backgroundColor = .white
        view.sizeToFit()
        return view.dataWithPDF(inside: view.bounds)
    }
}
