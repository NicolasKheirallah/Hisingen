import Foundation
@testable import HisingenSupport


enum VehicleWeekday: Int, Codable, CaseIterable, Sendable {
    case monday = 1
    case tuesday = 2
    case wednesday = 3
    case thursday = 4
    case friday = 5
    case saturday = 6
    case sunday = 7

    var shortName: String {
        switch self {
        case .monday: return L10n.text("Mon")
        case .tuesday: return L10n.text("Tue")
        case .wednesday: return L10n.text("Wed")
        case .thursday: return L10n.text("Thu")
        case .friday: return L10n.text("Fri")
        case .saturday: return L10n.text("Sat")
        case .sunday: return L10n.text("Sun")
        }
    }
}

enum ScheduleKind: String, Codable, Sendable {
    case globalCharging
    case locationCharging
    case departure
    case climate

    var title: String {
        switch self {
        case .globalCharging: return L10n.text("Charging Window")
        case .locationCharging: return L10n.text("Location Charge")
        case .departure: return L10n.text("Departure")
        case .climate: return L10n.text("Cabin Climate")
        }
    }
}

/// Vehicle acknowledgement of a timer or schedule setting (`syncStatus`).
enum ScheduleSyncStatus: Equatable, Sendable {
    case synced
    case pending
    /// The backend sent no acknowledgement info. This is not a sync failure.
    case unspecified

    /// Wire token to status. A token containing `UNSPECIFIED` is `.unspecified`, and an
    /// unrecognised token gives nil.
    init?(wireToken: String?) {
        guard let token = wireToken?.uppercased(), !token.isEmpty else { return nil }
        if token.contains("UNSPECIFIED") {
            self = .unspecified
            return
        }
        switch token {
        case "SYNCED": self = .synced
        case "PENDING": self = .pending
        default: return nil
        }
    }

    /// Only a real pending acknowledgement deserves the user's attention.
    var needsAttention: Bool { self == .pending }
}

struct VehicleSchedule: Codable, Equatable, Sendable {
    /// Stable identity for a list row.
    ///
    /// A backend row is identified by its `backendID`; a locally added one has none until the
    /// backend answers, so its position and kind stand in. The schedule editor keyed its rows on
    /// the array index while animating on `backendID`, so deleting a row animated content into the
    /// wrong slot.
    var rowIdentity: String {
        if let backendID { return "backend-\(backendID)" }
        return "local-\(kind.rawValue)-\(startHour ?? -1):\(startMinute ?? -1)-\(weekdays.map(\.rawValue).sorted().map(String.init).joined(separator: ","))"
    }

    let backendID: String?
    let index: Int?
    let kind: ScheduleKind
    let startHour: Int?
    let startMinute: Int?
    let endHour: Int?
    let endMinute: Int?
    let weekdays: [VehicleWeekday]
    let isActive: Bool
    var locationName: String?
    /// The concrete date of a one-shot timer. Repeating timers leave this nil and describe
    /// themselves through `weekdays`; a nil here never means "repeats weekly".
    var oneShotDate: Date?
    /// Vehicle-acknowledged sync state of a timer setting (`SYNCED`, `PENDING`, …), nil when
    /// the backend sent no acknowledgement.
    var syncStatus: String?
    /// The per-timer repeats-weekly flag (wire field 5) read back from GetTimers, nil when the
    /// backend sent no field. Hisingen itself writes this field on SetTimers
    /// (`weekdays.isEmpty ? 0 : 1`), so the readback is round-trip data, but the flag's meaning
    /// is inferred from the app's own write behavior, not yet backend-verified. Display still
    /// infers repetition from `weekdays`; a nil never means "does not repeat".
    var repeatsWeekly: Bool?

    var syncStatusKind: ScheduleSyncStatus? { ScheduleSyncStatus(wireToken: syncStatus) }

    /// An unrecognised token counts as needing attention, so a new backend state is never hidden.
    var syncNeedsAttention: Bool {
        guard let syncStatus, !syncStatus.isEmpty else { return false }
        return syncStatusKind?.needsAttention ?? true
    }

    init(
        backendID: String? = nil,
        index: Int? = nil,
        kind: ScheduleKind,
        startHour: Int?,
        startMinute: Int?,
        endHour: Int?,
        endMinute: Int?,
        weekdays: [VehicleWeekday] = [],
        isActive: Bool,
        locationName: String? = nil,
        oneShotDate: Date? = nil,
        syncStatus: String? = nil,
        repeatsWeekly: Bool? = nil
    ) {
        self.backendID = backendID
        self.index = index
        self.kind = kind
        self.startHour = startHour
        self.startMinute = startMinute
        self.endHour = endHour
        self.endMinute = endMinute
        self.weekdays = weekdays
        self.isActive = isActive
        self.locationName = locationName
        self.oneShotDate = oneShotDate
        self.syncStatus = syncStatus
        self.repeatsWeekly = repeatsWeekly
    }

