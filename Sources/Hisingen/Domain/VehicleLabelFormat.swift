import Foundation
@testable import HisingenSupport

enum VehicleLabelFormat: String, CaseIterable, Codable, Sendable {
    case registration = "registration"
    case nickname = "nickname"
    case modelAndYear = "model-and-year"
    case modelOnly = "model-only"
    case nicknameAndRegistration = "nickname-and-registration"
    case registrationAndModel = "registration-and-model"

    var title: String {
        switch self {
        case .registration: return L10n.text("Registration / License Plate")
        case .nickname: return L10n.text("Nickname")
        case .modelAndYear: return L10n.text("Model Name & Year")
        case .modelOnly: return L10n.text("Model Name Only")
        case .nicknameAndRegistration: return L10n.text("Nickname & Registration")
        case .registrationAndModel: return L10n.text("Registration & Model")
        }
    }
}
