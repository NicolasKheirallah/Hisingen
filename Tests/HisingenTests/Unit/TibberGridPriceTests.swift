import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

@Suite struct TibberGridPriceTests {
    @Test func rowsReadSupplierAndGridParts() {
        let page: [String: Any] = ["currency": "SEK", "data": [[
            "time": "2026-12-23T00:00:00+01:00",
            "consumption": ["price": 1.941625, "thirdPartyPrice": 0.895, "vatPercent": 25.0]
        ]]]
        let rows = TibberDataClient.rows(page)
        #expect(rows.count == 1)
        #expect(rows.first?.price == 1.941625)
        #expect(rows.first?.thirdParty == 0.895)
    }

    @Test func gridFigureReplacesTariffInTheSessionSeries() {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let end = start.addingTimeInterval(900)
        var slot = HomePricePoint(start: start, end: end, pricePerKwh: 2)
        let tariff = GridTariff.flat(orePerKwh: 44.5)
        let plain = SessionPriceSeries.tibber([slot], gridTariff: tariff, from: start, to: end)
        slot.gridPerKwh = 0.9
        let grid = SessionPriceSeries.tibber([slot], gridTariff: tariff, from: start, to: end)
        #expect(abs((plain?.slots.first?.pricePerKwh ?? 0) - 2.445) < 1e-9)
        #expect(abs((grid?.slots.first?.pricePerKwh ?? 0) - 2.9) < 1e-9)
    }

    @Test func onlyThisSignInIsAccepted() {
        #expect(TibberSignIn.answer(to: "GET /tibber/callback?code=abc&state=s HTTP/1.1\r\n", state: "other") == nil)
        let answer = TibberSignIn.answer(to: "GET /tibber/callback?code=abc&state=s HTTP/1.1\r\n", state: "s")
        #expect((try? answer?.get()) == "abc")
    }
}
