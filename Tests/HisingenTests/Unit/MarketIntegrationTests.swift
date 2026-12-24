import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

private let stockholm = GridTariffRegion.sweden.calendar

private func day(_ year: Int, _ month: Int, _ day: Int, hour: Int = 12) -> Date {
    stockholm.date(from: DateComponents(year: year, month: month, day: day, hour: hour))!
}

struct PriceZoneTests {
    @Test func everyDayAheadZoneHasItsOwnAreaCodeAndClock() {
        let zones = EuropeanSpotZone.allCases.filter { !$0.isOctopusAgile }
        #expect(zones.allSatisfy { $0.eic.count == 16 })
        #expect(Set(zones.map(\.eic)).count == zones.count)
        #expect(EuropeanSpotZone.allCases.allSatisfy { $0.calendar.timeZone.identifier.hasPrefix("Europe/") })
        #expect(EuropeanSpotZone.pl.eic == "10YPL-AREA-----S")
    }

    @Test func agileAsksForOneRegionWithoutAKey() throws {
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let url = try #require(OctopusAgileRates.url(zone: .gbC, from: start, to: start.addingTimeInterval(86_400)))
        #expect(url.host == "api.octopus.energy")
        #expect(url.path.hasSuffix("/E-1R-AGILE-24-10-01-C/standard-unit-rates"))
        #expect(url.query?.contains("period_from=2027-01-15T08:00:00Z") == true)
        #expect(url.query?.contains("key") == false)
        #expect(OctopusAgileRates.url(zone: .no1, from: start, to: start.addingTimeInterval(60)) == nil)
    }

    private func body(slots: Int, next: String = "null") -> Data {
        let format = ISO8601DateFormatter()
        // 2026-10-24T23:00:00Z is the start of the London day on which the clocks go back.
        let start = format.date(from: "2026-10-24T23:00:00Z")!
        let rows = (0..<slots).reversed().map { index in
            let from = start.addingTimeInterval(Double(index) * 1_800)
            return #"{"value_exc_vat":10,"value_inc_vat":\#(index == 0 ? -2.0 : 21.0),"valid_from":"\#(format.string(from: from))","valid_to":"\#(format.string(from: from.addingTimeInterval(1_800)))"}"#
        }
        return Data(#"{"count":\#(slots),"next":\#(next),"results":[\#(rows.joined(separator: ","))]}"#.utf8)
    }

    @Test func agileRatesBecomePoundsAndKeepTheLongDay() throws {
        let prices = try #require(OctopusAgileRates.parse(body(slots: 50)))
        #expect(prices.currency == "GBP")
        #expect(prices.points.count == 50)
        #expect(prices.points.first?.sekPerKwh == -0.02)
        #expect(prices.points.last?.sekPerKwh == 0.21)
        let london = EuropeanSpotZone.gbA.calendar
        let first = try #require(prices.points.first?.startDate)
        #expect(london.dateInterval(of: .day, for: first)?.duration == TimeInterval(25 * 3_600))
        #expect(prices.points.last?.endDate == london.dateInterval(of: .day, for: first)?.end)
    }

    @Test func agileRejectsAPartialOrEmptyAnswer() {
        #expect(OctopusAgileRates.parse(body(slots: 4, next: "\"https://example.invalid/2\"")) == nil)
        #expect(OctopusAgileRates.parse(body(slots: 0)) == nil)
        #expect(OctopusAgileRates.parse(Data("{}".utf8)) == nil)
    }
}

struct GoteborgTariffTests {
    @Test func houseListsFollowTheYearAndKeepEarlierDays() {
        let old = GridTariff.goteborg(.goteborgHouse, on: day(2026, 12, 23))
        #expect(old.priceYear == 2026 && old.fixedKrPerYear == 2_460)
        #expect(old.capacityPeak?.ratePerKw == 49 && old.earlierRates == nil)
        let new = GridTariff.goteborg(.goteborgHouse, on: day(2027, 1, 2))
        #expect(new.priceYear == 2027 && new.fixedKrPerYear == 2_580)
        #expect(new.feePerKwh(at: day(2027, 1, 2)) == 0.245)
        #expect(new.feePerKwh(at: day(2026, 12, 31)) == 0.23)
        #expect(new.capacityPeak(on: day(2026, 12, 31))?.ratePerKw == 49)
        #expect(new.capacityPeak(on: day(2027, 1, 2))?.ratePerKw == 53)
    }

