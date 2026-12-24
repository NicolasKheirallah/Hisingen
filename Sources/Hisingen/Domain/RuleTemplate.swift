import Foundation
@testable import HisingenSupport

/// A rule that can be added ready-made. It is always added switched off.
enum RuleTemplate: String, CaseIterable, Identifiable, Sendable {
    case lockOnLeaving, warmWeekdays, tellWhenChargingStops

    var id: String { rawValue }

    var title: String {
        switch self {
        case .lockOnLeaving: return L10n.text("Lock when the car leaves")
        case .warmWeekdays: return L10n.text("Start climate on weekday mornings")
        case .tellWhenChargingStops: return L10n.text("Tell me when charging stops")
        }
    }

    var timing: String {
        switch self {
        case .lockOnLeaving: return L10n.text("When the car leaves any saved charge location")
        case .warmWeekdays: return L10n.text("Monday to Friday at 07:00")
        case .tellWhenChargingStops: return L10n.text("When a reading shows that charging ended")
        }
    }

    /// What the rule will need once it is switched on.
    var needs: String {
        switch self {
        case .lockOnLeaving: return L10n.text("Vehicle location and remote locks")
        case .warmWeekdays: return L10n.text("Remote climate")
        case .tellWhenChargingStops: return L10n.text("Notifications")
        }
    }
}
