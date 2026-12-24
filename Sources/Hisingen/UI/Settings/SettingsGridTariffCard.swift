import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings, Electricity: what the grid company charges per kWh on top of Tibber's price. Optional. It
/// shows only with Tibber connected, because Tibber's price is the one that leaves the grid fee out.
///
/// The tariff can be a flat fee, Vattenfall Eldistribution's 2026 single or time tariff, or a custom
/// time-of-use schedule. Every figure the app shows with a grid fee reads this one tariff.
@MainActor
struct SettingsGridTariffCard: View {
    @ObservedObject var model: HomeChargingModel
    var onOpenSupplier: (() -> Void)? = nil

    @State private var flatText = ""
    @State private var peakText = ""
    @State private var offPeakText = ""
    @State private var fixedText = ""
    @State private var peakRateText = ""
    @State private var comparison: TariffComparison?

    private var tariff: GridTariff { model.gridTariff }
    @State private var peakFeeFrom = Date()
    @State private var tariffFileMessage: String?

    var body: some View {
        if model.tibberHome != nil {
            SettingsCard(
                L10n.text("Grid Tariff"),
                note: L10n.text("Optional. What your grid company charges per kWh on top of Tibber's price. The planner, charger sessions and the house-load costs use it.")
            ) {
                regionPicker
                if let suggested = suggestedRegion { regionOffer(suggested) }
                if !tariff.region.hasPublishedRates { noRatesNotice }
                kindPicker
                if tariff.isPreset { presetRows }
                if tariff.isPreset, !tariff.belongsToGridCompany(model.tibberHome?.gridCompany) { operatorNotice }
                if tariff.kind == .flat { flatRow }
                if tariff.kind == .custom { customRows }
                if tariff.kind != .none { fixedFeeRow }
                if tariff.hasFee { nowRow }
                if tariff.isStale() { staleNotice }
                if Self.comparesTariffs(tariff.kind) { comparisonRows }
                tariffFileRows
            }
            .onAppear(perform: loadFields)
            .task(id: comparisonKey) { await loadComparison() }
        } else if let onOpenSupplier {
            SettingsCard(L10n.text("Grid Tariff"), note: L10n.text("Connect Tibber first: its price is the one that leaves the grid fee out.")) {
                NavigationRow(title: L10n.text("Electricity Supplier"), action: onOpenSupplier).settingsNavigationRow()
            }
        }
    }

    private var comparisonKey: String { "\(tariff.region.rawValue)/\(tariff.kind.rawValue)" }

    // MARK: Units

    private var isSwedishMarket: Bool { tariff.region == .sweden }

    /// The hundredth of a currency unit this market prints on its invoice. Sweden keeps the wording
    /// the app already ships in every language, because it is the market with published rates.
    private var feeUnitWord: String { tariff.region.feeUnitWord }

    // MARK: Country

    private var regionPicker: some View {
        SettingsPickerRow(L10n.text("Grid Tariff Country"), selection: regionBinding,
                          options: Array(GridTariffRegion.allCases)) { $0.displayName }
    }

    private var regionBinding: Binding<GridTariffRegion> {
        Binding(get: { tariff.region }, set: { chooseRegion($0) })
    }

    private func chooseRegion(_ region: GridTariffRegion) {
        guard region != tariff.region else { return }
        model.updateGridTariff(tariff.moved(to: region))
        loadFields()
    }

    /// The fuse the reader picked, else the one Tibber reports for the home, else the usual default.
    private var defaultFuseAmps: Int {
        tariff.fuseAmps ?? model.tibberHome?.mainFuseSize ?? 25
    }

    /// A preset is one company's price list. Applying it to another operator's meter is a wrong
    /// number in every cost the app shows, so it says so instead of staying quiet.
    private var operatorNotice: some View {
        Text(L10n.format("These prices are %@'s, but your grid company is %@. Check them against your invoice, or enter your own as a custom tariff.",
                         tariff.presetOperatorName ?? "", model.tibberHome?.gridCompany ?? ""))
            .hisType(.label).foregroundStyle(HisingenTheme.ink)
            .padding(9)
            .frame(maxWidth: .infinity, alignment: .leading)
            .hisNotice(HisingenTheme.semanticWarning)
            .padding(.vertical, 6)
    }

