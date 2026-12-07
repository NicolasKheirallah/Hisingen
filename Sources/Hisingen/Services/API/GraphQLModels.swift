import Foundation

struct GraphQLResponse<Payload: Decodable>: Decodable {
    let data: Payload?
    let errors: [GraphQLErrorDTO]?
}

extension GraphQLResponse: Sendable where Payload: Sendable {}

struct GraphQLErrorDTO: Decodable {
    let message: String
    let path: [String]
    let extensions: Extensions?

    struct Extensions: Decodable {
        let code: String?
        let errorType: String?
    }

    var code: String? { extensions?.code ?? extensions?.errorType }

    private enum CodingKeys: String, CodingKey { case message, path, extensions }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        message = (try? container.decode(String.self, forKey: .message)) ?? "GraphQL error"
        extensions = try? container.decode(Extensions.self, forKey: .extensions)
        if var pathContainer = try? container.nestedUnkeyedContainer(forKey: .path) {
            var values: [String] = []
            pathLoop: while !pathContainer.isAtEnd {
                if let value = try? pathContainer.decode(String.self) { values.append(value) }
                else if let value = try? pathContainer.decode(Int.self) { values.append(String(value)) }
                else { break pathLoop }
            }
            path = values
        } else {
            path = []
        }
    }
}

struct FlexibleInt: Decodable {
    let value: Int

    init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if let value = try? container.decode(Int.self) { self.value = value; return }
        // Double-to-Int conversion traps outside Int's representable range (or on NaN/inf);
        // an out-of-range number falls through to the string branch and throws instead.
        if let value = try? container.decode(Double.self), value.isFinite,
           let converted = Int(exactly: value.rounded(.towardZero)) {
            self.value = converted
            return
        }
        if let value = try? container.decode(String.self), let parsed = Int(value) {
            self.value = parsed
            return
        }
        throw DecodingError.typeMismatch(
            Int.self,
            .init(codingPath: decoder.codingPath, debugDescription: "Expected integer-compatible value")
        )
    }
}

struct FlexibleDouble: Decodable {
    let value: Double

    init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if let value = try? container.decode(Double.self) { self.value = value; return }
        if let value = try? container.decode(Int.self) { self.value = Double(value); return }
        if let value = try? container.decode(String.self), let parsed = Double(value) {
            self.value = parsed
            return
        }
        throw DecodingError.typeMismatch(
            Double.self,
            .init(codingPath: decoder.codingPath, debugDescription: "Expected number-compatible value")
        )
    }
}

struct StringOrInt: Decodable {
    let value: String

    init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if let value = try? container.decode(String.self) { self.value = value; return }
        if let value = try? container.decode(Int.self) { self.value = String(value); return }
        throw DecodingError.typeMismatch(
            String.self,
            .init(codingPath: decoder.codingPath, debugDescription: "Expected string-compatible value")
        )
    }
}

struct TimestampDTO: Decodable {
    let seconds: FlexibleInt?

    var date: Date? {
        guard let value = seconds?.value, value > 0 else { return nil }
        return Date(timeIntervalSince1970: TimeInterval(value))
    }
}


struct FlexibleChargingStatus: Decodable {
    let value: String?


    private static let numericMapping: [String: String] = [
        "0": "CHARGING_STATUS_IDLE",
        "1": "CHARGING_STATUS_CHARGING",
        "2": "CHARGING_STATUS_FAULT",
        "3": "CHARGING_STATUS_SCHEDULED",
        "4": "CHARGING_STATUS_DISCHARGING",
        "5": "CHARGING_STATUS_DONE",
        "6": "CHARGING_STATUS_SMART_CHARGING",
    ]

    init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if container.decodeNil() { self.value = nil; return }
        guard let raw = try? container.decode(String.self) else {

            self.value = nil
            return
        }
        if Self.numericMapping.keys.contains(raw) {
            self.value = Self.numericMapping[raw]
        } else {
            self.value = raw
        }
    }
}


struct TelematicsPayloadDTO: Decodable {
    let carTelematicsV2: TelematicsDTO?
}


struct TelematicsDTO: Decodable {
    let battery: [BatteryDTO]?
    let odometer: [OdometerDTO]?
    let health: [HealthDTO]?
}

struct BatteryDTO: Decodable {

    let vin: String?

    let batteryChargeLevelPercentage: FlexibleDouble?

