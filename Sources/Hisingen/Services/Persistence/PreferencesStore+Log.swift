import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Where the reader left the Log: its page and its period. A custom period is not kept, because its
/// dates belong to the question that was asked.
extension PreferencesStore {
    private static let logPageKey = "log_page_v1"
    private static let logPeriodKey = "log_period_v1"

    var logPage: String? {
        get { d.string(forKey: Self.logPageKey) }
        set { d.set(newValue, forKey: Self.logPageKey) }
    }

    var logPeriod: String? {
        get { d.string(forKey: Self.logPeriodKey) }
        set { d.set(newValue, forKey: Self.logPeriodKey) }
    }
}

/// What the reader set up for each car's Log: trip rules and the charts kept on top.
extension PreferencesStore {
    static let logSettingsKey = "vehicle_log_settings_v1"

    func logSettings(for vin: String) -> LogSettings {
        guard let data = d.dictionary(forKey: Self.logSettingsKey)?[vin.normalizedVIN] as? Data else { return LogSettings() }
        return (try? JSONDecoder().decode(LogSettings.self, from: data)) ?? LogSettings()
    }

    func setLogSettings(_ settings: LogSettings, for vin: String) {
        let key = vin.normalizedVIN
        guard !key.isEmpty else { return }
        guard settings != LogSettings() else {
            Self.removeDictionaryEntry(Self.logSettingsKey, vin: key, from: d)
            return
        }
        guard let data = try? JSONEncoder().encode(settings) else { return }
        var values = d.dictionary(forKey: Self.logSettingsKey) ?? [:]
        values[key] = data
        d.set(values, forKey: Self.logSettingsKey)
    }
}
