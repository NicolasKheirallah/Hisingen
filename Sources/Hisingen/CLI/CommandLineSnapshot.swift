import CryptoKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// An optional that stays in the JSON as `null`. Synthesized `Codable` drops a nil optional, and a
/// script cannot tell a dropped key from a key this version never had.
@propertyWrapper
struct ExplicitNull<Value: Encodable & Equatable & Sendable>: Encodable, Equatable, Sendable {
    var wrappedValue: Value?

    func encode(to encoder: any Encoder) throws {
        var container = encoder.singleValueContainer()
        if let wrappedValue { try container.encode(wrappedValue) } else { try container.encodeNil() }
    }
}

/// `hisingen cli snapshot`: what this Mac already knows, as one versioned JSON object.
///
/// It only reads local storage, never a provider. No field holds a coordinate, a place name or a
/// free-text note, and a car is named by an opaque reference unless the caller asks for more.
/// Raise `schemaVersion` when a key is renamed, removed or changes meaning. Adding one is not a
/// new version.
struct CommandLineSnapshot: Encodable, Equatable, Sendable {
    static let schemaVersion = 1

    let schemaVersion: Int
    let generatedAt: Date
    let since: Date
    var cars: [Car]
    let prices: Prices

    struct Car: Encodable, Equatable, Sendable {
        let car: String
        @ExplicitNull var vin: String?
        @ExplicitNull var name: String?
        let brand: String
        let selected: Bool
        @ExplicitNull var serviceHealth: ServiceHealth?
        let plans: [Plan]
        let outcomes: [Outcome]
        let trips: [Trip]
        let periods: [Period]
        /// Lists that reached `listLimit`, so older rows were left out.
        let truncated: [String]
    }

    struct ServiceHealth: Encodable, Equatable, Sendable {
        let fetchedAt: Date
        let services: [Service]
    }

    struct Service: Encodable, Equatable, Sendable {
        let service: String
        @ExplicitNull var lastSuccess: Date?
        @ExplicitNull var failingSince: Date?
        @ExplicitNull var cause: String?
    }

    struct Window: Encodable, Equatable, Sendable {
        let start: Date
        let end: Date
        let status: String
    }

    struct Plan: Encodable, Equatable, Sendable {
        let createdAt: Date
        let revision: Int
        let targetPercentage: Int
        let deadline: Date
        let hasReadyBy: Bool
        let executor: String
        let state: String
        @ExplicitNull var outcome: String?
        @ExplicitNull var observedPercentage: Double?
        @ExplicitNull var observedAt: Date?
        let windows: [Window]
    }

    /// One command from the audit log. The stored error sentence is left out: it is provider text
    /// that can name the car.
    struct Outcome: Encodable, Equatable, Sendable {
        let command: String
        let status: String
        let executedAt: Date
        @ExplicitNull var durationMs: Int?
    }

    struct Trip: Encodable, Equatable, Sendable {
        let startedAt: Date
        let endedAt: Date
        let distanceKm: Double
        @ExplicitNull var averageConsumptionKwhPer100Km: Double?
        @ExplicitNull var ambientTemperatureCelsius: Double?
        let reconciledGap: Bool
    }

    struct Period: Encodable, Equatable, Sendable {
        let cadence: String
        let start: Date
        let end: Date
        let trips: Int
        @ExplicitNull var distanceKm: Double?
        @ExplicitNull var estimatedTripCost: Double?
        let tripsWithCost: Int
        let chargingSessions: Int
        @ExplicitNull var chargingEnergyKwh: Double?
        @ExplicitNull var chargingCost: Double?
        let chargingSessionsWithCost: Int
        let currency: String
        let incompleteHistory: Bool
    }

    struct PricePoint: Encodable, Equatable, Sendable {
        let start: Date
        let end: Date
        let pricePerKwh: Double
    }

    struct Prices: Encodable, Equatable, Sendable {
        let zone: String
        /// The stored market series, before fees and tax.
        let marketCurrency: String
        let market: [PricePoint]
        @ExplicitNull var fixedPricePerKwh: Double?
        let fixedCurrency: String
    }

    func json() -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        encoder.dateEncodingStrategy = .iso8601
        guard let data = try? encoder.encode(self), let text = String(data: data, encoding: .utf8) else {
            return "{}"
        }
        return text
    }
}

