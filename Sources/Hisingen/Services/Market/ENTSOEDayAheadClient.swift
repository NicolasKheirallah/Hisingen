import Foundation
@testable import HisingenDomain

enum EuropeanSpotZone: String, CaseIterable, Identifiable, Sendable {
    case no1 = "NO1", no2 = "NO2", no3 = "NO3", no4 = "NO4", no5 = "NO5"
    case dk1 = "DK1", dk2 = "DK2", fi = "FI", deLu = "DE-LU", fr = "FR", nl = "NL", be = "BE", at = "AT"
    case ee = "EE", lv = "LV", lt = "LT", pl = "PL", cz = "CZ", sk = "SK", hu = "HU", si = "SI", hr = "HR"
    case ro = "RO", bg = "BG", gr = "GR", ch = "CH", es = "ES", pt = "PT"
    /// Octopus Agile regions. The letter is the one that ends the tariff code on the bill.
    case gbA = "GB-A", gbB = "GB-B", gbC = "GB-C", gbD = "GB-D", gbE = "GB-E", gbF = "GB-F", gbG = "GB-G"
    case gbH = "GB-H", gbJ = "GB-J", gbK = "GB-K", gbL = "GB-L", gbM = "GB-M", gbN = "GB-N", gbP = "GB-P"

    var id: Self { self }

    var isOctopusAgile: Bool { rawValue.hasPrefix("GB-") }

    var title: String { isOctopusAgile ? "Octopus Agile · \(rawValue)" : rawValue }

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
        case .ee: "10Y1001A1001A39I"
        case .lv: "10YLV-1001A00074"
        case .lt: "10YLT-1001A0008Q"
        case .pl: "10YPL-AREA-----S"
        case .cz: "10YCZ-CEPS-----N"
        case .sk: "10YSK-SEPS-----K"
        case .hu: "10YHU-MAVIR----U"
        case .si: "10YSI-ELES-----O"
        case .hr: "10YHR-HEP------M"
        case .ro: "10YRO-TEL------P"
        case .bg: "10YCA-BULGARIA-R"
        case .gr: "10YGR-HTSO-----Y"
        case .ch: "10YCH-SWISSGRIDZ"
        case .es: "10YES-REE------0"
        case .pt: "10YPT-REN------W"
        case .gbA, .gbB, .gbC, .gbD, .gbE, .gbF, .gbG, .gbH, .gbJ, .gbK, .gbL, .gbM, .gbN, .gbP: ""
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
        case .ee: "Europe/Tallinn"
        case .lv: "Europe/Riga"
        case .lt: "Europe/Vilnius"
        case .pl: "Europe/Warsaw"
        case .cz: "Europe/Prague"
        case .sk: "Europe/Bratislava"
        case .hu: "Europe/Budapest"
        case .si: "Europe/Ljubljana"
        case .hr: "Europe/Zagreb"
        case .ro: "Europe/Bucharest"
        case .bg: "Europe/Sofia"
        case .gr: "Europe/Athens"
        case .ch: "Europe/Zurich"
        case .es: "Europe/Madrid"
        case .pt: "Europe/Lisbon"
        case .gbA, .gbB, .gbC, .gbD, .gbE, .gbF, .gbG, .gbH, .gbJ, .gbK, .gbL, .gbM, .gbN, .gbP: "Europe/London"
        }
        calendar.timeZone = TimeZone(identifier: identifier) ?? .gmt
        return calendar
    }
}

struct EuropeanSpotPrices: Codable, Sendable {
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
    static let shared = ENTSOEDayAheadClient(disk: EnergyCache("entsoe"))
    private let disk: EnergyCache?
    private let host = "web-api.tp.entsoe.eu"
    private let session: URLSession
    private var revision = 0
    private var cache: [EuropeanSpotZone: Cache] = [:]
    private var inFlight: [EuropeanSpotZone: Task<EuropeanSpotPrices?, Never>] = [:]
    private var blockedUntil: Date?
    /// When a refresh last failed, so prices that are still valid are kept without asking again at once.
    private var failedAt: [EuropeanSpotZone: Date] = [:]

    private struct Cache: Codable {
        let zone: String
        let loadedAt: Date
        let prices: EuropeanSpotPrices?
    }

