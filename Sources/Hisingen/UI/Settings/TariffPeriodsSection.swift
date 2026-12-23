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
            VStack(alignment: .leading, spacing: 8) {
                note(L10n.text("The first matching rate wins over the high-load window. Public holidays count as weekends in Sweden."))
                ForEach(periods) { period in
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text(summary(period)).hisType(.caption).fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 8)
                        Button(L10n.text("Remove")) { onChange(periods.filter { $0.id != period.id }) }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .accessibilityLabel(L10n.format("Remove the rate %@", summary(period)))
                    }
                }
                monthPicker(L10n.text("From month"), selection: $firstMonth)
                monthPicker(L10n.text("Through month"), selection: $lastMonth)
                HStack {
                    Stepper(L10n.format("From %@", Format.clockTime(hour: startHour)), value: $startHour, in: 0...23)
                    Stepper(L10n.format("Until %@", Format.clockTime(hour: endHour % 24)), value: $endHour, in: 1...24)
                }
                Picker(L10n.text("Days"), selection: $days) {
                    ForEach(TariffPeriod.Days.allCases, id: \.self) { Text(dayName($0)).tag($0) }
                }
                HStack {
                    Text(L10n.text("Fee per kWh in hundredths")).hisType(.body)
                    Spacer()
                    HisTextField("0", text: $feeText)
                        .frame(width: 90)
                        .multilineTextAlignment(.trailing)
                        .controlSize(.small)
                        .accessibilityLabel(L10n.text("Fee per kWh in hundredths"))
                }
                Button(L10n.text("Add rate")) {
                    guard let fee else { return }
                    onChange(periods + [TariffPeriod(
                        months: TariffPeriod.months(from: firstMonth, to: lastMonth), startHour: startHour,
                        endHour: endHour, days: days, orePerKwh: fee)])
                    feeText = ""
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(fee == nil)
            }
            .padding(.top, 4)
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body, weight: .medium)
    }

    private func monthName(_ month: Int) -> String {
        var calendar = Calendar(identifier: .gregorian)
        calendar.locale = L10n.displayLocale
        return calendar.shortStandaloneMonthSymbols[month - 1]
    }

    private func monthPicker(_ title: String, selection: Binding<Int>) -> some View {
        Picker(title, selection: selection) {
            ForEach(1...12, id: \.self) { Text(monthName($0)).tag($0) }
        }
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

    private func note(_ text: String) -> some View {
        Text(text).hisType(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
