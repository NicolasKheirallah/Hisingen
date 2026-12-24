import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Replays the last three months of charging against the prices published at the time.
@MainActor
struct ChargingBackTestView: View {
    let vin: String
    let usableCapacityKwh: Double
    let zone: ElspotZone
    let readyByMinute: Int
    let chargerPowerKw: Double
    var database = VehicleDatabase.shared

    @State private var result: ChargingBackTest?
    @State private var running = false

    var body: some View {
        DisclosureGroup(L10n.text("Back-test the planner")) {
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("Compares your charging from the last 90 days with the cheapest window known when each session started. Spot price only, without fees or VAT. Nothing is sent to the car."))
                    .hisCaptionLeading()
                Button(L10n.text(running ? "Calculating…" : "Run back-test")) { Task { await run() } }
                    .buttonStyle(.hisSecondary)
                    .disabled(running)
                if let result { summary(result) }
            }
            .padding(.top, 4)
        }
        .hisType(.caption)
    }

    @ViewBuilder
    private func summary(_ result: ChargingBackTest) -> some View {
        if result.compared > 0 {
            Text(L10n.format("%d sessions: %@ as charged, %@ as planned.", result.compared,
                             Format.currency(result.actualCost, symbol: "kr"),
                             Format.currency(result.plannedCost, symbol: "kr")))
                .hisCaptionLeading()
        } else {
            Text(L10n.text("No session in this period has enough data to compare."))
                .hisCaptionLeading()
        }
        if let first = result.firstWithoutPrices, let last = result.lastWithoutPrices {
            Text(L10n.format("%d sessions lack prices, between %@ and %@.", result.withoutPrices,
                             first.formatted(date: .abbreviated, time: .omitted),
                             last.formatted(date: .abbreviated, time: .omitted)))
                .hisCaptionLeading()
        }
        if result.tooShort > 0 {
            Text(L10n.format("%d sessions could not fit before your departure time.", result.tooShort))
                .hisCaptionLeading()
        }
        if result.withoutEnergy > 0 {
            Text(L10n.format("%d sessions have no recorded energy.", result.withoutEnergy))
                .hisCaptionLeading()
        }
    }

    private func run() async {
        running = true
        defer { running = false }
        let database = database
        let vin = vin
        let capacity = usableCapacityKwh
        let since = Date().addingTimeInterval(-90 * 86_400)
        let sessions = await Task.detached {
            database.charging.recentChargingSessions(for: vin)
                .map { database.charging.domainSession(from: $0, usableCapacityKwh: capacity) }
                .filter { $0.startDate >= since }
                .map { ChargingBackTest.Session(start: $0.startDate, end: $0.endDate, energyKwh: $0.kwhDelivered) }
        }.value
        let calendar = ElectricityPriceService.stockholmCalendar
        let days = Set(sessions.flatMap { session -> [Date] in
            let day = calendar.startOfDay(for: session.start)
            return [day, calendar.date(byAdding: .day, value: 1, to: day) ?? day]
        }).filter { $0 <= calendar.startOfDay(for: Date()) }
        var prices: [ElectricityPricePoint] = []
        for day in days.sorted() {
            prices = await ElectricityPriceService.shared.historicalPrices(zone: zone, day: day)
        }
        result = ChargingBackTest.run(sessions: sessions, prices: prices, readyByMinute: readyByMinute,
                                      chargerPowerKw: chargerPowerKw, calendar: calendar)
    }
}
