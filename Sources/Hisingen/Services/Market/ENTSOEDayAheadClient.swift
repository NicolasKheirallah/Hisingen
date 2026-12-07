import Foundation
@testable import HisingenDomain

enum EuropeanSpotZone: String, CaseIterable, Identifiable, Sendable {
    case no1 = "NO1", no2 = "NO2", no3 = "NO3", no4 = "NO4", no5 = "NO5"
    case dk1 = "DK1", dk2 = "DK2", fi = "FI", deLu = "DE-LU", fr = "FR", nl = "NL", be = "BE", at = "AT"

    var id: Self { self }

    var eic: String {
        switch self {
        case .no1: "10YNO-1--------2"
        case .no2: "10YNO-2--------T"
        case .no3: "10YNO-3--------J"
        case .no4: "10YNO-4--------9"
        case .no5: "10Y1001A1001A48H"
        case .dk1: "10YDK-1--------W"
        case .dk2: "10YDK-2--------M"
        case .fi: "10YFI-1--------U"
        case .deLu: "10Y1001A1001A82H"
        case .fr: "10YFR-RTE------C"
        case .nl: "10YNL----------L"
        case .be: "10YBE----------2"
        case .at: "10YAT-APG------L"
        }
    }

    var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        let identifier = switch self {
        case .no1, .no2, .no3, .no4, .no5: "Europe/Oslo"
        case .dk1, .dk2: "Europe/Copenhagen"
        case .fi: "Europe/Helsinki"
        case .deLu: "Europe/Berlin"
        case .fr: "Europe/Paris"
        case .nl: "Europe/Amsterdam"
        case .be: "Europe/Brussels"
        case .at: "Europe/Vienna"
        }
        calendar.timeZone = TimeZone(identifier: identifier) ?? .gmt
        return calendar
    }
}

struct EuropeanSpotPrices: Sendable {
    let points: [ElectricityPricePoint]
    let currency: String
}

/// What one A44 request produced. `rejected` is the token's own failure, so a save can tell a
/// mistyped or revoked token from a service that is not answering.
enum ENTSOEDayAheadOutcome: Sendable {
    case prices(EuropeanSpotPrices)
    case rejected
    case unavailable
}

actor ENTSOEDayAheadClient {
    static let shared = ENTSOEDayAheadClient()
    private let host = "web-api.tp.entsoe.eu"
    private let session: URLSession
    private var revision = 0
    private var cache: [EuropeanSpotZone: Cache] = [:]

    private struct Cache {
        let loadedAt: Date
        let prices: EuropeanSpotPrices?
    }

    init() {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 20
        configuration.urlCache = nil
        session = URLSession(configuration: configuration)
    }

    func prices(zone: EuropeanSpotZone, token: String, now: Date = .now) async -> EuropeanSpotPrices? {
        guard !token.isEmpty else { return nil }
        if let saved = cache[zone] {
            let age = now.timeIntervalSince(saved.loadedAt)
            if age >= 0, age < (saved.prices == nil ? 120 : 900) { return saved.prices }
        }
        guard let url = requestURL(zone: zone, token: token, now: now) else { return nil }
        let requestRevision = revision
        let outcome = await fetch(url: url, zone: zone)
        guard !Task.isCancelled, requestRevision == revision else { return nil }
        let result: EuropeanSpotPrices?
        if case .prices(let prices) = outcome { result = prices } else { result = nil }
        cache[zone] = Cache(loadedAt: now, prices: result)
        return result
    }

    /// Historical day-ahead prices covering `[start, end)` for pricing imported charging sessions
    /// outside Sweden when Tibber is not connected.
    func prices(zone: EuropeanSpotZone, token: String, from start: Date, to end: Date) async -> EuropeanSpotPrices? {
        guard !token.isEmpty, end > start,
              let url = requestURL(zone: zone, token: token, from: start, to: end) else { return nil }
        let outcome = await fetch(url: url, zone: zone)
        if case .prices(let prices) = outcome { return prices }
        return nil
    }

    /// One request for a token the reader is about to save. It bypasses the cache on purpose:
    /// a cached answer belongs to the token that produced it, so it cannot confirm a new one.
    func verify(zone: EuropeanSpotZone, token: String, now: Date = .now) async -> ENTSOEDayAheadOutcome {
        guard !token.isEmpty, let url = requestURL(zone: zone, token: token, now: now) else { return .unavailable }
        return await fetch(url: url, zone: zone)
    }

    func reset() {
        revision &+= 1
        cache.removeAll()
    }

    private func fetch(url: URL, zone: EuropeanSpotZone) async -> ENTSOEDayAheadOutcome {
        do {
            let (data, response) = try await session.data(from: url, delegate: RejectRedirects())
            guard !Task.isCancelled, let http = response as? HTTPURLResponse else { return .unavailable }
            if http.statusCode == 401 || http.statusCode == 403 { return .rejected }
            guard http.statusCode == 200,
                  let prices = ENTSOEDayAheadXML.parse(data, matching: zone.eic) else { return .unavailable }
            return .prices(prices)
        } catch {
            return .unavailable
        }
    }

    private func requestURL(zone: EuropeanSpotZone, token: String, now: Date) -> URL? {
        let start = zone.calendar.startOfDay(for: now)
        guard let end = zone.calendar.date(byAdding: .day, value: 2, to: start) else { return nil }
        return requestURL(zone: zone, token: token, from: start, to: end)
    }

    func requestURL(zone: EuropeanSpotZone, token: String, from start: Date, to end: Date) -> URL? {
        guard end > start else { return nil }
        let format = DateFormatter()
        format.calendar = Calendar(identifier: .gregorian)
        format.locale = Locale(identifier: "en_US_POSIX")
        format.timeZone = .gmt
        format.dateFormat = "yyyyMMddHHmm"
        var components = URLComponents()
        components.scheme = "https"
        components.host = host
        components.path = "/api"
        components.queryItems = [
            URLQueryItem(name: "documentType", value: "A44"),
            URLQueryItem(name: "in_Domain", value: zone.eic),
            URLQueryItem(name: "out_Domain", value: zone.eic),
            URLQueryItem(name: "periodStart", value: format.string(from: start)),
            URLQueryItem(name: "periodEnd", value: format.string(from: end)),
            URLQueryItem(name: "securityToken", value: token)
        ]
        return components.url
    }

    private final class RejectRedirects: NSObject, URLSessionTaskDelegate {
        func urlSession(_ session: URLSession, task: URLSessionTask,
                        willPerformHTTPRedirection response: HTTPURLResponse,
                        newRequest request: URLRequest) async -> URLRequest? {
            nil
        }
    }
}
