import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Tolls, congestion charges and parking on one trip, each entered once in the currency paid.
struct TripExtrasRow: View {
    let history: HistoryWorkspace
    let vin: String
    let tripID: String
    let tripDate: Date
    var onChange: () -> Void = {}

    @State private var extras: [TripExtra] = []
    @State private var adding = false
    @State private var kind: TripExtraKind = .toll
    @State private var amount = ""
    @State private var currency = ""
    @State private var saveFailed = false

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            ForEach(extras) { extra in
                HStack(spacing: 8) {
                    Text(extra.kind.title).hisType(.micro).foregroundStyle(.secondary)
                    Spacer(minLength: 6)
                    Text(extra.formatted).hisType(.caption, weight: .medium).monospacedDigit()
                    Button {
                        saveFailed = !history.database.deleteTripExtra(extra)
                        reload()
                        onChange()
                    } label: {
                        Image(systemName: "xmark.circle")
                    }
                    .buttonStyle(.pressable)
                    .accessibilityLabel(L10n.format("Remove %@", extra.kind.title))
                }
            }
            Button {
                currency = extras.last?.currencyCode ?? Locale.current.currency?.identifier ?? ""
                adding = true
            } label: {
                Label(L10n.text("Add toll or parking"), systemImage: "plus").hisType(.micro)
            }
            .buttonStyle(.pressable)
            .popover(isPresented: $adding) { form }
            if saveFailed {
                Text(L10n.text("The entry could not be saved."))
                    .hisType(.micro).foregroundStyle(HisingenTheme.semanticWarning)
            }
        }
        .task(id: tripID) { reload() }
    }

    private var parsed: (amount: Double, currency: String)? {
        guard let value = LoggedTripValidation.parse(amount), value > 0,
              let code = TripExtra.normalizedCurrency(currency) else { return nil }
        return (value, code)
    }

    private var form: some View {
        VStack(alignment: .leading, spacing: 10) {
            Picker(L10n.text("Type"), selection: $kind) {
                ForEach(TripExtraKind.allCases) { Text($0.title).tag($0) }
            }
            HistoryDashboardView.LabeledField(title: L10n.text("Amount"), text: $amount)
            HistoryDashboardView.LabeledField(title: L10n.text("Currency code, such as SEK"), text: $currency)
            if extras.contains(where: { $0.kind == kind }) {
                Text(L10n.text("Saving replaces the amount already on this trip."))
                    .hisType(.micro).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { adding = false }
                Button(L10n.text("Save")) { save() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(parsed == nil)
            }
        }
        .padding(12)
        .frame(width: 280)
    }

    private func save() {
        guard let parsed else { return }
        saveFailed = !history.database.saveTripExtra(TripExtra(
            vin: vin, tripID: tripID, tripDate: tripDate, kind: kind,
            amount: parsed.amount, currencyCode: parsed.currency))
        adding = false
        amount = ""
        reload()
        onChange()
    }

    private func reload() {
        extras = history.database.tripExtras(for: vin).filter { $0.tripID == tripID }
    }
}
