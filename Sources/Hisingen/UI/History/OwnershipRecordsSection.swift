import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What the ownership records are worked out from, read once when the section opens.
struct OwnershipContext: Sendable {
    var vin = ""
    var latest: OdometerReading?
    var kmPerDay: Double?
    var trips: [TripHistoryEntry] = []
    var estimatedHealth: Double?

    static func load(history: HistoryWorkspace, vin: String) async -> OwnershipContext {
        let records = await history.recentTelemetry(for: vin)
        var context = OwnershipContext(vin: vin)
        let readings = records.compactMap { record in
            record.odometerKm.map { OdometerReading(date: record.timestamp, km: $0) }
        }.sorted { $0.date < $1.date }
        context.latest = readings.last
        if let first = readings.first, let last = readings.last {
            let days = last.date.timeIntervalSince(first.date) / 86_400
            if days >= 1, last.km > first.km { context.kmPerDay = (last.km - first.km) / days }
        }
        context.trips = await history.tripHistory(vin: vin)
        context.estimatedHealth = history.database.history.batteryHealthHistory(for: vin, limit: 1).first?.stateOfHealthPct
        return context
    }
}

/// Lease, tyres, warranty, claims and the other records the reader keeps about one car.
struct OwnershipRecordsSection: View {
    let history: HistoryWorkspace
    let vin: String

    @State private var context = OwnershipContext()

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Ownership records")).hisType(.caption, weight: .semibold)
                .accessibilityAddTraits(.isHeader)
            group(L10n.text("Lease mileage")) { LeaseRecordView(history: history, context: context) }
            group(L10n.text("Tyre sets")) { TyreSetsView(history: history, context: context) }
            group(L10n.text("Warranty")) { WarrantyView(history: history, context: context) }
            group(L10n.text("Mileage claims")) { MileageClaimsView(history: history, context: context) }
            group(L10n.text("Business suggestions")) { PurposeSuggestionsView(history: history, context: context) }
            group(L10n.text("Service visit")) { ServiceVisitView(history: history, context: context) }
            group(L10n.text("Energy per trip")) { TripEnergyView(history: history, context: context) }
            group(L10n.text("Range estimate errors")) { RangeAccuracyView(history: history, context: context) }
        }
        .task(id: vin) { context = await OwnershipContext.load(history: history, vin: vin) }
    }

    private func group(_ title: String, @ViewBuilder content: @escaping () -> some View) -> some View {
        DisclosureGroup(title) {
            VStack(alignment: .leading, spacing: 8, content: content)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.vertical, 4)
        }
        .hisType(.caption)
    }
}

extension View {
    /// The small secondary text used under ownership figures.
    func ownershipNote() -> some View {
        hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}

/// A distance typed in the reader's unit, stored in kilometres.
enum OwnershipInput {
    static func number(_ text: String) -> Double? { LoggedTripValidation.parse(text) }

    static func km(_ text: String, unit: DistanceUnit) -> Double? {
        number(text).flatMap { $0 >= 0 ? $0 / unit.convert(km: 1.0) : nil }
    }

    static func text(km: Double?, unit: DistanceUnit) -> String {
        km.map { Format.number(unit.convert(km: $0), decimals: 0) } ?? ""
    }
}
