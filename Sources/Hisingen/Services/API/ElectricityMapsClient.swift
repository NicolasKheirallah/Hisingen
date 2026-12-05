import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Electricity Maps' live carbon intensity for one Swedish price zone. The reader supplies the
/// token: without one nothing is requested and nothing is drawn. The API's zone names are the
/// price areas with an `SE-` prefix (`SE-SE3` for SE3).
struct ElectricityMapsClient: Sendable {
    let http: ThirdPartyHTTP
    private let cache: GridCarbonCache
    private let now: @Sendable () -> Date

    init(
        session: URLSession = .shared, diagnosticLog: APIDiagnosticLogStore = .shared,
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
        let key = apiKey.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !key.isEmpty, let url = Self.url(zone: zone) else { return nil }
        let instant = now()
        // The fingerprint keeps the key itself out of the cache while still telling two keys apart.
        let fingerprint = key.hashValue
        if let cached = await cache.entry(zone: zone, fingerprint: fingerprint, now: instant) {
            return cached.reading
        }
        let reading: GridCarbonReading?
        if let json = await http.json(
            url, headers: ["auth-token": key], operation: "Electricity Maps carbon intensity"
        ) {
            reading = Self.reading(from: json, zone: zone)
        } else {
            reading = nil
        }
        await cache.store(reading, zone: zone, fingerprint: fingerprint, now: instant)
        return reading
    }

    static func zoneID(for zone: ElspotZone) -> String { "SE-\(zone.rawValue)" }

    /// The zone names above exist for Sweden only. In any other market the saved price zone is a
    /// leftover default, and asking for it would put Swedish carbon intensity beside a plan for
    /// another country.
    static func covers(_ market: MarketCountry) -> Bool { market == .sweden }

    static func url(zone: ElspotZone) -> URL? {
        var components = URLComponents()
        components.scheme = "https"
        components.host = "api.electricitymap.org"
        components.path = "/v3/carbon-intensity/latest"
        components.queryItems = [URLQueryItem(name: "zone", value: zoneID(for: zone))]
        return components.url
    }

    /// A reading needs a finite, non-negative `carbonIntensity`. Anything else — an error body,
    /// a 401, a missing field — is nil, and the caller leaves its line out rather than showing
    /// a number it cannot source.
    static func reading(from data: Data, zone: ElspotZone) -> GridCarbonReading? {
        guard let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        return reading(from: json, zone: zone)
    }

    static func reading(from json: [String: Any], zone: ElspotZone) -> GridCarbonReading? {
        guard let intensity = (json["carbonIntensity"] as? NSNumber)?.doubleValue,
              intensity.isFinite, intensity >= 0 else { return nil }
        let stamp = (json["updatedAt"] as? String) ?? (json["datetime"] as? String)
        return GridCarbonReading(
            zone: (json["zone"] as? String) ?? zoneID(for: zone),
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
    static let hit: TimeInterval = 15 * 60
    /// How long a failure is remembered, so a bad key is not retried on every redraw.
    static let miss: TimeInterval = 2 * 60

    struct Entry: Sendable {
        let reading: GridCarbonReading?
        let storedAt: Date
        let fingerprint: Int
    }

    private var entries: [ElspotZone: Entry] = [:]

    func entry(zone: ElspotZone, fingerprint: Int, now: Date) -> Entry? {
        guard let entry = entries[zone], entry.fingerprint == fingerprint else { return nil }
        let lifetime = entry.reading == nil ? Self.miss : Self.hit
        guard now.timeIntervalSince(entry.storedAt) < lifetime else { return nil }
        return entry
    }

    func store(_ reading: GridCarbonReading?, zone: ElspotZone, fingerprint: Int, now: Date) {
        entries[zone] = Entry(reading: reading, storedAt: now, fingerprint: fingerprint)
    }
}