    @Test func powerFeeAveragesThreeDays() throws {
        let peak = try #require(GridTariff.goteborg(.goteborgHouse, on: day(2026, 12, 1)).capacityPeak)
        let hours = [(day(2026, 12, 1, hour: 2), 5.0), (day(2026, 12, 1, hour: 18), 4.9),
                     (day(2026, 12, 2), 4.0), (day(2026, 12, 3), 3.0), (day(2026, 12, 4), 1.0)]
        #expect(peak.monthlyCost(hourlyPeaksKw: hours.map { (date: $0.0, kw: $0.1) }, calendar: stockholm) == 196)
    }

    @Test func apartmentHasNoPowerFeeAndStoredPresetsMoveToTheNewList() {
        let flat = GridTariff.goteborg(.goteborgApartment, on: day(2027, 3, 1))
        #expect(flat.capacityPeak == nil && flat.capacityPeakHistory == nil)
        #expect(flat.peakOrePerKwh == 41 && flat.fixedKrPerYear == 1_680)
        var stored = GridTariff.goteborg(.goteborgHouse, on: day(2026, 6, 1))
        #expect(stored.refreshedGoteborgPreset(on: day(2026, 12, 31)) == stored)
        stored.fixedKrPerYear = 3_000
        let refreshed = stored.refreshedGoteborgPreset(on: day(2027, 1, 1))
        #expect(refreshed.priceYear == 2027 && refreshed.fixedKrPerYear == 3_000)
    }

    @Test func presetIsSwedishAndNamesItsOperator() {
        let tariff = GridTariff.goteborg(.goteborgHouse, on: day(2026, 12, 1))
        #expect(tariff.isPreset)
        #expect(tariff.belongsToGridCompany("Göteborg Energi Nät AB"))
        #expect(!tariff.belongsToGridCompany("Ellevio AB"))
        let moved = tariff.moved(to: .norway)
        #expect(moved.kind == .custom && moved.peakOrePerKwh == 0 && moved.capacityPeak == nil)
    }
}

struct MileageRatePresetTests {
    private func rates(_ day: String, _ country: MileageRatePreset.Country) -> [Double] {
        MileageRatePreset.inForce(on: day).filter { $0.country == country && $0.vehicle == .ownCar }.map(\.rate)
    }

    @Test func eachPeriodHasOnePublishedRate() {
        #expect(rates("2026-06-01", .sweden) == [2.5])
        #expect(rates("2026-04-05", .unitedKingdom) == [0.45])
        #expect(rates("2026-04-06", .unitedKingdom) == [0.55])
        #expect(rates("2027-02-01", .finland) == [0.58])
        #expect(rates("2027-02-01", .norway).isEmpty)
        #expect(Set(MileageRatePreset.all.map(\.id)).count == MileageRatePreset.all.count)
        #expect(MileageRatePreset.all.allSatisfy { $0.source.scheme == "https" && $0.from < $0.through })
    }

    @Test func aMileRateShowsPerMileAndConvertsToKilometres() throws {
        let british = try #require(MileageRatePreset.inForce(on: "2026-05-01").first { $0.country == .unitedKingdom })
        #expect(abs(british.rate(per: .miles) - 0.55) < 1e-9)
        #expect(abs(british.ratePerKm - 0.55 / 1.609344) < 1e-4)
    }
}

struct EvccTests {
    private let point = #"{"title":"Carport","connected":true,"charging":true,"chargePower":1380,"chargedEnergy":7200,"vehicleSoc":0,"mode":"smart"}"#

    @Test func readsTheFirstLoadpointWrappedOrNot() throws {
        for body in [#"{"result":{"loadpoints":[\#(point)]}}"#, #"{"loadpoints":[\#(point)],"version":"x"}"#] {
            let read = try #require(EvccLoadpoint.first(in: Data(body.utf8)))
            #expect(read.title == "Carport" && read.charging && read.chargePowerW == 1_380)
            #expect(read.chargedEnergyWh == 7_200 && read.vehicleSoc == nil)
        }
        #expect(EvccLoadpoint.first(in: Data(#"{"loadpoints":[]}"#.utf8)) == nil)
    }

    @Test func onlyALocalAddressIsRead() {
        #expect((try? EvccClient.stateURL("evcc.local:7070").get())?.absoluteString == "http://evcc.local:7070/api/state")
        #expect(EvccClient.stateURL("evcc.example.com") == .failure(.notLocal))
        #expect(EvccClient.stateURL("") == .failure(.address))
    }

    @Test func theRequestIsAGetAndASignInAnswerIsReported() async {
        let client = EvccClient(transport: { request in
            #expect(request.httpMethod == "GET" && request.httpBody == nil)
            return (Data(), HTTPURLResponse(url: request.url!, statusCode: 401, httpVersion: nil, headerFields: nil)!)
        })
        #expect(await client.loadpoint(address: "192.168.1.5:7070") == .failure(.signInRequired))
    }
}
