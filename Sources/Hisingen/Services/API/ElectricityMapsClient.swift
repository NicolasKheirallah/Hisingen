import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Electricity Maps' live carbon intensity for a Swedish (`SE-SE1`…`SE-SE4`) or European
/// (`EuropeanSpotZone`) price zone. The reader supplies the token: without one nothing is
/// requested and nothing is drawn.
struct ElectricityMapsClient: Sendable {
    let http: ThirdPartyHTTP
    private let cache: GridCarbonCache
    private let now: @Sendable () -> Date
    private static let guardedSession = URLSession(
        configuration: .ephemeral, delegate: CredentialRedirectGuard(), delegateQueue: nil)

    init(
        session: URLSession = Self.guardedSession, diagnosticLog: APIDiagnosticLogStore = .shared,
        cache: GridCarbonCache = .shared, now: @escaping @Sendable () -> Date = Date.init
    ) {
        http = ThirdPartyHTTP(session: session, diagnosticLog: diagnosticLog)
        self.cache = cache
        self.now = now
    }

    /// The latest reading for `zone`. The planner card asks on every redraw and the grid changes
    /// hourly, so an answer is reused for `GridCarbonCache.hit` and a failure for
    /// `GridCarbonCache.miss`, which spares the reader's rate-limited token a request per render.
    func carbonIntensity(zone: ElspotZone, apiKey: String) async -> GridCarbonReading? {
        await carbonIntensity(zoneID: Self.zoneID(for: zone), apiKey: apiKey)
    }

    func carbonIntensity(zone: EuropeanSpotZone, apiKey: String) async -> GridCarbonReading? {
        await carbonIntensity(zoneID: Self.zoneID(for: zone), apiKey: apiKey)
    }

    func carbonIntensity(zoneID: String, apiKey: String) async -> GridCarbonReading? {
        let key = apiKey.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !key.isEmpty, let url = Self.url(zoneID: zoneID) else { return nil }
        let instant = now()
        // The fingerprint keeps the key itself out of the cache while still telling two keys apart.
        let fingerprint = key.hashValue
        return await cache.load(zoneID: zoneID, fingerprint: fingerprint, now: instant) {
            let response = await http.response(url, headers: ["auth-token": key], operation: "Electricity Maps carbon intensity")
            switch response?.status {
            case 401, 403: return (nil, 3_600)
            case 429: return (nil, max(300, response?.retryAfter ?? 900))
            default: return (response?.data.flatMap { Self.reading(from: $0, zoneID: zoneID) }, nil)
            }
        }
    }

    static func zoneID(for zone: ElspotZone) -> String { "SE-\(zone.rawValue)" }

    /// Electricity Maps v3 zone identifier for each supported European spot-price zone.
    static func zoneID(for zone: EuropeanSpotZone) -> String {
        switch zone {
        case .no1: "NO-NO1"
        case .no2: "NO-NO2"
        case .no3: "NO-NO3"
        case .no4: "NO-NO4"
        case .no5: "NO-NO5"
        case .dk1: "DK-DK1"
        case .dk2: "DK-DK2"
        case .fi: "FI"
        case .deLu: "DE"
        case .fr: "FR"
        case .nl: "NL"
        case .be: "BE"
        case .at: "AT"
        case .ee, .lv, .lt, .pl, .cz, .sk, .hu, .si, .hr, .ro, .bg, .gr, .ch, .es, .pt: zone.rawValue
        case .gbA, .gbB, .gbC, .gbD, .gbE, .gbF, .gbG, .gbH, .gbJ, .gbK, .gbL, .gbM, .gbN, .gbP: "GB"
        }
    }

    /// Resolves the Electricity Maps zone for the reader's active market, or nil when no
    /// supported zone is configured (so an unconfigured non-Swedish market never requests
    /// Swedish carbon intensity).
    static func zoneID(
        market: MarketCountry,
        swedishZone: ElspotZone,
        europeanZone: EuropeanSpotZone?
    ) -> String? {
        if market == .sweden { return zoneID(for: swedishZone) }
        return europeanZone.map(zoneID(for:))
    }

    /// Whether the market alone has a built-in Electricity Maps zone (Sweden). For other
    /// countries, use `covers(market:europeanZone:)`.
    static func covers(_ market: MarketCountry) -> Bool { market == .sweden }

    static func covers(market: MarketCountry, europeanZone: EuropeanSpotZone?) -> Bool {
        market == .sweden || europeanZone != nil
    }

    static func url(zone: ElspotZone) -> URL? {
        url(zoneID: zoneID(for: zone))
    }

