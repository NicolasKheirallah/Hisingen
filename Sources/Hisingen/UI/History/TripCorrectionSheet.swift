import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Splits an inferred trip at one of its readings, joins it with a neighbour, or undoes either.
@MainActor
struct TripCorrectionSheet: View {
    let history: HistoryWorkspace
    let trip: TripHistoryEntry
    let unit: DistanceUnit
    let hidden: Set<String>
    let onChange: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var inferred: VehicleHistoryLedger.InferredTrips?
    @State private var purposes: [String: TripPurpose] = [:]
    @State private var cut: Date?
    @State private var failed = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Split or Join")).hisType(.heading, weight: .semibold)
            note(summary(trip))
            if let inferred {
                if let mark = inferred.corrected.marks[trip.id] { correction(mark) }
                splitSection(inferred)
                joinSection(inferred)
            } else {
                ProgressView().controlSize(.small)
            }
            if failed {
                Text(L10n.text("The entry could not be saved."))
                    .hisType(.micro, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
            }
            note(L10n.text("Notes and classifications follow the corrected trips, and you can undo a correction."))
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
            }
        }
        .padding(16)
        .frame(width: 380)
        .task {
            let loaded = await history.inferredTrips(for: trip.vin, since: nil)
            purposes = history.tripPurposes(for: trip.vin)
            cut = TripCorrection.splitPoints(of: trip, records: loaded.records).max { $0.pause < $1.pause }?.at
            inferred = loaded
        }
    }

    @ViewBuilder
    private func correction(_ mark: TripCorrection.Mark) -> some View {
        note(mark.kind == .split ? L10n.text("You split this trip.") : L10n.text("You joined this trip."))
        ForEach(mark.gaps, id: \.start) { gap in
            note(Self.describe(gap, unit: unit))
        }
        Button(mark.kind == .split ? L10n.text("Undo Split") : L10n.text("Undo Join")) {
            finish(history.removeTripCorrection(id: mark.correctionID, vin: trip.vin))
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
    }

    @ViewBuilder
    private func splitSection(_ inferred: VehicleHistoryLedger.InferredTrips) -> some View {
        let points = TripCorrection.splitPoints(of: trip, records: inferred.records)
        Divider().opacity(HisingenTheme.dividerOpacity)
        if points.isEmpty {
            note(L10n.text("There is no recorded reading inside this trip to split it at."))
        } else {
            Picker(L10n.text("Split at"), selection: $cut) {
                ForEach(points) { point in
                    Text(L10n.format("%@ · %@ before · %d min until the next reading",
                                     Format.dateTimeFormatter.string(from: point.at),
                                     distance(point.distanceBeforeKm), Int(point.pause / 60)))
                        .tag(Optional(point.at))
                }
            }
            Button(L10n.text("Split Trip")) {
                guard let cut else { return }
                finish(history.addTripCorrection(kind: .split, from: cut, to: cut, vin: trip.vin))
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
            .disabled(cut == nil)
        }
    }

    @ViewBuilder
    private func joinSection(_ inferred: VehicleHistoryLedger.InferredTrips) -> some View {
        let ascending = Array(inferred.corrected.trips.reversed())
        if let index = ascending.firstIndex(where: { $0.id == trip.id }) {
            Divider().opacity(HisingenTheme.dividerOpacity)
            if index > 0, !hidden.contains(ascending[index - 1].id) {
                neighbour(L10n.text("Join with Previous Trip"), ascending[index - 1],
                          first: ascending[index - 1], second: trip)
            }
            if index + 1 < ascending.count, !hidden.contains(ascending[index + 1].id) {
                neighbour(L10n.text("Join with Next Trip"), ascending[index + 1],
                          first: trip, second: ascending[index + 1])
            }
        }
    }

    @ViewBuilder
    private func neighbour(_ title: String, _ other: TripHistoryEntry,
                           first: TripHistoryEntry, second: TripHistoryEntry) -> some View {
        note(summary(other))
        note(L10n.format("%@ between the two trips.", Format.shortDuration(
            minutes: max(0, Int(second.startedAt.timeIntervalSince(first.endedAt) / 60)))))
        if let a = purposes[first.id], let b = purposes[second.id], a != b {
            note(L10n.text("They are classified differently, so the joined trip is left unclassified."))
        }
        Button(title) {
            finish(history.addTripCorrection(kind: .join, from: first.startedAt, to: second.startedAt, vin: trip.vin))
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
    }

    static func describe(_ gap: TripCorrection.Gap, unit: DistanceUnit) -> String {
        var text = L10n.format("No trip was recorded from %@ to %@.",
                               Format.dateTimeFormatter.string(from: gap.start),
                               Format.dateTimeFormatter.string(from: gap.end))
        if let km = gap.unrecordedKm {
            text += " " + L10n.format("The odometer moved %@ in between, which is not counted.",
                                      Format.distance(km: km, decimals: 1, unit: unit))
        }
        return text
    }

    private func distance(_ km: Double) -> String { Format.distance(km: km, decimals: 1, unit: unit) }

    private func summary(_ trip: TripHistoryEntry) -> String {
        L10n.format("%@ · %@", Format.dateTimeFormatter.string(from: trip.startedAt), distance(trip.distanceKm))
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func finish(_ succeeded: Bool) {
        failed = !succeeded
        guard succeeded else { return }
        onChange()
        dismiss()
    }
}