    let estimatedDistanceToEmptyKm: FlexibleInt?


    let chargingStatusV2: FlexibleChargingStatus?


    let estimatedChargingTimeToFullMinutes: FlexibleInt?

    /// Backend-reported usable pack capacity in kWh (observed 78.0 on a MY2023 Polestar 2).
    /// Feeds `VehicleState.reportedBatteryCapacityKwh`, which anchors battery-health estimates
    /// and charge-energy calculations to the provider's own figure instead of a model table.
    let reportedBatteryCapacityKwh: FlexibleDouble?

    let timestamp: TimestampDTO?
}

struct OdometerDTO: Decodable {

    let vin: String?

    let odometerMeters: FlexibleInt?

    let timestamp: TimestampDTO?
}

struct HealthDTO: Decodable {

    let vin: String?

    let daysToService: FlexibleInt?

    let distanceToServiceKm: FlexibleInt?

    let serviceWarning: String?

    let brakeFluidLevelWarning: String?

    let engineCoolantLevelWarning: String?

    let oilLevelWarning: String?

    let timestamp: TimestampDTO?
}

struct ConsumerCarsPayloadDTO: Decodable {
    let getConsumerCarsV2: [ConsumerCarDTO]?
}

struct ConsumerCarDTO: Decodable {
    let vin: String?
    let internalVehicleIdentifier: String?
    let modelName: String?
    let modelYear: StringOrInt?
    let registrationNo: String?
    let pno34: String?
    let structureWeek: StringOrInt?

    init(vin: String?, internalVehicleIdentifier: String? = nil,
         modelName: String?, modelYear: StringOrInt?, registrationNo: String?,
         pno34: String?, structureWeek: StringOrInt?) {
        self.vin = vin
        self.internalVehicleIdentifier = internalVehicleIdentifier
        self.modelName = modelName
        self.modelYear = modelYear
        self.registrationNo = registrationNo
        self.pno34 = pno34
        self.structureWeek = structureWeek
    }

    private enum CodingKeys: String, CodingKey {
        case vin, internalVehicleIdentifier, modelName, modelYear
        case registrationNo, pno34, structureWeek
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        vin = try container.decodeIfPresent(String.self, forKey: .vin)
        internalVehicleIdentifier = try container.decodeIfPresent(String.self, forKey: .internalVehicleIdentifier)
        modelName = try container.decodeIfPresent(String.self, forKey: .modelName)
        modelYear = try container.decodeIfPresent(StringOrInt.self, forKey: .modelYear)
        registrationNo = try container.decodeIfPresent(String.self, forKey: .registrationNo)
        pno34 = try container.decodeIfPresent(String.self, forKey: .pno34)
        structureWeek = try container.decodeIfPresent(StringOrInt.self, forKey: .structureWeek)
    }
}

struct AppBackendCarsPayloadDTO: Decodable {
    let vdms: VDMSCarsDTO?
}

struct VDMSCarsDTO: Decodable {
    let getVehiclesInformation: [AppBackendCarDTO]?
}

struct AppBackendCarDTO: Decodable {
    let vin: String?
    let internalVehicleIdentifier: String?
    let registrationNo: String?
    let modelYear: StringOrInt?
    let content: Content?

    struct Content: Decodable {
        let model: Model?
    }

    struct Model: Decodable {
        let name: String?
    }

    var consumerCar: ConsumerCarDTO {
        ConsumerCarDTO(
            vin: vin,
            internalVehicleIdentifier: internalVehicleIdentifier,
            modelName: content?.model?.name,
            modelYear: modelYear,
            registrationNo: registrationNo,
            pno34: nil,
            structureWeek: nil
        )
    }
}

struct UserInfoDTO: Decodable {
    let givenName: String?
    let firstName: String?
    let market: String?

    private enum CodingKeys: String, CodingKey {
        case givenName = "given_name"
        case firstName = "firstname"
        case market
    }
}

struct TokenResponseDTO: Decodable, Sendable {
    let accessToken: String
    let refreshToken: String?
    let expiresIn: Int
    /// `token_type` from the IdP response. Always `Bearer` in practice; captured so a change
    /// in grant type (e.g. a switch to DPoP-style tokens) becomes visible in diagnostics
    /// instead of silently ignored.
    let tokenType: String?
    /// OIDC identity token. Present in live responses but unused for vehicle calls; captured
    /// so its presence/absence is diagnosable. Never persisted or logged.
    let idToken: String?

