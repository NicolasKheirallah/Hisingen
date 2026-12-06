import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct HomeChargerSessionCostTests {
    private let start = Date(timeIntervalSince1970: 1_700_000_000)

    private func at(_ minutes: Double) -> Date { start.addingTimeInterval(minutes * 60) }

    private func reading(_ minute: Double, _ state: HomeChargerStatus, _ energy: Double? = nil) -> HomeChargerTelemetry {
        HomeChargerTelemetry(status: HomeChargerReading(value: state, timestamp: at(minute)),
                             sessionEnergyKwh: energy.map { HomeChargerReading(value: $0, timestamp: at(minute)) })
    }

    private func price(_ from: Double, _ to: Double, _ amount: Double) -> HomePricePoint {
        HomePricePoint(start: at(from), end: at(to), pricePerKwh: amount)
    }

    @Test func estimatesSavingsByShiftingOnlyTheMeteredEnergy() throws {
        var tracker = LiveChargingCost()
        tracker.observe(reading(-1, .unplugged), now: at(-1))
        tracker.observe(reading(0, .delayedStart, 0), now: at(0))
        tracker.observe(reading(5, .delayedStart, 0), now: at(5))
        tracker.observe(reading(10, .charging, 0), now: at(10))
        tracker.observe(reading(15, .charging, 1), now: at(15))
        tracker.observe(reading(15, .charging, 1), now: at(15))
        tracker.observe(reading(12, .charging, 4), now: at(15))
        tracker.observe(reading(20, .charging, 2), now: at(20))

        let series = SessionPriceSeries(slots: [price(0, 10, 3), price(10, 20, 1)],
                                        basis: .tibberWithGridFee, currency: "EUR")
        let estimate = try #require(tracker.estimate(prices: series, fixedRate: 5, fixedCurrency: "kr"))
        #expect(estimate.amount == 2)
        #expect(estimate.currency == "€")
        #expect(estimate.coversSession)
        #expect(estimate.savings == 4)
    }

    @Test func unavailablePricesAndMissingMeterHistoryStayPartial() throws {
        var tracker = LiveChargingCost()
        tracker.observe(reading(0, .charging, 4), now: at(0))
        tracker.observe(reading(5, .charging, 5), now: at(5))
        tracker.observe(reading(10, .charging, 6), now: at(10))

        let withoutCurrency = SessionPriceSeries(slots: [price(0, 10, 2)], basis: .tibberWithGridFee)
        #expect(tracker.estimate(prices: withoutCurrency, fixedRate: nil, fixedCurrency: "kr") == nil)

        let partial = SessionPriceSeries(slots: [price(0, 5, 2)], basis: .tibberWithGridFee, currency: "EUR")
        let estimate = try #require(tracker.estimate(prices: partial, fixedRate: 5, fixedCurrency: "kr"))
        #expect(estimate.amount == 2)
        #expect(!estimate.coversSession)
        #expect(estimate.savings == nil)
    }

    @Test func overlappingSlotsCannotCoverAGapOrDoubleCount() {
        var tracker = LiveChargingCost()
        tracker.observe(reading(0, .charging, 0), now: at(0))
        tracker.observe(reading(5, .charging, 1), now: at(5))
        let gapped = SessionPriceSeries(slots: [price(0, 2, 2), price(0, 2, 2), price(3, 5, 2)],
                                       basis: .tibberWithGridFee, currency: "EUR")
        #expect(tracker.estimate(prices: gapped, fixedRate: nil, fixedCurrency: "kr") == nil)

        let overlapped = SessionPriceSeries(slots: [price(0, 3, 2), price(2, 5, 2)],
                                            basis: .tibberWithGridFee, currency: "EUR")
        #expect(tracker.estimate(prices: overlapped, fixedRate: nil, fixedCurrency: "kr")?.amount == 2)
    }

    @Test func aResetOrDisconnectCannotReuseEnergyFromTheEarlierSession() throws {
        var tracker = LiveChargingCost()
        tracker.observe(reading(0, .charging, 0), now: at(0))
        tracker.observe(reading(5, .charging, 1), now: at(5))
        tracker.observe(reading(16, .charging, 3), now: at(16))
        tracker.observe(reading(20, .charging, 4), now: at(20))
        let partial = try #require(tracker.estimate(prices: nil, fixedRate: 2, fixedCurrency: "kr"))
        #expect(partial.amount == 4)
        #expect(!partial.coversSession)

        tracker.observe(reading(25, .charging, 0), now: at(25))
        #expect(tracker.estimate(prices: nil, fixedRate: 2, fixedCurrency: "kr") == nil)
        tracker.observe(reading(30, .charging, 1), now: at(30))
        #expect(tracker.estimate(prices: nil, fixedRate: 2, fixedCurrency: "kr")?.amount == 2)

        tracker.observe(reading(31, .unplugged), now: at(31))
        #expect(tracker.estimate(prices: nil, fixedRate: 2, fixedCurrency: "kr") == nil)
    }

    @Test func cardKeepsTheTickerDistinctFromPartialAndStaleReadings() {
        let pairing = HomeChargingPairing(
            baseURL: "", chargerID: "fixture", chargerName: "Home charger", entities: .init(),
            vin: "VIN", locationID: nil, locationAlias: "Home", source: .nexBlue)
        var input = HomeChargingCardInput(
            pairing: pairing, telemetry: reading(0, .charging), now: at(0), link: .live, lastContact: at(0),
            vehicleName: "Polestar 2", vehicleBatteryPercent: nil, vehicleTargetPercent: nil, vehicleConnection: .connected,
            plan: nil, command: .idle, vehicleFinish: nil, currency: "kr", sessionPeakKw: nil, canEditPlan: false,
            sessionCost: .init(amount: 2, currency: "€", coversSession: true, savings: 4))
        let cost = L10n.format("Estimated session cost %@", Format.currency(2, symbol: "€"))
        let savings = L10n.format("Estimated savings vs. charging immediately %@", Format.currency(4, symbol: "€"))
        let live = HomeChargingCardModel.make(input)
        #expect(live.sessionCostLine == cost)
        #expect(live.sessionSavingsLine == savings)
        #expect(live.accessibilitySummary.contains(cost) && live.accessibilitySummary.contains(savings))

        input.sessionCost = .init(amount: 2, currency: "€", coversSession: false, savings: nil)
        let partial = HomeChargingCardModel.make(input)
        #expect(partial.sessionCostLine == L10n.format("Estimated cost of priced energy %@", Format.currency(2, symbol: "€")))
        #expect(partial.sessionSavingsLine == nil)

        input.now = at(15)
        #expect(HomeChargingCardModel.make(input).sessionCostLine == nil)
    }
}
