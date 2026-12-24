import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – one calendar year: a square per day and the figures people ask for.

extension HistoryDashboardView {
    var shownYear: YearReview? {
        logDerived.years.first { $0.year == reviewYear } ?? logDerived.years.first
    }

    @ViewBuilder
    var yearReviewCard: some View {
        if let review = shownYear {
            HistoryCardSurface {
                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        HistorySectionHeading(symbol: "calendar", title: L10n.format("Your %@ on the road", String(review.year)), color: HisingenTheme.ink)
                        Spacer()
                        Menu(L10n.text("Export…")) {
                            Button("PDF") { saveDocument(yearDocument(review)) }
                            Button(L10n.text("Plain Text")) { showYearText = true }
                        }
                        .menuStyle(.borderlessButton)
                        .fixedSize()
                        .hisType(.label)
                    }
                    if logDerived.years.count > 1 {
                        UnderlineSegments(options: logDerived.years.map { ($0.year, String($0.year)) },
                                          selection: Binding(get: { review.year }, set: { reviewYear = $0 }),
                                          accessibilityLabel: L10n.text("Year"))
                    }
                    YearHeatmap(year: review.year, kmByDay: review.kmByDay, unit: preferences.distanceUnit) { day in
                        customRangeStart = day
                        customRangeEnd = day
                        period = .custom
                        openDay(of: day, otherwise: "trips")
                    }
                    ForEach(yearRows(review), id: \.label) { KVRow($0.label, $0.value) }
                    if let since = snapshot.recordedSince, Calendar.current.component(.year, from: since) == review.year {
                        Text(L10n.format("Recorded since %@.", Format.dateFormatter.string(from: since)))
                            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    }
                }
            }
            .sheet(isPresented: $showYearText) { YearInReviewSheet(history: history, vin: state.identity.vin, year: review.year) }
        }
    }

    func yearRows(_ review: YearReview) -> [(label: String, value: String)] {
        let unit = preferences.distanceUnit
        func on(_ date: Date, _ text: String) -> String { "\(text) · \(Format.shortDate(date: date))" }
        var rows: [(label: String, value: String)] = [
            (L10n.text("Distance"), Format.distance(km: review.distanceKm, decimals: 0, unit: unit, grouped: true)),
            (L10n.text("Trips"), Format.count(review.tripCount)),
            (L10n.text("Time driving"), Format.shortDuration(minutes: Int(review.drivingTime / 60)))
        ]
        if review.sessionCount > 0 {
            rows.append((L10n.text("Energy charged"), Format.energyKwh(review.energyKwh, decimals: 0)))
            rows.append((L10n.text("Charges"), Format.count(review.sessionCount)))
        }
        if let trip = review.longestTrip {
            rows.append((L10n.text("Longest trip"), on(trip.startedAt, Format.distance(km: trip.distanceKm, decimals: 0, unit: unit))))
        }
        if let day = review.busiestDay {
            rows.append((L10n.text("Busiest day"), on(day.day, Format.distance(km: day.km, decimals: 0, unit: unit))))
        }
        if let trip = review.coldestTrip, let celsius = trip.ambientTemperatureCelsius {
            rows.append((L10n.text("Coldest drive"), on(trip.startedAt, Format.temperature(celsius: celsius, unit: preferences.temperatureUnit, decimals: 0))))
        }
        return rows
    }

    private func yearDocument(_ review: YearReview) -> LogDocument {
        LogDocument(title: L10n.format("Your %@ on the road", String(review.year)), details: documentDetails,
                    sections: [.figures(nil, yearRows(review))], footnote: LogDocument.estimateNote,
                    fileName: "Hisingen Year \(review.year)")
    }
}

/// A square per day of a year, darker the further the car went. Four steps, so a day can be read
/// against its neighbours.
struct YearHeatmap: View {
    let year: Int
    let kmByDay: [Date: Double]
    let unit: DistanceUnit
    let open: (Date) -> Void

    private static let gap: CGFloat = 2
    private var calendar: Calendar { .current }

    private struct Cell: Identifiable {
        let id: Date
        let week: Int
        let weekday: Int
        let km: Double
    }

    private var cells: [Cell] {
        guard let start = calendar.date(from: DateComponents(year: year, month: 1, day: 1)),
              let count = calendar.range(of: .day, in: .year, for: start)?.count else { return [] }
        let offset = (calendar.component(.weekday, from: start) - calendar.firstWeekday + 7) % 7
        return (0..<count).compactMap { index in
            guard let day = calendar.date(byAdding: .day, value: index, to: start) else { return nil }
            return Cell(id: day, week: (index + offset) / 7, weekday: (index + offset) % 7, km: kmByDay[day] ?? 0)
        }
    }

    /// The distances that split driven days into four groups of equal size.
    private var steps: [Double] {
        let driven = kmByDay.values.filter { $0 > 0 }.sorted()
        guard !driven.isEmpty else { return [] }
        return [0.25, 0.5, 0.75].map { driven[min(driven.count - 1, Int(Double(driven.count) * $0))] }
    }

    var body: some View {
        let cells = cells
        let steps = steps
        VStack(alignment: .leading, spacing: 6) {
            Canvas { context, size in
                let side = Self.side(for: size.width)
                for cell in cells {
                    let rect = CGRect(x: CGFloat(cell.week) * (side + Self.gap), y: CGFloat(cell.weekday) * (side + Self.gap),
                                      width: side, height: side)
                    context.fill(Path(rect), with: .color(Self.color(cell.km, steps: steps)))
                }
            }
            .aspectRatio(53.0 / 7.0, contentMode: .fit)
            .overlay {
                GeometryReader { geometry in
                    Color.clear.contentShape(Rectangle()).onTapGesture { point in
                        let pitch = Self.side(for: geometry.size.width) + Self.gap
                        let week = Int(point.x / pitch), weekday = Int(point.y / pitch)
                        if let cell = cells.first(where: { $0.week == week && $0.weekday == weekday }), cell.km > 0 { open(cell.id) }
                    }
                }
            }
            .help(L10n.text("Click a day to open it"))
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(L10n.format("Distance per day in %@", String(year)))
            .accessibilityValue(L10n.format("Days with a drive: %@", Format.count(kmByDay.values.count { $0 > 0 })))
            if let low = steps.first, let high = steps.last {
                HStack(spacing: 4) {
                    Text(L10n.text("Less"))
                    ForEach([0, low / 2, low, (low + high) / 2, high], id: \.self) { km in
                        Rectangle().fill(Self.color(km, steps: steps)).frame(width: 9, height: 9)
                    }
                    Text(L10n.format("%@ or more", Format.distance(km: high, decimals: 0, unit: unit)))
                }
                .hisType(.caption).foregroundStyle(HisingenTheme.inkMuted)
                .accessibilityHidden(true)
            }
        }
    }

    private static func side(for width: CGFloat) -> CGFloat { max(2, (width - gap * 52) / 53) }

    private static func color(_ km: Double, steps: [Double]) -> Color {
        guard km > 0 else { return HisingenTheme.hairline }
        let level = steps.count { km >= $0 }
        return HisingenTheme.chartInfo.opacity([0.3, 0.5, 0.75, 1][level])
    }
}