    private enum CodingKeys: String, CodingKey {
        case backendID, index, kind, startHour, startMinute, endHour, endMinute
        case weekdays, isActive, locationName, oneShotDate, syncStatus
        case repeatsWeekly
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        backendID = try c.decodeIfPresent(String.self, forKey: .backendID)
        index = try c.decodeIfPresent(Int.self, forKey: .index)
        kind = try c.decode(ScheduleKind.self, forKey: .kind)
        startHour = try c.decodeIfPresent(Int.self, forKey: .startHour)
        startMinute = try c.decodeIfPresent(Int.self, forKey: .startMinute)
        endHour = try c.decodeIfPresent(Int.self, forKey: .endHour)
        endMinute = try c.decodeIfPresent(Int.self, forKey: .endMinute)
        weekdays = try c.decodeIfPresent([VehicleWeekday].self, forKey: .weekdays) ?? []
        isActive = try c.decodeIfPresent(Bool.self, forKey: .isActive) ?? false
        locationName = try c.decodeIfPresent(String.self, forKey: .locationName)
        oneShotDate = try c.decodeIfPresent(Date.self, forKey: .oneShotDate)
        syncStatus = try c.decodeIfPresent(String.self, forKey: .syncStatus)
        repeatsWeekly = try c.decodeIfPresent(Bool.self, forKey: .repeatsWeekly)
    }
}


struct VehicleWarrantyInfo: Codable, Equatable, Sendable {
    let planName: String?
    let status: String?
    let factoryWarrantyValidUntil: Date?
    let batteryWarrantyValidUntil: Date?
    let batteryWarrantyKm: Int?
    let roadsideAssistanceValidUntil: Date?
    let includedMaintenance: Bool?
    let corrosionWarrantyValidUntil: Date?
    let digitalServicesValidUntil: Date?
    let assistanceContact: String?

}


struct VehicleLocation: Codable, Equatable, Sendable {
    let latitude: Double?
    let longitude: Double?
    let heading: Double?
    let speed: Double?
    let timestamp: Date?
    let altitudeMeters: Double?
    let accuracyMeters: Double?
    let parkingBrakeEngaged: Bool?
    let gear: String?

    init(
        latitude: Double?,
        longitude: Double?,
        heading: Double? = nil,
        speed: Double? = nil,
        timestamp: Date? = nil,
        altitudeMeters: Double? = nil,
        accuracyMeters: Double? = nil,
        parkingBrakeEngaged: Bool? = nil,
        gear: String? = nil
    ) {
        self.latitude = latitude
        self.longitude = longitude
        self.heading = heading
        self.speed = speed
        self.timestamp = timestamp
        self.altitudeMeters = altitudeMeters
        self.accuracyMeters = accuracyMeters
        self.parkingBrakeEngaged = parkingBrakeEngaged
        self.gear = gear
    }
}


struct VehicleWeather: Codable, Equatable, Sendable {
    let temperatureCelsius: Double?
    let condition: String?
    let apparentTemperatureCelsius: Double?
    let relativeHumidity: Int?
    /// Mean wind at the car, in km/h, when the request asked Open-Meteo for it.
    let windSpeedKmh: Double?
    /// Gusts at the car, in km/h. Open-Meteo reports them alongside the mean wind.
    let windGustsKmh: Double?
    /// Precipitation in the current hour, in mm of water (rain, showers or snow).
    let precipitationMm: Double?
    let timestamp: Date?
    /// Forecast hours by wall-clock time, nil when the hourly request was not made or failed.
    var hourlyTemperatures: [HourlyTemperature]?
    /// The next hour or so of rain in 15-minute steps, nil when the request was not made or failed.
    var upcomingPrecipitation: [PrecipitationInterval]?

    var hasCurrentConditions: Bool {
        temperatureCelsius != nil || apparentTemperatureCelsius != nil
            || condition?.isEmpty == false || relativeHumidity != nil
    }

    init(
        temperatureCelsius: Double?,
        condition: String? = nil,
        apparentTemperatureCelsius: Double? = nil,
        relativeHumidity: Int? = nil,
        windSpeedKmh: Double? = nil,
        windGustsKmh: Double? = nil,
        precipitationMm: Double? = nil,
        timestamp: Date? = nil,
        hourlyTemperatures: [HourlyTemperature]? = nil,
        upcomingPrecipitation: [PrecipitationInterval]? = nil
    ) {
        self.temperatureCelsius = temperatureCelsius
        self.condition = condition
        self.apparentTemperatureCelsius = apparentTemperatureCelsius
        self.relativeHumidity = relativeHumidity
        self.windSpeedKmh = windSpeedKmh
        self.windGustsKmh = windGustsKmh
        self.precipitationMm = precipitationMm
        self.timestamp = timestamp
        self.hourlyTemperatures = hourlyTemperatures
        self.upcomingPrecipitation = upcomingPrecipitation
    }
}

