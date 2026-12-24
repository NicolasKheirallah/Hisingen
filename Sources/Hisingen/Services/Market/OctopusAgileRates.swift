import Foundation
@testable import HisingenDomain

/// Octopus Energy's public half-hour unit rates for the Agile tariff. The endpoint takes no account
/// and no key. Times are UTC instants, so a clock change in London gives a day of 46 or 50 slots.
enum OctopusAgileRates {
    static let product = "AGILE-24-10-01"
    /// More than a month of half hours. A longer answer arrives in pages and is rejected.
    static let pageSize = 1_500

    static func url(zone: EuropeanSpotZone, from start: Date, to end: Date) -> URL? {
        guard zone.isOctopusAgile, end > start, let region = zone.rawValue.last else { return nil }
        let format = ISO8601DateFormatter()
        var components = URLComponents()
        components.scheme = "https"
        components.host = "api.octopus.energy"
        components.path = "/v1/products/\(product)/electricity-tariffs/E-1R-\(product)-\(region)/standard-unit-rates/"
        components.queryItems = [
            URLQueryItem(name: "period_from", value: format.string(from: start)),
            URLQueryItem(name: "period_to", value: format.string(from: end)),
            URLQueryItem(name: "page_size", value: String(pageSize))
        ]
        return components.url
    }

    private struct Response: Decodable {
        struct Rate: Decodable {
            let valueIncVat: Double
            let validFrom: Date
            let validTo: Date
        }
        let next: String?
        let results: [Rate]
    }

    /// Prices in pounds per kWh, VAT included, oldest first. `nil` for an answer that is incomplete
    /// or whose slots overlap.
    static func parse(_ data: Data) -> EuropeanSpotPrices? {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        decoder.dateDecodingStrategy = .iso8601
        guard data.count <= 2_000_000, let response = try? decoder.decode(Response.self, from: data),
              response.next == nil, !response.results.isEmpty,
              response.results.allSatisfy({ $0.valueIncVat.isFinite && $0.validTo > $0.validFrom }) else { return nil }
        let points = response.results.sorted { $0.validFrom < $1.validFrom }.map {
            ElectricityPricePoint(startDate: $0.validFrom, endDate: $0.validTo, sekPerKwh: $0.valueIncVat / 100)
        }
        guard zip(points, points.dropFirst()).allSatisfy({ $0.0.endDate <= $0.1.startDate }) else { return nil }
        return EuropeanSpotPrices(points: points, currency: "GBP")
    }
}