/// A stable name for a car that does not contain its VIN.
///
/// Keyed with a random value kept on this Mac: a VIN is short and structured, so an unkeyed hash
/// could be reversed by trying them all.
@MainActor
enum CommandLineCarReference {
    static let saltKey = "cli_reference_salt"

    static func reference(for vin: String, preferences: PreferencesStore) -> String {
        let salt: Data
        if let stored = preferences.d.data(forKey: saltKey) {
            salt = stored
        } else {
            salt = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) }
            preferences.d.set(salt, forKey: saltKey)
        }
        let code = HMAC<SHA256>.authenticationCode(
            for: Data(vin.normalizedVIN.utf8), using: SymmetricKey(data: salt))
        return "car-" + code.prefix(6).map { String(format: "%02x", $0) }.joined()
    }
}

@MainActor
struct CommandLineSnapshotBuilder {
    static let listLimit = 500

    let preferences: PreferencesStore
    let database: VehicleDatabase
    let stateStore: VehicleStateStore

    init(preferences: PreferencesStore = .shared, database: VehicleDatabase = .shared,
         stateStore: VehicleStateStore? = nil) {
        self.preferences = preferences
        self.database = database
        self.stateStore = stateStore ?? VehicleStateStore(database: database, preferences: preferences)
    }

    /// `requested` is a VIN, nickname, model name or one of this command's own car references.
    func build(vehicle requested: String?, days: Int, identify: Bool, includesPrivateTrips: Bool = true,
               now: Date = Date()) async throws -> CommandLineSnapshot {
        var vins = CommandLineSession.configuredVehicles(preferences: preferences)
        if let requested, !requested.isEmpty {
            if let match = vins.first(where: {
                CommandLineCarReference.reference(for: $0, preferences: preferences) == requested.lowercased()
            }) {
                vins = [match]
            } else {
                switch AutomationHandoff.resolveVehicle(from: requested, preferences: preferences,
                                                        stateStore: stateStore) {
                case .success(let vin): vins = [vin]
                case .failure(let failure): throw CommandLineUsageError(message: failure.message)
                }
            }
        }
        let since = now.addingTimeInterval(-Double(days) * 86_400)
        var cars: [CommandLineSnapshot.Car] = []
        for vin in vins {
            cars.append(await car(vin, since: since, identify: identify,
                                  includesPrivateTrips: includesPrivateTrips, now: now))
        }
        return CommandLineSnapshot(
            schemaVersion: CommandLineSnapshot.schemaVersion, generatedAt: now, since: since,
            cars: cars, prices: prices(since: since))
    }

    private func car(_ vin: String, since: Date, identify: Bool, includesPrivateTrips: Bool,
                     now: Date) async -> CommandLineSnapshot.Car {
        let demo = preferences.isDemoMode && vin == DemoMode.vin
        let state = demo ? DemoMode.state() : stateStore.snapshot(for: vin)
        let brand = VehicleBrandResolver.brand(for: vin, snapshotBrand: state?.model.brand, preferences: preferences)
        var truncated: [String] = []
        func capped<T>(_ rows: [T], _ name: String) -> [T] {
            if rows.count > Self.listLimit { truncated.append(name) }
            return Array(rows.prefix(Self.listLimit))
        }

        // A running plan is listed however old it is.
        let plans = capped(database.chargingPlans.records(for: vin, limit: Self.listLimit + 1)
            .filter { $0.createdAt >= since || $0.state == .active }, "plans")
        let audits = capped(database.history.recentCommandAudits(
            for: vin, limit: Self.listLimit + 1, since: since), "outcomes")
        let purposes = includesPrivateTrips ? [:] : database.history.tripPurposes(for: vin)
        let trips = capped(database.history.derivedTrips(for: vin, limit: Self.listLimit + 1, since: since)
            .filter { purposes[$0.id] != .privateTrip }, "trips")

        let workspace = HistoryWorkspace(database: database, preferences: preferences)
        var periods: [CommandLineSnapshot.Period] = []
        for cadence in ReportCadence.allCases {
            let report = await workspace.periodReport(
                vin: vin, vehicleName: "", period: cadence.period(containing: now), redacted: true,
                includesPrivateTrips: includesPrivateTrips, now: now)
            periods.append(Self.period(report))
        }

        return CommandLineSnapshot.Car(
            car: CommandLineCarReference.reference(for: vin, preferences: preferences),
            vin: .init(wrappedValue: identify ? vin : nil),
            name: .init(wrappedValue: identify ? preferences.formattedVehicleTitle(
                vin: vin, modelName: state?.identity.modelName, modelYear: state?.identity.modelYear,
                registrationNo: state?.identity.registrationNo, fallbackBrand: brand) : nil),
            brand: brand.rawValue,
            selected: vin.caseInsensitiveCompare(preferences.vin) == .orderedSame,
            serviceHealth: .init(wrappedValue: state.map(Self.health)),
            plans: plans.map(Self.plan),
            outcomes: audits.map {
                .init(command: $0.command, status: $0.status, executedAt: $0.executedAt,
                      durationMs: .init(wrappedValue: $0.durationMs))
            },
            trips: trips.map {
                .init(startedAt: $0.startedAt, endedAt: $0.endedAt, distanceKm: $0.distanceKm,
                      averageConsumptionKwhPer100Km: .init(wrappedValue: $0.averageConsumption),
                      ambientTemperatureCelsius: .init(wrappedValue: $0.ambientTemperatureCelsius),
                      reconciledGap: $0.isReconciledGap)
            },
            periods: periods,
            truncated: truncated)
    }