    private enum CodingKeys: String, CodingKey {
        case accessToken = "access_token"
        case refreshToken = "refresh_token"
        case expiresIn = "expires_in"
        case tokenType = "token_type"
        case idToken = "id_token"
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        accessToken = try container.decode(String.self, forKey: .accessToken)
        refreshToken = try container.decodeIfPresent(String.self, forKey: .refreshToken)
        expiresIn = try container.decode(FlexibleInt.self, forKey: .expiresIn).value
        tokenType = try container.decodeIfPresent(String.self, forKey: .tokenType)
        idToken = try container.decodeIfPresent(String.self, forKey: .idToken)
    }
}

/// The JSON body of a GraphQL POST. `variables` is left out entirely when nil.
struct GraphQLRequestBody<Variables: Encodable>: Encodable {
    let query: String
    var variables: Variables?
}

/// Stands in for "no variables" where a generic `Variables` type has to be named.
struct NoVariables: Encodable {}

/// Variables for the telematics query: the VINs to read.
struct VINListVariables: Encodable {
    let vins: [String]
}

/// The VDMS lookup against the app backend, shaped like the Polestar app's own Apollo request.
struct AppBackendRequest: Encodable {
    let operationName: String
    let query: String
    var variables = NoVariables()
    let extensions: Extensions

    struct Extensions: Encodable {
        let clientLibrary: ClientLibrary
    }

    struct ClientLibrary: Encodable {
        let name: String
        let version: String
    }
}

struct CarImagesPayloadDTO: Decodable {
    let getCarImages: CarImagesDTO?
}

/// The render lookup sent to Polestar's public image API. The field and argument names come from
/// the server's schema; the operation name, variable names and layout are ours.
struct CarImagesRequest: Encodable {
    static let document = """
    query GetCarImages($pno: String!, $week: String!, $year: String!, $locale: String) {
      getCarImages(pno34: $pno, structureWeek: $week, modelYear: $year, locale: $locale) {
        transparent { url angle }
        opaque { url angle }
      }
    }
    """

    struct Variables: Encodable {
        let pno: String
        let week: String
        let year: String
        let locale: String
    }

    let query = CarImagesRequest.document
    let variables: Variables

    init(pno34: String, structureWeek: String, modelYear: String, locale: String = "en-GB") {
        variables = Variables(pno: pno34, week: structureWeek, year: modelYear, locale: locale)
    }

    /// A POST to `endpoint` that carries this lookup as JSON and the public API key.
    func urlRequest(endpoint: URL, apiKey: String) throws -> URLRequest {
        var request = URLRequest(url: endpoint)
        request.httpMethod = "POST"
        request.allHTTPHeaderFields = ["Content-Type": "application/json", "x-api-key": apiKey]
        request.httpBody = try JSONEncoder().encode(self)
        return request
    }
}

/// Studio renders for one car. The selection rule (transparent first, then the user's angle)
/// is the part worth testing, so it lives here rather than inline in the fetch.
struct CarImagesDTO: Decodable {
    let transparent: [CarImageDTO]?
    let opaque: [CarImageDTO]?

    /// Transparent renders when there are any, otherwise opaque ones.
    var pool: [CarImageDTO] {
        let transparent = transparent ?? []
        return transparent.isEmpty ? (opaque ?? []) : transparent
    }

    /// The requested angle, then front three-quarter (1), then side (0), then anything.
    static func preferred(in pool: [CarImageDTO], angle: Int) -> CarImageDTO? {
        pool.first { $0.angle == angle }
            ?? pool.first { $0.angle == 1 }
            ?? pool.first { $0.angle == 0 }
            ?? pool.first
    }
}

struct CarImageDTO: Decodable {
    let url: String?
    let angle: Int?

    /// Only HTTPS render URLs are fetched.
    var httpsURL: URL? {
        guard let url = url.flatMap(URL.init(string:)), url.scheme == "https" else { return nil }
        return url
    }

    private enum CodingKeys: String, CodingKey { case url, angle }

    // One render with an odd field must not drop the whole list.
    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        url = try? container.decode(String.self, forKey: .url)
        angle = try? container.decode(Int.self, forKey: .angle)
    }

    init(url: String?, angle: Int?) {
        self.url = url
        self.angle = angle
    }
}