/// Precipitation over one 15-minute stretch, in mm of water (rain, showers or snow).
struct PrecipitationInterval: Codable, Equatable, Sendable {
    static let length: TimeInterval = 15 * 60

    /// The start of the stretch the amount covers.
    let start: Date
    let millimetres: Double

    var end: Date { start.addingTimeInterval(Self.length) }
}

/// One forecast hour. Wind and precipitation are nil in hours the request did not ask for.
struct HourlyTemperature: Codable, Equatable, Sendable {
    let time: Date
    let temperatureCelsius: Double
    /// Mean wind in the hour, in km/h, when the request asked for it.
    var windSpeedKmh: Double? = nil
    /// Gusts in the hour, in km/h, when the request asked for them.
    var windGustsKmh: Double? = nil
    /// Precipitation in the hour, in mm of water (rain, showers or snow).
    var precipitationMm: Double? = nil
    /// Snow that falls in the hour, in cm of fresh snow.
    var snowfallCm: Double? = nil
    /// The WMO weather code for the hour. Freezing rain and drizzle are only knowable from it.
    var weatherCode: Int? = nil
}


/// A saved charging location from Polestar's Chronos `ChargeLocationService`.
/// Wire shape cross-checked against the independently built
/// `kildahldev/unofficial-polestar-api` proto schema (`GetChargeLocations`).
/// Backend mode for optimised charging at a location (`optimisedChargingMode`).
enum OptimisedChargingMode: Int, Equatable, Sendable {
    case unavailable = 0
    case intelligentTimer = 1
    case priceOptimised = 2

    /// nil when unavailable, which hides the mode row.
    var displayName: String? {
        switch self {
        case .unavailable: return nil
        case .intelligentTimer: return L10n.text("Intelligent timer")
        case .priceOptimised: return L10n.text("Price-optimised")
        }
    }
}

/// Where a charge location came from (`kind`).
enum ChargeLocationKind: Int, Equatable, Sendable {
    case recent = 1
    case saved = 2
    case savedThirdParty = 3

    var isSaved: Bool { self == .saved || self == .savedThirdParty }
}

struct ChargeLocationSnapshot: Codable, Equatable, Identifiable, Sendable {
    /// Backend identifier used by every per-location write RPC.
    let id: String
    let alias: String
    let latitude: Double?
    let longitude: Double?
    /// Per-location amperage limit (0 = not set / vehicle default, nil = not reported).
    let ampLimit: Int?
    /// Minimum state of charge the car maintains at this location (0 = unset, nil = not reported).
    let minimumSoc: Int?
    /// Smart/price-optimised charging enabled for this location, nil when not reported.
    let optimisedChargingEnabled: Bool?
    /// Backend mode for optimised charging: 0 unavailable, 1 intelligent timer, 2 price-optimised.
    let optimisedChargingMode: Int
    /// 1 = recent, 2 = saved, 3 = saved third-party.
    let kind: Int
    var isBidirectionalChargingEnabled: Bool? = nil
    var availableOptimizedCharging: String? = nil
    var departureTimes: [VehicleSchedule] = []
    var chargeTimers: [VehicleSchedule] = []

    var optimisedChargingKind: OptimisedChargingMode? { OptimisedChargingMode(rawValue: optimisedChargingMode) }
    var locationKind: ChargeLocationKind? { ChargeLocationKind(rawValue: kind) }

    var isSavedLocation: Bool { locationKind?.isSaved == true }

    var optimisedChargingModeName: String? { optimisedChargingKind?.displayName }

    /// The limit in words: a value, the vehicle's own default, or nothing reported.
    var ampLimitText: String {
        guard let ampLimit else { return L10n.text("Not reported") }
        return ampLimit > 0 ? Format.amps(ampLimit) : L10n.text("Vehicle default")
    }
    /// The limit as a number to start from, when the car has one of its own.
    var setAmpLimit: Int? { ampLimit.flatMap { $0 > 0 ? $0 : nil } }
}

struct VehicleBackendIdentity: Codable, Equatable, Sendable {
    let modelName: String?
    let modelYear: String?
    let market: String?
}

enum VehicleHonkFlashMode: Int, Codable, Sendable {
    case unspecified = 0
    case none = 1
    case combined = 2
    case independent = 3
    case flashOnly = 4
    case hornOnly = 5

    func permits(_ command: RemoteCommand) -> Bool? {
        guard self != .unspecified else { return nil }
        switch command {
        case .honkAndFlash: return self == .combined || self == .independent
        case .flashLights: return self == .independent || self == .flashOnly
        case .honkHorn: return self == .independent || self == .hornOnly
        default: return nil
        }
    }
}

/// Who set the OTA schedule, from the `SetBy` enum in `SchedulerService`.
enum ScheduleSetBy: Int, Codable, Sendable {
    case unknown = 0
    case app = 1
    case hmi = 2
    case cloud = 3

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .app: return L10n.text("App")
        case .hmi: return L10n.text("Car display")
        case .cloud: return L10n.text("Cloud")
        }
    }
}