    init(disk: EnergyCache? = nil, configuration: URLSessionConfiguration = .ephemeral) {
        self.disk = disk
        configuration.timeoutIntervalForRequest = 20
        configuration.urlCache = nil
        session = URLSession(configuration: configuration)
        if let saved = disk?.read(Cache.self), let zone = EuropeanSpotZone(rawValue: saved.zone) {
            cache[zone] = saved
        }
    }

    func fetchedAt(for zone: EuropeanSpotZone) -> Date? { cache[zone]?.loadedAt }

    func prices(zone: EuropeanSpotZone, token: String, now: Date = .now) async -> EuropeanSpotPrices? {
        guard zone.isOctopusAgile || !token.isEmpty else { return nil }
        if let saved = cache[zone], saved.loadedAt <= now {
            let age = now.timeIntervalSince(saved.loadedAt)
            if let prices = saved.prices {
                let target = ElectricityPriceService.requiredCoverageEnd(after: now, calendar: zone.calendar)
                var through = now
                for point in prices.points where point.startDate <= through {
                    through = max(through, point.endDate)
                }
                if through >= target || (through > now && age < 900) { return prices }
            }
        }
        if let failure = failedAt[zone], failure <= now, now.timeIntervalSince(failure) < 120 {
            return currentPrices(for: zone, now: now)
        }
        if let blockedUntil, blockedUntil > now { return currentPrices(for: zone, now: now) }
        let requestRevision = revision
        if let existing = inFlight[zone] {
            let value = await existing.value
            return !Task.isCancelled && revision == requestRevision ? value ?? currentPrices(for: zone, now: now) : nil
        }
        guard let url = requestURL(zone: zone, token: token, now: now) else { return nil }
        let task = Task<EuropeanSpotPrices?, Never> { [self] in
            let outcome = await fetch(url: url, zone: zone)
            if case .prices(let prices) = outcome { return prices }
            return nil
        }
        inFlight[zone] = task
        let result = await task.value
        guard requestRevision == revision else { return nil }
        inFlight[zone] = nil
        guard let result else {
            failedAt[zone] = now
            return Task.isCancelled ? nil : currentPrices(for: zone, now: now)
        }
        failedAt[zone] = nil
        let entry = Cache(zone: zone.rawValue, loadedAt: now, prices: result)
        cache[zone] = entry
        disk?.write(entry)
        return Task.isCancelled ? nil : result
    }

    /// The last prices that loaded, while at least one slot still covers `now`.
    private func currentPrices(for zone: EuropeanSpotZone, now: Date) -> EuropeanSpotPrices? {
        cache[zone]?.prices.flatMap { prices in prices.points.contains { $0.startDate <= now && now < $0.endDate } ? prices : nil }
    }

    /// Historical day-ahead prices covering `[start, end)` for pricing imported charging sessions
    /// outside Sweden when Tibber is not connected.
    func prices(zone: EuropeanSpotZone, token: String, from start: Date, to end: Date) async -> EuropeanSpotPrices? {
        guard zone.isOctopusAgile || !token.isEmpty, end > start,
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
        for task in inFlight.values { task.cancel() }
        inFlight.removeAll()
        cache.removeAll()
        failedAt.removeAll()
        disk?.clear()
    }

    private func fetch(url: URL, zone: EuropeanSpotZone) async -> ENTSOEDayAheadOutcome {
        if let blockedUntil, blockedUntil > Date() { return .unavailable }
        do {
            let (data, response) = try await session.data(from: url, delegate: RejectRedirects())
            guard !Task.isCancelled, let http = response as? HTTPURLResponse else { return .unavailable }
            if http.statusCode == 401 || http.statusCode == 403 { return .rejected }
            if http.statusCode == 429 {
                let wait = ServiceResponseClassifier.retryAfter(from: http) ?? 300
                blockedUntil = Date().addingTimeInterval(min(max(wait, 30), 3_600))
                return .unavailable
            }
            guard http.statusCode == 200,
                  let prices = zone.isOctopusAgile ? OctopusAgileRates.parse(data)
                    : ENTSOEDayAheadXML.parse(data, matching: zone.eic) else { return .unavailable }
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
        if zone.isOctopusAgile { return OctopusAgileRates.url(zone: zone, from: start, to: end) }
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