    private static func health(_ state: VehicleState) -> CommandLineSnapshot.ServiceHealth {
        let records = state.freshness.serviceLog?.records ?? [:]
        return .init(
            fetchedAt: state.freshness.fetchedAt,
            services: records.sorted { $0.key.rawValue < $1.key.rawValue }.map { feature, record in
                .init(service: feature.rawValue,
                      lastSuccess: .init(wrappedValue: record.lastSuccess),
                      failingSince: .init(wrappedValue: record.failingSince),
                      cause: .init(wrappedValue: record.cause?.rawValue))
            })
    }

    private static func plan(_ record: ChargingPlanRecord) -> CommandLineSnapshot.Plan {
        .init(createdAt: record.createdAt, revision: record.revision, targetPercentage: record.targetPercentage,
              deadline: record.deadline, hasReadyBy: record.hasReadyBy, executor: record.executor,
              state: record.state.rawValue,
              outcome: .init(wrappedValue: record.outcome?.rawValue),
              observedPercentage: .init(wrappedValue: record.observedPercentage),
              observedAt: .init(wrappedValue: record.observedAt),
              windows: record.windows.map { .init(start: $0.start, end: $0.end, status: $0.status.rawValue) })
    }

    private static func period(_ report: PeriodReportInput) -> CommandLineSnapshot.Period {
        .init(cadence: report.period.cadence.rawValue, start: report.period.start, end: report.period.end,
              trips: report.trips.count,
              distanceKm: .init(wrappedValue: report.trips.isEmpty ? nil : report.distanceKm),
              estimatedTripCost: .init(wrappedValue: report.tripCostCoverage > 0 ? report.tripCost : nil),
              tripsWithCost: report.tripCostCoverage,
              chargingSessions: report.charges.count,
              chargingEnergyKwh: .init(wrappedValue: report.charges.isEmpty ? nil : report.chargingEnergyKwh),
              chargingCost: .init(wrappedValue: report.chargingCostCoverage > 0 ? report.chargingCost : nil),
              chargingSessionsWithCost: report.chargingCostCoverage,
              currency: report.currencySymbol,
              incompleteHistory: report.incompleteHistory)
    }

    private func prices(since: Date) -> CommandLineSnapshot.Prices {
        let zone = preferences.electricityPriceZone
        let fixed = preferences.electricityPricePerKwh
        return .init(
            zone: zone.rawValue,
            marketCurrency: "SEK",
            market: database.electricityPrices.prices(zone: zone)
                .filter { $0.endDate > since && $0.sekPerKwh.isFinite }
                .map { .init(start: $0.startDate, end: $0.endDate, pricePerKwh: $0.sekPerKwh) },
            fixedPricePerKwh: .init(wrappedValue: fixed > 0 ? fixed : nil),
            fixedCurrency: preferences.currencySymbol)
    }
}
