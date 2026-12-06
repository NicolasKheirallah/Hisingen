import Foundation
@testable import HisingenSupport

enum VehicleOpening: String, Codable, CaseIterable, Sendable {
    case frontLeftDoor
    case frontRightDoor
    case rearLeftDoor
    case rearRightDoor
    case frontLeftWindow
    case frontRightWindow
    case rearLeftWindow
    case rearRightWindow
    case hood
    case tailgate
    case chargeLid
    case fuelFlap
    case sunroof

    var displayName: String {
        switch self {
        case .frontLeftDoor: return L10n.text("Front-left door")
        case .frontRightDoor: return L10n.text("Front-right door")
        case .rearLeftDoor: return L10n.text("Rear-left door")
        case .rearRightDoor: return L10n.text("Rear-right door")
        case .frontLeftWindow: return L10n.text("Front-left window")
        case .frontRightWindow: return L10n.text("Front-right window")
        case .rearLeftWindow: return L10n.text("Rear-left window")
        case .rearRightWindow: return L10n.text("Rear-right window")
        case .hood: return L10n.text("Hood")
        case .tailgate: return L10n.text("Tailgate")
        case .chargeLid: return L10n.text("Charge lid")
        case .fuelFlap: return L10n.text("Fuel flap")
        case .sunroof: return L10n.text("Sunroof")
        }
    }

    /// The side windows, in the order the app lists them. Used to summarise window state beside the
    /// commands that move them.
    static let sideWindows: [VehicleOpening] = [
        .frontLeftWindow, .frontRightWindow, .rearLeftWindow, .rearRightWindow
    ]
}

enum OpeningState: Int, Codable, Sendable {
    case closed = 2
    case open = 1
    case ajar = 3
    case unknown = 0
}

struct OpeningReading: Codable, Equatable, Sendable {
    let opening: VehicleOpening
    let state: OpeningState
}

struct ExteriorSnapshot: Codable, Equatable, Sendable {
    var openings: [OpeningReading]
    var isLocked: Bool?
    var alarmTriggered: Bool?
    /// Independent tailgate-lock status from `Exterior.tailgate_lock` (field 16).
    /// Distinct from `isLocked` (central lock) and from `isTailgateOpen`; `nil` when
    /// the backend did not report it. Defaults to `nil` so snapshots persisted before
    /// this field existed still decode.
    var isTailgateLocked: Bool? = nil
    /// When the vehicle reported this exterior reading (`Exterior.timestamp`, field 1).
    /// Only meaningful on the digital-twin response shape; `nil` otherwise and for
    /// older persisted snapshots.
    var reportedAt: Date? = nil
    var unknownWireFields: [VehicleRawWireField]?

    init(
        openings: [OpeningReading],
        isLocked: Bool?,
        alarmTriggered: Bool?,
        isTailgateLocked: Bool? = nil,
        reportedAt: Date? = nil,
        unknownWireFields: [VehicleRawWireField]? = nil
    ) {
        self.openings = openings
        self.isLocked = isLocked
        self.alarmTriggered = alarmTriggered
        self.isTailgateLocked = isTailgateLocked
        self.reportedAt = reportedAt
        self.unknownWireFields = unknownWireFields
    }

    private enum CodingKeys: String, CodingKey {
        case openings, isLocked, alarmTriggered, isTailgateLocked, reportedAt, unknownWireFields
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        openings = try c.decode([OpeningReading].self, forKey: .openings)
        isLocked = try c.decodeIfPresent(Bool.self, forKey: .isLocked)
        alarmTriggered = try c.decodeIfPresent(Bool.self, forKey: .alarmTriggered)
        isTailgateLocked = try c.decodeIfPresent(Bool.self, forKey: .isTailgateLocked)
        reportedAt = try c.decodeIfPresent(Date.self, forKey: .reportedAt)
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields)
    }

    /// Whether the tailgate is currently open (or ajar).
    var isTailgateOpen: Bool {
        openings.first(where: { $0.opening == .tailgate })?.state == .open
            || openings.first(where: { $0.opening == .tailgate })?.state == .ajar
    }

    var itemsNeedingAttention: [VehicleOpening] {
        openings.filter { $0.state == .open || $0.state == .ajar }.map(\.opening)
    }

    /// The side windows this snapshot carries a reading for, in a fixed order. Empty when the
    /// vehicle reports no window position at all, which is not the same as every window closed.
    /// The opening commands are physical and cannot be verified by looking at the app, so this is
    /// what lets the card that offers them state what it knows.
    var windowStates: [OpeningState] {
        VehicleOpening.sideWindows.compactMap { window in
            openings.first { $0.opening == window }?.state
        }
    }

    var physicalDoorCount: Int {
        openings.reduce(into: 0) { count, reading in
            switch reading.opening {
            case .frontLeftDoor, .frontRightDoor, .rearLeftDoor, .rearRightDoor:
                count += 1
            default:
                break
            }
        }
    }

    func merging(previous: ExteriorSnapshot?) -> ExteriorSnapshot {
        guard let previous else { return self }
        var byOpening: [VehicleOpening: OpeningState] = [:]
        for reading in previous.openings { byOpening[reading.opening] = reading.state }
        for reading in openings { byOpening[reading.opening] = reading.state }
        let merged = byOpening.map { OpeningReading(opening: $0.key, state: $0.value) }
            .sorted { $0.opening.rawValue < $1.opening.rawValue }
        return ExteriorSnapshot(
            openings: merged,
            isLocked: isLocked ?? previous.isLocked,
            alarmTriggered: alarmTriggered ?? previous.alarmTriggered,
            isTailgateLocked: isTailgateLocked ?? previous.isTailgateLocked,
            reportedAt: reportedAt ?? previous.reportedAt,
            unknownWireFields: unknownWireFields ?? previous.unknownWireFields
        )
    }
}
