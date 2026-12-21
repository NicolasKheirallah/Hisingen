import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct ENTSOEDayAheadTests {
    @Test
    func europeanPlannerPreservesCurrencyAndNeverFallsThroughToSwedishPrices() async throws {
        let series = try #require(ENTSOEDayAheadXML.parse(xml(), matching: EuropeanSpotZone.no2.eic))
        let provider = PlannerPriceProvider()
        provider.setEuropeanSource { .init(zone: .no2) { series } }
        let prices = await provider.resolve(zone: .se3)
        #expect(prices.origin == .entsoe)
        #expect(prices.currency == "EUR")
        #expect(prices.points == series.points)
        #expect(prices.timeZoneIdentifier == "Europe/Oslo")
        provider.setEuropeanSource { .init(zone: .no2) { nil } }
        #expect(await provider.prices(for: .se3).isEmpty)
    }

    @Test
    func energyCacheSurvivesReopeningAndClearsOnRemoval() throws {
        let directory = URL.temporaryDirectory.appending(path: UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let series = try #require(ENTSOEDayAheadXML.parse(xml(), matching: EuropeanSpotZone.no2.eic))
        EnergyCache("test", directory: directory).write(series)
        func mode(_ url: URL) throws -> Int? {
            try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int
        }
        #expect(try mode(directory) == 0o700)
        #expect(try mode(directory.appending(path: "test.sqlite")) == 0o600)
        let reopened = EnergyCache("test", directory: directory)
        #expect(reopened.read(EuropeanSpotPrices.self)?.points == series.points)
        reopened.clear()
        #expect(reopened.read(EuropeanSpotPrices.self) == nil)
    }

    @Test("A failed refresh keeps the prices that still cover now, and drops them once they end")
    func failedRefreshKeepsCurrentPrices() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [UnavailableENTSOETransport.self]
        let directory = URL.temporaryDirectory.appending(path: UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let disk = EnergyCache("entsoe", directory: directory)
        let prices = try #require(ENTSOEDayAheadXML.parse(xml(), matching: EuropeanSpotZone.no2.eic))
        let start = try #require(prices.points.first?.startDate)
        let end = try #require(prices.points.last?.endDate)
        disk.write(SavedENTSOEPrices(zone: "NO2", loadedAt: start.addingTimeInterval(-3_600), prices: prices))

        let client = ENTSOEDayAheadClient(disk: disk, configuration: configuration)
        let during = start.addingTimeInterval(60)
        #expect(await client.prices(zone: .no2, token: "fixture", now: during)?.points == prices.points)
        // Inside the retry pause the same prices answer without another request.
        #expect(await client.prices(zone: .no2, token: "fixture", now: during.addingTimeInterval(30))?.points == prices.points)
        #expect(await client.fetchedAt(for: .no2) == start.addingTimeInterval(-3_600), "a failure is not a load")
        #expect(await client.prices(zone: .no2, token: "fixture", now: end) == nil)
    }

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

    @Test
    func rejectsSeriesThatMixCurrencies() {
        #expect(ENTSOEDayAheadXML.parse(mixedCurrencyDocument(), matching: EuropeanSpotZone.no2.eic) == nil)
    }

    @Test
    func acceptsTheTwoDayWindowTheClientRequests() throws {
        let prices = try #require(ENTSOEDayAheadXML.parse(hourlyDocument(hours: 48), matching: EuropeanSpotZone.no2.eic))
        #expect(prices.points.count == 48)
        #expect(prices.points.last?.endDate == ISO8601DateFormatter().date(from: "2026-10-27T00:00:00Z"))
    }

    @Test
    func rejectsAPeriodLongerThanTheRequestedWindowInsteadOfDroppingIt() {
        #expect(ENTSOEDayAheadXML.parse(hourlyDocument(hours: 72), matching: EuropeanSpotZone.no2.eic) == nil)
    }

    @Test
    func thePlanCarriesTheSeriesCurrency() throws {
        let prices = try #require(ENTSOEDayAheadXML.parse(xml(), matching: EuropeanSpotZone.no2.eic))
        let now = try #require(ISO8601DateFormatter().date(from: "2026-10-25T01:00:00Z"))
        let plan = try #require(ChargingPlanner.cheapestWindow(
            prices: prices.points, now: now, energyKwh: 1, chargerPowerKw: 1, currency: prices.currency))
        #expect(plan.currency == "EUR")
        #expect(abs(plan.averagePrice - 0.0125) < 0.000001)
        let negativePlan = try #require(ChargingPlanner.cheapestWindow(
            prices: prices.points, now: now, energyKwh: 0.5, chargerPowerKw: 1,
            granularity: 900, currency: prices.currency))
        #expect(negativePlan.currency == "EUR")
        #expect(abs(negativePlan.averagePrice - (-0.025)) < 0.000001)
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
        // Reading the country must not store a guess: the getter runs in every body evaluation.
        #expect(scoped.defaults.string(forKey: "electricity_market_country") == nil)
        #expect(preferences.advisorySpotZone == .no2)
        #expect(preferences.chargingPlannerReadoutAvailable)
        #expect(!preferences.smartChargingPlannerAvailable)
        #expect(!preferences.hasPriceSource)
        preferences.plannerAutoStartEnabled = true
        #expect(preferences.smartChargingPlannerAvailable)
        preferences.europeanSpotZone = .no1
        #expect(!preferences.plannerAutoStartEnabled)
        #expect(!preferences.smartChargingPlannerAvailable)

        preferences.europeanSpotZone = nil
        // With the zone gone the planner's own history infers Sweden again.
        #expect(preferences.marketCountry == .sweden)
        #expect(scoped.defaults.string(forKey: "electricity_market_country") == nil)
        #expect(preferences.canConfigureChargingPlanner)
        #expect(preferences.chargingPlannerReadoutAvailable)
        #expect(preferences.smartChargingPlannerAvailable)

        preferences.marketCountry = .other
        #expect(!preferences.canConfigureChargingPlanner)
        #expect(!preferences.chargingPlannerReadoutAvailable)
        #expect(!preferences.smartChargingPlannerAvailable)

        preferences.marketCountry = .sweden
        preferences.europeanSpotZone = .no2
        #expect(preferences.advisorySpotZone == nil)
        #expect(preferences.smartChargingPlannerAvailable)
    }

    @Test @MainActor
    func theMarketCountryMigrationPinsTheInferenceOnce() {
        let scoped = ScopedPreferences(label: "market-country-migration")
        let preferences = scoped.store
        var selection = preferences.features
        selection.set(.smartChargingPlanner, enabled: true)
        preferences.features = selection
        #expect(scoped.defaults.string(forKey: "electricity_market_country") == nil)

        preferences.migrateMarketCountryOnce()
        #expect(scoped.defaults.string(forKey: "electricity_market_country") == MarketCountry.sweden.rawValue)

        // A later explicit pick is the reader's, and the migration never runs again.
        preferences.marketCountry = .other
        preferences.migrateMarketCountryOnce()
        #expect(preferences.marketCountry == .other)
    }

    @Test @MainActor
    func aSavedEuropeanZoneKeepsItsSettingsSectionInTheSwedishMarket() {
        let scoped = ScopedPreferences(label: "entsoe-section")
        let preferences = scoped.store
        preferences.marketCountry = .sweden
        #expect(!SettingsElectricityCard.showsEuropeanSpotSection(preferences))

        preferences.europeanSpotZone = .no2
        // The section is the only in-app way to remove a saved token, so it follows the zone.
        #expect(SettingsElectricityCard.showsEuropeanSpotSection(preferences))

        preferences.europeanSpotZone = nil
        #expect(!SettingsElectricityCard.showsEuropeanSpotSection(preferences))
    }

    @Test @MainActor
    func removingTheEuropeanSpotZoneRestoresTheSwedishMarket() {
        let scoped = ScopedPreferences(label: "entsoe-removal")
        let preferences = scoped.store
        var selection = preferences.features
        selection.set(.smartChargingPlanner, enabled: true)
        preferences.features = selection
        preferences.europeanSpotZone = .no2
        #expect(preferences.marketCountry == .other)
        #expect(!preferences.hasPriceSource)
        preferences.plannerAutoStartEnabled = true
        #expect(preferences.smartChargingPlannerAvailable)
        preferences.europeanSpotZone = .no1
        #expect(!preferences.plannerAutoStartEnabled)
        #expect(!preferences.smartChargingPlannerAvailable)

        preferences.europeanSpotZone = nil
        #expect(preferences.marketCountry == .sweden)
        #expect(preferences.hasPriceSource)
        #expect(preferences.advisorySpotZone == nil)
        #expect(!SettingsElectricityCard.showsEuropeanSpotSection(preferences))
    }

    private func xml(curve: String = "A03", currency: String = "EUR") -> Data {
        document(series: ["""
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
            """])
    }

    private func mixedCurrencyDocument() -> Data {
        document(series: ["""
            <TimeSeries>
              <in_Domain.mRID>10YNO-2--------T</in_Domain.mRID>
              <out_Domain.mRID>10YNO-2--------T</out_Domain.mRID>
              <currency_Unit.name>EUR</currency_Unit.name>
              <price_Measure_Unit.name>MWH</price_Measure_Unit.name>
              <curveType>A03</curveType>
              <Period>
                <timeInterval><start>2026-10-25T01:00Z</start><end>2026-10-25T02:00Z</end></timeInterval>
                <resolution>PT60M</resolution>
                <Point><position>1</position><price.amount>10.0</price.amount></Point>
              </Period>
            </TimeSeries>
            """, """
            <TimeSeries>
              <in_Domain.mRID>10YNO-2--------T</in_Domain.mRID>
              <out_Domain.mRID>10YNO-2--------T</out_Domain.mRID>
              <currency_Unit.name>DKK</currency_Unit.name>
              <price_Measure_Unit.name>MWH</price_Measure_Unit.name>
              <curveType>A03</curveType>
              <Period>
                <timeInterval><start>2026-10-25T02:00Z</start><end>2026-10-25T03:00Z</end></timeInterval>
                <resolution>PT60M</resolution>
                <Point><position>1</position><price.amount>10.0</price.amount></Point>
              </Period>
            </TimeSeries>
            """])
    }

    /// One hourly Period spanning `hours`, which is what a two-day A44 request can return.
    private func hourlyDocument(hours: Int, currency: String = "EUR") -> Data {
        let start = ISO8601DateFormatter().date(from: "2026-10-25T00:00:00Z")!
        let end = ISO8601DateFormatter().string(from: start.addingTimeInterval(Double(hours) * 3_600))
        let points = (1...hours)
            .map { "<Point><position>\($0)</position><price.amount>10.0</price.amount></Point>" }
            .joined(separator: "\n")
        return document(series: ["""
            <TimeSeries>
              <in_Domain.mRID>10YNO-2--------T</in_Domain.mRID>
              <out_Domain.mRID>10YNO-2--------T</out_Domain.mRID>
              <currency_Unit.name>\(currency)</currency_Unit.name>
              <price_Measure_Unit.name>MWH</price_Measure_Unit.name>
              <curveType>A03</curveType>
              <Period>
                <timeInterval><start>\(ISO8601DateFormatter().string(from: start))</start><end>\(end)</end></timeInterval>
                <resolution>PT60M</resolution>
                \(points)
              </Period>
            </TimeSeries>
            """])
    }

    private func document(series: [String]) -> Data {
        Data("""
            <Publication_MarketDocument xmlns="urn:iec62325.351:tc57wg16:451-3:publicationdocument:7:3">
              <type>A44</type>
              \(series.joined(separator: "\n"))
            </Publication_MarketDocument>
            """.utf8)
    }
}

/// What the client keeps on disk, in the shape it writes.
private struct SavedENTSOEPrices: Codable {
    let zone: String
    let loadedAt: Date
    let prices: EuropeanSpotPrices
}

private final class UnavailableENTSOETransport: URLProtocol {
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        client?.urlProtocol(self, didFailWithError: URLError(.cannotConnectToHost))
    }
}
