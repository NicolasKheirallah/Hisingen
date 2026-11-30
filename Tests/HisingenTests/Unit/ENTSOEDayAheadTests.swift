import Foundation
import Testing
@testable import Hisingen

struct ENTSOEDayAheadTests {
    @Test
    func expandsBlockPricesAndPreservesNegativeValuesAndCurrency() throws {
        let prices = try #require(ENTSOEDayAheadXML.parse(xml(), matching: EuropeanSpotZone.no2.eic))
        #expect(prices.currency == "EUR")
        #expect(prices.points.map(\.sekPerKwh) == [-0.025, -0.025, 0.050, 0.050])
        #expect(prices.points.allSatisfy { $0.endDate.timeIntervalSince($0.startDate) == 900 })
        #expect(prices.points[0].startDate == ISO8601DateFormatter().date(from: "2026-10-25T01:00:00Z"))
    }

    @Test
    func fixedSizeCurveDoesNotFillMissingPrices() throws {
        let prices = try #require(ENTSOEDayAheadXML.parse(xml(curve: "A01"), matching: EuropeanSpotZone.no2.eic))
        #expect(prices.points.map(\.sekPerKwh) == [-0.025, 0.050])
        #expect(prices.points[0].endDate < prices.points[1].startDate)
    }

    @Test
    func rejectsWrongMarketUnknownCurrencyAndXmlDeclarationsWithEntities() {
        #expect(ENTSOEDayAheadXML.parse(xml(), matching: EuropeanSpotZone.no1.eic) == nil)
        #expect(ENTSOEDayAheadXML.parse(xml(currency: "UNKNOWN"), matching: EuropeanSpotZone.no2.eic) == nil)
        #expect(ENTSOEDayAheadXML.parse(Data("<!DOCTYPE p [<!ENTITY label 'EUR'>]><p/>".utf8),
                                       matching: EuropeanSpotZone.no2.eic) == nil)
    }

    @Test @MainActor
    func configuringEuropeanSpotEnablesThePlannerReadoutWithoutArmingAutomation() {
        let scoped = ScopedPreferences(label: "entsoe-planner")
        let preferences = scoped.store
        #expect(!preferences.features.contains(.smartChargingPlanner))
        preferences.europeanSpotZone = .no2
        #expect(preferences.canConfigureChargingPlanner)
        #expect(!preferences.chargingPlannerReadoutAvailable)

        var selection = preferences.features
        selection.set(.smartChargingPlanner, enabled: true)
        preferences.features = selection
        #expect(preferences.marketCountry == .other)
        #expect(preferences.advisorySpotZone == .no2)
        #expect(preferences.chargingPlannerReadoutAvailable)
        #expect(!preferences.smartChargingPlannerAvailable)
        #expect(!preferences.hasPriceSource)

        preferences.europeanSpotZone = nil
        #expect(preferences.marketCountry == .other)
        #expect(!preferences.canConfigureChargingPlanner)
        #expect(!preferences.chargingPlannerReadoutAvailable)

        preferences.marketCountry = .sweden
        preferences.europeanSpotZone = .no2
        #expect(preferences.advisorySpotZone == nil)
        #expect(preferences.smartChargingPlannerAvailable)
    }

    private func xml(curve: String = "A03", currency: String = "EUR") -> Data {
        Data("""
            <Publication_MarketDocument xmlns="urn:iec62325.351:tc57wg16:451-3:publicationdocument:7:3">
              <type>A44</type>
              <TimeSeries>
                <in_Domain.mRID>10YNO-2--------T</in_Domain.mRID>
                <out_Domain.mRID>10YNO-2--------T</out_Domain.mRID>
                <currency_Unit.name>\(currency)</currency_Unit.name>
                <price_Measure_Unit.name>MWH</price_Measure_Unit.name>
                <curveType>\(curve)</curveType>
                <Period>
                  <timeInterval><start>2026-10-25T01:00Z</start><end>2026-10-25T02:00Z</end></timeInterval>
                  <resolution>PT15M</resolution>
                  <Point><position>1</position><price.amount>-25.0</price.amount></Point>
                  <Point><position>3</position><price.amount>50.0</price.amount></Point>
                </Period>
              </TimeSeries>
            </Publication_MarketDocument>
            """.utf8)
    }
}