    /// The market the connected Tibber home sits in, when it differs from the one the tariff is
    /// priced in. Tibber reports the home's time zone, so this needs no answer from the reader.
    private var suggestedRegion: GridTariffRegion? {
        guard let region = GridTariffRegion.matching(timeZoneIdentifier: model.tibberHome?.timeZone),
              region != tariff.region else { return nil }
        return region
    }

    /// Offered rather than applied: crossing a border clears the rates, so the reader asks for it.
    private func regionOffer(_ region: GridTariffRegion) -> some View {
        SettingsNotice(symbol: "mappin.and.ellipse", title: L10n.format("Tibber puts this home in %@", region.displayName),
                       tint: HisingenTheme.accent, button: L10n.text("Use")) { chooseRegion(region) }
            .padding(.vertical, 6)
    }

    private var noRatesNotice: some View {
        Text(L10n.format("No published grid rates for %@ in this build. Copy the fee from your invoice and enter it as a custom tariff.",
                         tariff.region.displayName))
            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted).fixedSize(horizontal: false, vertical: true)
            .padding(9)
            .frame(maxWidth: .infinity, alignment: .leading)
            .hisNotice(HisingenTheme.inkMuted)
            .padding(.vertical, 6)
    }

    // MARK: Kind

    private var kindBinding: Binding<GridTariff.Kind> {
        Binding(get: { tariff.kind }, set: { choose($0) })
    }

    private var kindPicker: some View {
        SettingsRow(L10n.text("Tariff")) {
            Picker("", selection: kindBinding) {
                Text(L10n.text("No grid fee")).tag(GridTariff.Kind.none)
                Text(L10n.text("Flat fee")).tag(GridTariff.Kind.flat)
                // Each market gets only the preset whose published rates belong to it. Norway is
                // the one market beyond Sweden the tariff model can express; Denmark needs three
                // periods, Germany has no national tariff and the Netherlands bills capacity.
                switch tariff.region {
                case .sweden:
                    Text(L10n.text("Vattenfall single tariff (E4)")).tag(GridTariff.Kind.vattenfallSingle)
                    Text(L10n.text("Vattenfall time tariff (T4)")).tag(GridTariff.Kind.vattenfallTime)
                    Text(L10n.text("Ellevio fuse tariff")).tag(GridTariff.Kind.ellevioSweden)
                    Text(L10n.text("Göteborg Energi, house")).tag(GridTariff.Kind.goteborgHouse)
                    Text(L10n.text("Göteborg Energi, apartment")).tag(GridTariff.Kind.goteborgApartment)
                case .norway:
                    Text(L10n.text("Elvia day and night tariff")).tag(GridTariff.Kind.elviaNorway)
                case .denmark:
                    Text(L10n.text("Radius Elnet C-tariff")).tag(GridTariff.Kind.radiusDenmark)
                case .germany:
                    Text(L10n.text("German Netzentgelte template")).tag(GridTariff.Kind.germanStandard)
                case .netherlands:
                    Text(L10n.text("Liander capacity tariff")).tag(GridTariff.Kind.lianderNetherlands)
                }
                Text(L10n.text("Custom time-of-use")).tag(GridTariff.Kind.custom)
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("Grid tariff"))
            .controlSize(.small)
            .fixedSize()
        }
    }

    private func choose(_ kind: GridTariff.Kind) {
        guard kind != tariff.kind else { return }
        let current = tariff
        var next: GridTariff
        switch kind {
        case .none:
            next = .none
        case .flat:
            next = .flat(orePerKwh: current.offPeakOrePerKwh)
            next.kind = .flat
            // Switching here used to zero the fixed fee the field row keeps, so a flat tariff lost
            // the yearly figure the moment it was chosen.
            next.fixedKrPerYear = current.fixedKrPerYear
        case .vattenfallSingle, .vattenfallTime:
            next = .vattenfall(kind, fuseAmps: current.fuseAmps ?? defaultFuseAmps)
        case .ellevioSweden:
            next = .ellevio(fuseAmps: current.fuseAmps ?? defaultFuseAmps)
        case .goteborgHouse, .goteborgApartment:
            next = .goteborg(kind)
        case .elviaNorway:
            // Market-owned presets carry their own region, so return directly.
            next = .elvia()
            model.updateGridTariff(next)
            loadFields()
            return
        case .radiusDenmark:
            next = .radiusDenmark()
            model.updateGridTariff(next)
            loadFields()
            return
        case .germanStandard:
            next = .germanStandard()
            model.updateGridTariff(next)
            loadFields()
            return
        case .lianderNetherlands:
            next = .lianderNetherlands()
            model.updateGridTariff(next)
            loadFields()
            return
        case .custom:
            next = current
            next.kind = .custom
            next.priceYear = nil
            if !current.isTimeVarying {
                // Start from what is shown, so switching to custom never loses the rate already entered.
                next.peakMonths = GridTariff.winterMonths
                next.peakStartHour = 6
                next.peakEndHour = 22
                next.peakWeekdaysOnly = true
            }
        }
        // The Swedish factories build a Swedish tariff, so the market is put back over the top.
        // Elvia returned above with its own market.
        next.region = current.region
        model.updateGridTariff(next)
        loadFields()
    }

    // MARK: Presets

    private var presetRows: some View {
        VStack(spacing: 4) {
            if let year = tariff.priceYear {
                KVRow(L10n.text("Prices"), L10n.format("From %d, VAT included", year))
            }
            if let peak = tariff.capacityPeak {
                KVRow(
                    L10n.text("Power Peak Fee"),
                    L10n.format("%@ %@/kW · top %d", Format.number(peak.ratePerKw, decimals: 2), tariff.region.currencySymbol, peak.topPeaksCount)
                )
            }
            KVRow(tariff.isTimeVarying ? L10n.text("High-load time") : L10n.text("Transfer fee"), perKwh(tariff.peakOrePerKwh))
            if tariff.isTimeVarying {
                KVRow(L10n.text("Other time"), perKwh(tariff.offPeakOrePerKwh))
            }
            if tariff.region == .sweden, tariff.kind != .goteborgHouse, tariff.kind != .goteborgApartment {
                SettingsPickerRow(L10n.text("Main fuse"), selection: fuseBinding, options: GridTariff.vattenfallFuseSizes) { Format.amps($0) }
            }
        }
        .padding(.vertical, 6)
    }

    /// A per-kWh fee in the hundredth of the currency this market prints on its invoice.
    private func perKwh(_ value: Double) -> String { Self.perKwh(value, region: tariff.region) }

    static func perKwh(_ value: Double, region: GridTariffRegion) -> String {
        let fee = Format.number(value, decimals: 1)
        return region == .sweden ? L10n.format("%@ öre/kWh", fee) : L10n.format("%@ %@/kWh", fee, region.feeUnitWord)
    }

    private var fuseBinding: Binding<Int> {
        Binding(get: { defaultFuseAmps }, set: { amps in
            var next = tariff.kind == .ellevioSweden
                ? GridTariff.ellevio(fuseAmps: amps) : .vattenfall(tariff.kind, fuseAmps: amps)
            next.region = tariff.region
            model.updateGridTariff(next)
            loadFields()
        })
    }

    // MARK: Flat and custom

    private var flatRow: some View {
        fieldRow(isSwedishMarket ? L10n.text("Fee, öre per kWh") : L10n.format("Fee, %@ per kWh", feeUnitWord), text: $flatText) { value in
            var next = GridTariff.flat(orePerKwh: value)
            next.kind = .flat
            next.fixedKrPerYear = tariff.fixedKrPerYear
            model.updateGridTariff(next)
        }
    }

    private var customRows: some View {
        VStack(alignment: .leading, spacing: 0) {
            fieldRow(highLoadFeeTitle, text: $peakText) { value in update { $0.peakOrePerKwh = value } }
            fieldRow(otherTimeFeeTitle, text: $offPeakText) { value in update { $0.offPeakOrePerKwh = value } }
            SettingsRow(L10n.text("High-load hours")) {
                HStack(spacing: 6) {
                    SettingsMenuPicker(L10n.text("High-load starts at hour"), selection: hourBinding(\.peakStartHour),
                                       options: Array(0..<max(tariff.peakEndHour, 1))) { Format.clockTime(hour: $0) }
                    Text(L10n.text("to")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    SettingsMenuPicker(L10n.text("High-load ends at hour"), selection: hourBinding(\.peakEndHour),
                                       options: Array(min(tariff.peakStartHour + 1, 24)...24)) { Format.clockTime(hour: $0 % 24) }
                }
            }
            VStack(alignment: .leading, spacing: 6) {
                Text(L10n.text("High-load months")).hisType(.body).foregroundStyle(HisingenTheme.ink)
                monthChips
            }
            .padding(.vertical, SettingsMetrics.rowPadding)
            peakFeeRows
            TariffPeriodsSection(periods: tariff.extraPeriods ?? []) { periods in
                update { $0.extraPeriods = periods.isEmpty ? nil : periods }
            }
            SettingsToggleRow(
                L10n.text("Weekdays only"),
                detail: isSwedishMarket ? L10n.text("The public holidays Swedish grid companies name, such as Christmas Eve and Good Friday, are not high-load.") : nil,
                isOn: Binding(get: { tariff.peakWeekdaysOnly }, set: { value in update { $0.peakWeekdaysOnly = value } }))
        }
    }

    @ViewBuilder
    private var peakFeeRows: some View {
        if tariff.capacityPeak != nil || tariff.capacityPeakHistory != nil {
            SettingsRow(L10n.text("Peak fee changes apply from")) {
                DatePicker("", selection: $peakFeeFrom, displayedComponents: .date)
                    .labelsHidden()
                    .controlSize(.small)
                    .accessibilityLabel(L10n.text("Peak fee changes apply from"))
            }
        }
        ForEach(tariff.capacityPeakHistory ?? [], id: \.until) { earlier in
            let fee = earlier.tariff.map {
                L10n.format("%@ %@/kW · top %d", Format.number($0.ratePerKw, decimals: 2),
                            tariff.region.currencySymbol, $0.topPeaksCount)
            } ?? L10n.text("No peak fee")
            KVRow(L10n.format("Before %@", Format.dateFormatter.string(from: earlier.until)), fee)
        }
        fieldRow(L10n.format("Power-peak fee, %@ per kW a month", tariff.region.currencySymbol), text: $peakRateText) { value in
            update { next in
                guard value > 0 else { next.capacityPeak = nil; return }
                var peak = next.capacityPeak ?? CapacityPeakTariff(
                    ratePerKw: value, topPeaksCount: 3, nightDiscountFactor: 1, nightStartHour: 22, nightEndHour: 6)
                peak.ratePerKw = value
                next.capacityPeak = peak
            }
        }
        if let peak = tariff.capacityPeak {
            SettingsPickerRow(L10n.text("Highest days averaged"), selection: Binding(
                get: { peak.topPeaksCount }, set: { count in update { $0.capacityPeak?.topPeaksCount = count } }),
                              options: Array(1...31)) { Format.count($0) }
        }
    }

    private func hourBinding(_ path: WritableKeyPath<GridTariff, Int>) -> Binding<Int> {
        Binding(get: { tariff[keyPath: path] }, set: { hour in update { $0[keyPath: path] = hour } })
    }

    private var monthChips: some View {
        let symbols = monthSymbols
        return LazyVGrid(columns: Array(repeating: GridItem(.flexible(minimum: 36), spacing: 6), count: 6), alignment: .leading, spacing: 6) {
            ForEach(1...12, id: \.self) { month in
                let selected = tariff.peakMonths.contains(month)
                Button {
                    update { value in
                        if selected { value.peakMonths.remove(month) } else { value.peakMonths.insert(month) }
                    }
                } label: {
                    VStack(spacing: 2) {
                        Text(symbols[month - 1]).hisType(.label, weight: selected ? .semibold : .regular)
                            .foregroundStyle(selected ? HisingenTheme.ink : HisingenTheme.inkMuted)
                        Rectangle().fill(selected ? HisingenTheme.ink : Color.clear).frame(height: 2)
                    }
                    .frame(maxWidth: .infinity, minHeight: 28)
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(symbols[month - 1])
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
    }

    private var monthSymbols: [String] {
        var calendar = Calendar(identifier: .gregorian)
        calendar.locale = L10n.displayLocale
        let formatter = DateFormatter()
        formatter.calendar = calendar
        formatter.locale = L10n.displayLocale
        return formatter.shortStandaloneMonthSymbols ?? (1...12).map(String.init)
    }

    // MARK: Fixed fee, now, notices

    private var fixedFeeRow: some View {
        VStack(alignment: .leading, spacing: 4) {
            fieldRow(isSwedishMarket
                     ? L10n.text("Fixed fee, kr per year")
                     : L10n.format("Fixed fee, %@ per year", tariff.region.currencySymbol),
                     text: $fixedText) { value in
                update { $0.fixedKrPerYear = value > 0 ? value : nil }
            }
            if let fixed = tariff.fixedKrPerYear {
                let amount = Format.number(fixed / 12, decimals: 0)
                Text(isSwedishMarket
                     ? L10n.format("About %@ kr a month. For reference only, it is in no per-kWh figure.", amount)
                     : L10n.format("About %@ %@ a month. For reference only, it is in no per-kWh figure.",
                                   amount, tariff.region.currencySymbol))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    /// The fee in force this minute, so a wrong window or month shows up straight away.
    private var nowRow: some View {
        TimelineView(.periodic(from: .now, by: 60)) { context in
            KVRow(L10n.text("Right now"), nowText(at: context.date))
        }
    }

    private func nowText(at date: Date) -> String {
        let fee = Format.number(tariff.feePerKwh(at: date) * 100, decimals: 1)
        guard tariff.isTimeVarying, let next = tariff.nextChange(after: date) else {
            return isSwedishMarket
                ? L10n.format("%@ öre/kWh", fee)
                : L10n.format("%@ %@/kWh", fee, feeUnitWord)
        }
        let calendar = tariff.region.calendar
        let when = calendar.isDate(next, inSameDayAs: date)
            ? Format.shortTime(date: next)
            : "\(Format.shortDate(date: next)) \(Format.shortTime(date: next))"
        guard isSwedishMarket else {
            return tariff.isPeak(at: date)
                ? L10n.format("%@ %@/kWh, high-load until %@", fee, feeUnitWord, when)
                : L10n.format("%@ %@/kWh, other time until %@", fee, feeUnitWord, when)
        }
        return tariff.isPeak(at: date)
            ? L10n.format("%@ öre/kWh, high-load until %@", fee, when)
            : L10n.format("%@ öre/kWh, other time until %@", fee, when)
    }

    private var staleNotice: some View {
        Text(L10n.format("These prices are from %d. Grid companies change them each January, so check your invoice.",
                         tariff.priceYear ?? 0))
            .hisType(.label).foregroundStyle(HisingenTheme.ink)
            .padding(9)
            .frame(maxWidth: .infinity, alignment: .leading)
            .hisNotice(HisingenTheme.semanticWarning)
            .padding(.vertical, 6)
    }

    // MARK: Comparison

    @ViewBuilder
    private var comparisonRows: some View {
        if let comparison {
            PanelRule()
            VStack(spacing: 4) {
                KVRow(L10n.format("Single tariff, last %d days", comparison.days), Format.currency(comparison.singleSek, symbol: tariff.region.currencySymbol, decimals: 0),
                      info: L10n.text("Transfer fees only, worked out on your own hourly readings from Tibber."))
                KVRow(L10n.format("Time tariff, last %d days", comparison.days), Format.currency(comparison.timeSek, symbol: tariff.region.currencySymbol, decimals: 0))
            }
            Text(comparisonNote(comparison))
                .hisType(.label).foregroundStyle(HisingenTheme.inkMuted).fixedSize(horizontal: false, vertical: true)
        }
    }

    private func comparisonNote(_ value: TariffComparison) -> String {
        let single = GridTariff.vattenfall(.vattenfallSingle)
        let time = GridTariff.vattenfall(.vattenfallTime)
        let spread = time.peakOrePerKwh - time.offPeakOrePerKwh
        let breakEven = spread > 0 ? (single.offPeakOrePerKwh - time.offPeakOrePerKwh) / spread : 0
        return L10n.format("%d%% of your energy fell in high-load time. The time tariff costs less below %d%%, and is always cheaper outside November to March. A change applies for at least a year, so look at a full year first.",
                           Int((value.highLoadShare * 100).rounded()), Int((breakEven * 100).rounded()))
    }

    static func comparesTariffs(_ kind: GridTariff.Kind) -> Bool { kind == .vattenfallSingle || kind == .vattenfallTime }

    private func loadComparison() async {
        // Both sides of the comparison are Vattenfall's prices, so it answers nothing for anyone else.
        guard Self.comparesTariffs(tariff.kind) else { comparison = nil; return }
        let to = Date()
        let from = to.addingTimeInterval(-31 * 86_400)
        guard let hours = await model.houseConsumption(from: from, to: to) else { comparison = nil; return }
        comparison = TariffAdvisor.compare(hours: hours, single: .vattenfall(.vattenfallSingle, fuseAmps: defaultFuseAmps),
                                           time: .vattenfall(.vattenfallTime, fuseAmps: defaultFuseAmps))
    }

    // MARK: Field plumbing

    private func fieldRow(_ title: String, text: Binding<String>, commit: @escaping (Double) -> Void) -> some View {
        SettingsRow(title) {
            TextField("", text: text)
                .hisField().frame(width: 90).multilineTextAlignment(.trailing)
                .accessibilityLabel(title)
                .onChange(of: text.wrappedValue) { _, value in
                    let cleaned = value.replacingOccurrences(of: ",", with: ".").trimmingCharacters(in: .whitespaces)
                    if cleaned.isEmpty { commit(0); return }
                    if let number = Double(cleaned), number.isFinite, number >= 0 { commit(number) }
                }
        }
    }

    private var highLoadFeeTitle: String {
        isSwedishMarket
            ? L10n.text("High-load fee, öre per kWh")
            : L10n.format("High-load fee, %@ per kWh", feeUnitWord)
    }

    private var otherTimeFeeTitle: String {
        isSwedishMarket
            ? L10n.text("Other time fee, öre per kWh")
            : L10n.format("Other time fee, %@ per kWh", feeUnitWord)
    }

    @ViewBuilder
    private var tariffFileRows: some View {
        ForEach(tariff.earlierRates ?? [], id: \.until) { earlier in
            KVRow(L10n.format("Before %@", Format.dateFormatter.string(from: earlier.until)),
                  L10n.format("%@ öre/kWh", Format.number(earlier.peakOrePerKwh, decimals: 1)))
        }
        HStack {
            Spacer(minLength: 0)
            Button(L10n.text("Import tariff file…"), action: importTariffFile)
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        }
        .padding(.vertical, SettingsMetrics.rowPadding)
        if let tariffFileMessage { SettingsNote(tariffFileMessage) }
    }

    private func importTariffFile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        guard let data = try? Data(contentsOf: url, options: .mappedIfSafe) else {
            tariffFileMessage = TariffUpdate.Rejection.unreadable.message
            return
        }
        switch TariffUpdate.apply(data, to: tariff) {
        case .success(let (next, start)):
            model.updateGridTariff(next, peakFeeFrom: start)
            loadFields()
            tariffFileMessage = L10n.format("New rates from %@. Earlier days keep the old ones.",
                                            Format.dateFormatter.string(from: start))
        case .failure(let rejection):
            tariffFileMessage = rejection.message + " " + L10n.text("The tariff in use is unchanged.")
        }
    }

    private func update(_ change: (inout GridTariff) -> Void) {
        var next = tariff
        change(&next)
        model.updateGridTariff(next, peakFeeFrom: peakFeeFrom)
    }

    /// A Vattenfall preset belongs to Sweden. A stored tariff that says otherwise — a restore from an
    /// older build, say — would show neither the preset rows nor the custom fields, so it is written
    /// back as the reader's own figures instead of becoming a dead end.
    private func normalizeRegion() {
        let normalized = tariff.normalizedForMarket
        guard normalized != tariff else { return }
        model.updateGridTariff(normalized)
    }

    private func loadFields() {
        normalizeRegion()
        func text(_ value: Double) -> String { value == 0 ? "" : String(format: "%g", locale: L10n.displayLocale, value) }
        flatText = text(tariff.offPeakOrePerKwh)
        peakText = text(tariff.peakOrePerKwh)
        offPeakText = text(tariff.offPeakOrePerKwh)
        fixedText = text(tariff.fixedKrPerYear ?? 0)
        peakRateText = text(tariff.capacityPeak?.ratePerKw ?? 0)
    }
}