    static func url(zone: EuropeanSpotZone) -> URL? {
        url(zoneID: zoneID(for: zone))
    }

    static func url(zoneID: String) -> URL? {
        guard !zoneID.isEmpty else { return nil }
        var components = URLComponents()
        components.scheme = "https"
        components.host = "api.electricitymap.org"
        components.path = "/v3/carbon-intensity/latest"
        components.queryItems = [URLQueryItem(name: "zone", value: zoneID)]
        return components.url
    }

    /// A reading needs a finite, non-negative `carbonIntensity`. Anything else — an error body,
    /// a 401, a missing field — is nil, and the caller leaves its line out rather than showing
    /// a number it cannot source.
    static func reading(from data: Data, zone: ElspotZone) -> GridCarbonReading? {
        reading(from: data, zoneID: zoneID(for: zone))
    }

    static func reading(from data: Data, zoneID: String) -> GridCarbonReading? {
        guard let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        return reading(from: json, zoneID: zoneID)
    }

    static func reading(from json: [String: Any], zone: ElspotZone) -> GridCarbonReading? {
        reading(from: json, zoneID: zoneID(for: zone))
    }

    static func reading(from json: [String: Any], zoneID: String) -> GridCarbonReading? {
        guard let intensity = (json["carbonIntensity"] as? NSNumber)?.doubleValue,
              intensity.isFinite, intensity >= 0 else { return nil }
        let stamp = (json["updatedAt"] as? String) ?? (json["datetime"] as? String)
        return GridCarbonReading(
            zone: (json["zone"] as? String) ?? zoneID,
            gramsCO2PerKwh: intensity,
            observedAt: stamp.flatMap(Format.iso8601.date(from:)),
            source: GridCarbonReading.electricityMapsSource
        )
    }
}

/// Remembers the last carbon answer per zone and key, including a failure, for a short while.
actor GridCarbonCache {
    static let shared = GridCarbonCache()
    /// How long a reading is reused. Electricity Maps publishes new figures hourly.
    static let hit: TimeInterval = 45 * 60
    /// How long a failure is remembered, so a bad key is not retried on every redraw.
    static let miss: TimeInterval = 2 * 60

    struct Entry: Sendable {
        let reading: GridCarbonReading?
        let storedAt: Date
        let fingerprint: Int
    }

    private struct Key: Hashable {
        let zone: String
        let fingerprint: Int
    }
    private var pending: [Key: Task<(GridCarbonReading?, TimeInterval?), Never>] = [:]
    private var blockedUntil: [Int: Date] = [:]

    func load(zoneID: String, fingerprint: Int, now: Date,
              fetch: @escaping @Sendable () async -> (GridCarbonReading?, TimeInterval?)) async -> GridCarbonReading? {
        if let cached = entry(zoneID: zoneID, fingerprint: fingerprint, now: now) { return cached.reading }
        blockedUntil = blockedUntil.filter { $0.value > now }
        guard blockedUntil[fingerprint] == nil else { return nil }
        let key = Key(zone: zoneID, fingerprint: fingerprint)
        if let task = pending[key] { return await task.value.0 }
        let task = Task { await fetch() }
        pending[key] = task
        let (reading, delay) = await task.value
        pending[key] = nil
        if let delay { blockedUntil[fingerprint] = now.addingTimeInterval(delay) }
        store(reading, zoneID: zoneID, fingerprint: fingerprint, now: now)
        return reading
    }

    private var entries: [String: Entry] = [:]

    func entry(zone: ElspotZone, fingerprint: Int, now: Date) -> Entry? {
        entry(zoneID: ElectricityMapsClient.zoneID(for: zone), fingerprint: fingerprint, now: now)
    }

    func store(_ reading: GridCarbonReading?, zone: ElspotZone, fingerprint: Int, now: Date) {
        store(reading, zoneID: ElectricityMapsClient.zoneID(for: zone), fingerprint: fingerprint, now: now)
    }

    func entry(zoneID: String, fingerprint: Int, now: Date) -> Entry? {
        guard let entry = entries[zoneID], entry.fingerprint == fingerprint else { return nil }
        let lifetime = entry.reading == nil ? Self.miss : Self.hit
        guard now.timeIntervalSince(entry.storedAt) < lifetime else { return nil }
        return entry
    }

    func store(_ reading: GridCarbonReading?, zoneID: String, fingerprint: Int, now: Date) {
        entries[zoneID] = Entry(reading: reading, storedAt: now, fingerprint: fingerprint)
    }
}
