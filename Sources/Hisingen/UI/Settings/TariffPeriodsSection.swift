import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Grid Tariff → custom: further rates by season, day and hour.
@MainActor
struct TariffPeriodsSection: View {
    let periods: [TariffPeriod]
    let onChange: ([TariffPeriod]) -> Void

    @State private var firstMonth = 1
    @State private var lastMonth = 12
    @State private var startHour = 17
    @State private var endHour = 21
    @State private var days = TariffPeriod.Days.all
    @State private var feeText = ""

    private var fee: Double? {
        NumberParsing.decimal(from: feeText).flatMap { $0 >= 0 && $0 <= 10_000 ? $0 : nil }
    }

    var body: some View {
        DisclosureGroup(L10n.text("More rates by season and day")) {
            VStack(alignment: .leading, spacing: 0) {
                SettingsNote(L10n.text("The first matching rate wins over the high-load window. Public holidays count as weekends in Sweden."))
                ForEach(periods) { period in
                    SettingsRow(summary(period)) {
                        Button(L10n.text("Remove")) { onChange(periods.filter { $0.id != period.id }) }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .accessibilityLabel(L10n.format("Remove the rate %@", summary(period)))
                    }
                }
                SettingsPickerRow(L10n.text("From month"), selection: $firstMonth, options: Array(1...12), label: monthName)
                SettingsPickerRow(L10n.text("Through month"), selection: $lastMonth, options: Array(1...12), label: monthName)
                SettingsRow(L10n.text("Hours")) {
                    HStack(spacing: 6) {
                        SettingsMenuPicker(L10n.text("Start time"), selection: $startHour, options: Array(0...23)) { Format.clockTime(hour: $0) }
                        Text(L10n.text("to")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        SettingsMenuPicker(L10n.text("End time"), selection: $endHour, options: Array(1...24)) { Format.clockTime(hour: $0 % 24) }
                    }
                }
                SettingsPickerRow(L10n.text("Days"), selection: $days, options: Array(TariffPeriod.Days.allCases), label: dayName)
                SettingsRow(L10n.text("Fee per kWh in hundredths")) {
                    HStack(spacing: 8) {
                        HisTextField("0", text: $feeText, label: L10n.text("Fee per kWh in hundredths"))
                            .frame(width: 90)
                            .multilineTextAlignment(.trailing)
                        Button(L10n.text("Add rate"), action: add)
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(fee == nil)
                    }
                }
            }
            .padding(.top, 4)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body)
        .padding(.vertical, SettingsMetrics.rowPadding)
    }

    private func add() {
        guard let fee else { return }
        onChange(periods + [TariffPeriod(
            months: TariffPeriod.months(from: firstMonth, to: lastMonth), startHour: startHour,
            endHour: endHour, days: days, orePerKwh: fee)])
        feeText = ""
    }

    private func monthName(_ month: Int) -> String {
        var calendar = Calendar(identifier: .gregorian)
        calendar.locale = L10n.displayLocale
        return calendar.shortStandaloneMonthSymbols[month - 1]
    }

    private func dayName(_ days: TariffPeriod.Days) -> String {
        switch days {
        case .all: L10n.text("Every day")
        case .weekdays: L10n.text("Weekdays")
        case .weekendsAndHolidays: L10n.text("Weekends and holidays")
        }
    }

    private func summary(_ period: TariffPeriod) -> String {
        let months = period.months.count == 12
            ? "" : period.months.sorted().map(monthName).joined(separator: ", ") + " · "
        return months + "\(Format.clockTime(hour: period.startHour))–\(Format.clockTime(hour: period.endHour % 24)) · "
            + dayName(period.days) + " · " + Format.number(period.orePerKwh, decimals: 1)
    }
}
