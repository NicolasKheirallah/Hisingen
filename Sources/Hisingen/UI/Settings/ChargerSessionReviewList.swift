import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Charger sessions that could not be matched to a car. The owner picks the car or a guest, and
/// can undo the choice.
@MainActor
struct ChargerSessionReviewList: View {
    @ObservedObject var model: HomeChargingModel
    let vins: [String]
    let vehicleTitle: (String) -> String

    @State private var reviews: [HomeChargingModel.SessionReview] = []
    @State private var showsSettled = false

    private var open: [HomeChargingModel.SessionReview] { reviews.filter { !$0.isSettled } }
    private var settled: [HomeChargingModel.SessionReview] { reviews.filter(\.isSettled) }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            if !open.isEmpty {
                Text(L10n.text("Sessions Without a Car")).hisType(.subhead).foregroundStyle(HisingenTheme.ink)
                    .accessibilityAddTraits(.isHeader)
                Text(L10n.text("Choose the car that charged, or Guest to keep the session out of every car’s history."))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
                ForEach(open) { row($0) }
            }
            if !settled.isEmpty {
                DisclosureGroup(isExpanded: $showsSettled) {
                    VStack(alignment: .leading, spacing: 10) { ForEach(settled) { row($0) } }.padding(.top, 6)
                } label: {
                    Text(L10n.text("Sessions You Assigned")).hisType(.body)
                }
                .disclosureGroupStyle(WholeRowDisclosureStyle())
            }
        }
        .task(id: model.historyRevision) { reviews = await model.sessionsForReview() }
    }

    private func row(_ review: HomeChargingModel.SessionReview) -> some View {
        HStack(alignment: .top, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                Text(Self.title(review.session)).hisType(.label)
                if review.isSettled {
                    caption(review.session.vin.isEmpty ? L10n.text("Guest") : vehicleTitle(review.session.vin))
                } else if review.overlaps.isEmpty {
                    caption(L10n.text("No car reported charging at this time."))
                } else {
                    ForEach(review.overlaps, id: \.id) { car in
                        caption(L10n.format("%@ charged %@", vehicleTitle(car.vin), Self.span(car.start, car.end)))
                    }
                }
            }
            .accessibilityElement(children: .combine)
            Spacer(minLength: 8)
            if review.isSettled {
                Button(L10n.text("Undo")) { model.undoSettledSession(review.id) }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.format("Undo choice for %@", Self.title(review.session)))
            } else {
                SettingsMenu(L10n.text("Choose"), name: L10n.format("Choose car for %@", Self.title(review.session))) {
                    ForEach(vins, id: \.self) { vin in
                        Button(vehicleTitle(vin)) { model.settleSession(review.id, vin: vin) }
                    }
                    Divider()
                    Button(L10n.text("Guest")) { model.settleSession(review.id, vin: nil) }
                }
            }
        }
    }

    private func caption(_ text: String) -> some View {
        Text(text).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    static func title(_ session: HistoricalChargingSession) -> String {
        let end = session.wallbox?.endedAt ?? session.endedAt ?? session.startedAt
        return "\(span(session.wallbox?.startedAt ?? session.startedAt, end)) · \(Format.energyKwh(session.wallbox?.energyKwh ?? 0))"
    }

    static func span(_ start: Date, _ end: Date) -> String {
        "\(Format.dateTimeFormatter.string(from: start))–\(Format.shortTime(date: end))"
    }
}
