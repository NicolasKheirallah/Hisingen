import Foundation
@testable import HisingenSupport

enum DueDateKind: String, CaseIterable, Identifiable, Sendable, Codable {
    case inspection
    case insurance
    case tax

    var id: String { rawValue }

    var title: String {
        switch self {
        case .inspection: return L10n.text("Inspection")
        case .insurance: return L10n.text("Insurance")
        case .tax: return L10n.text("Vehicle tax")
        }
    }
}

/// One upcoming date the reader typed in. There is one per car and kind, so changing or renewing
/// it replaces the row and its reminder instead of adding another.
struct VehicleDueDate: Equatable, Identifiable, Sendable, Codable {
    static let reminderPrefix = "hisingen.due."
    static let reminderLeadDays = 14

    let vin: String
    let kind: DueDateKind
    let dueDate: Date

    var id: String { Self.reminderPrefix + vin + "." + kind.rawValue }

    /// The next renewal is one year after the old date, not after the day the reader renews.
    func renewed(calendar: Calendar = .current) -> VehicleDueDate {
        VehicleDueDate(vin: vin, kind: kind,
                       dueDate: calendar.date(byAdding: .year, value: 1, to: dueDate) ?? dueDate)
    }

    /// 09:00 two weeks ahead. Inside the last two weeks it is the next 09:00, and once the due
    /// day has passed there is nothing left to remind about.
    func reminderDate(now: Date, calendar: Calendar = .current) -> Date? {
        let dueDay = calendar.startOfDay(for: dueDate)
        func nine(_ day: Date) -> Date? { calendar.date(bySettingHour: 9, minute: 0, second: 0, of: day) }
        guard let lead = calendar.date(byAdding: .day, value: -Self.reminderLeadDays, to: dueDay),
              let planned = nine(lead), let last = nine(dueDay) else { return nil }
        if planned > now { return planned }
        guard let today = nine(now),
              let next = today > now ? today : calendar.date(byAdding: .day, value: 1, to: today),
              next <= last else { return nil }
        return next
    }

    func daysLeft(now: Date = Date(), calendar: Calendar = .current) -> Int {
        calendar.dateComponents([.day], from: calendar.startOfDay(for: now),
                                to: calendar.startOfDay(for: dueDate)).day ?? 0
    }
}
