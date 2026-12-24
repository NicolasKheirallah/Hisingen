import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension PreferencesStore {
    /// What a business kilometre is worth, in the reader's currency. Rates differ by country, year
    /// and employer, so there is no default.
    var mileageRatePerKm: Double? {
        get { (d.object(forKey: "mileage_rate_per_km") as? Double).flatMap { $0 > 0 ? $0 : nil } }
        set {
            if let newValue, newValue > 0 { d.set(newValue, forKey: "mileage_rate_per_km") }
            else { d.removeObject(forKey: "mileage_rate_per_km") }
        }
    }

    /// Which window the recurring report covers. Off until the reader asks for it: a periodic
    /// banner is a commitment, not a default.
    static let recurringReportCadenceKey = "recurring_report_cadence_v1"
    /// The last window each vehicle was reported for: VIN → `ReportPeriod.key`.
    static let recurringReportLastPeriodKey = "recurring_report_last_period_v1"

    var recurringReportEnabled: Bool {
        get { d.bool(forKey: "recurring_report_enabled") }
        set { d.set(newValue, forKey: "recurring_report_enabled") }
    }

    var recurringReportCadence: ReportCadence {
        get {
            guard let raw = d.string(forKey: Self.recurringReportCadenceKey),
                  let cadence = ReportCadence(rawValue: raw) else { return .monthly }
            return cadence
        }
        set { d.set(newValue.rawValue, forKey: Self.recurringReportCadenceKey) }
    }

    /// The window key already reported for this vehicle, so a relaunch cannot repeat it.
    func recurringReportLastPeriod(for vin: String) -> String? {
        let key = vin.normalizedVIN
        guard !key.isEmpty,
              let all = map(Self.recurringReportLastPeriodKey) as [String: String]? else {
            return nil
        }
        return all[key]
    }

    func setRecurringReportLastPeriod(_ periodKey: String?, for vin: String) {
        let key = vin.normalizedVIN
        guard !key.isEmpty else { return }
        var all: [String: String] = map(Self.recurringReportLastPeriodKey) ?? [:]
        if let periodKey { all[key] = periodKey } else { all.removeValue(forKey: key) }
        d.set(all, forKey: Self.recurringReportLastPeriodKey)
    }

    /// Where each finished report is also written as a file. Empty when the reader chose none.
    /// The path is this Mac's, so it stays out of settings exports.
    var recurringReportFolder: String {
        get { d.string(forKey: "recurring_report_folder") ?? "" }
        set { d.set(newValue, forKey: "recurring_report_folder") }
    }

    /// The window last written to the folder, and the window whose failure was last announced.
    func recurringReportSavedPeriod(for vin: String) -> String? {
        (map("recurring_report_saved_period") as [String: String]?)?[vin.normalizedVIN]
    }

    func setRecurringReportSavedPeriod(_ periodKey: String?, for vin: String) {
        var all: [String: String] = map("recurring_report_saved_period") ?? [:]
        all[vin.normalizedVIN] = periodKey
        d.set(all, forKey: "recurring_report_saved_period")
    }

    var recurringReportFolderWarning: String {
        get { d.string(forKey: "recurring_report_folder_warning") ?? "" }
        set { d.set(newValue, forKey: "recurring_report_folder_warning") }
    }
}
