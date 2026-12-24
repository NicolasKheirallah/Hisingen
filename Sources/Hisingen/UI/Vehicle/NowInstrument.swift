import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct NowInstrument: View {
    let state: VehicleState
    let imageCache: CarImageCache
    let commandGate: ControlsCommandGate
    var showsAttention = true
    var showsWeatherIcon = false
    var usesCompactOverview = false
    var carSectionAction: ((TabItemID) -> (() -> Void)?)? = nil
    var dismissedSoftwareEventIdentifier: String? = nil

    @Environment(\.preferencesStore) var preferences
    @Environment(\.accessibilityReduceMotion) var reduceMotion
    @Environment(\.dynamicTypeSize) var typeSize
    @Environment(\.layoutDirection) var layoutDirection
    @Environment(\.panelRefresh) var panelRefresh
    @Environment(\.panelVisitID) var panelVisit
    @State var showsReadingTimes = false
    @State var cardsShown = false
    @State var summaryExpanded = false

    /// The cards have already come in during this visit, so returning to Now shows them at once.
    var cardsArrived: Bool {
        panelVisit.map { PanelVisitHistory.shared.cardsHaveArrived($0) } ?? false
    }

    var summaryOnly: Bool { preferences.compactNowSummary && !summaryExpanded }

    var condensed: Bool { HisingenTheme.readingWidth < 540 }
    var inset: CGFloat { HisingenTheme.cardPadding }
    var showsLastReading: Bool {
        state.freshness.isCached || state.hasOldData() || !state.freshness.retainedDataCategories.isEmpty
    }

    var title: String {
        if preferences.privacyRedactionEnabled {
            return state.identity.modelName ?? state.model.displayName
        }
        return preferences.formattedVehicleTitle(
            vin: state.identity.vin,
            modelName: state.identity.modelName,
            modelYear: state.identity.modelYear,
            registrationNo: state.identity.registrationNo,
            fallbackBrand: state.model.brand
        )
    }

    /// Range in the reader's unit, so the figure counts in the numbers it shows.
    var rangeValue: Double? {
        state.primaryRangeKm.map { Double(preferences.distanceUnit.convert(km: $0)) }
    }

    var rangeUnit: String {
        state.primaryRangeKm.map { Format.distanceParts(km: $0, unit: preferences.distanceUnit).unit }
            ?? preferences.distanceUnit.suffix
    }

    func seen(_ name: String) -> SeenFigure { SeenFigure(vin: state.identity.vin, name: "now.\(name)") }

    func status(at now: Date) -> String? {
        if state.freshness.isCached { return L10n.text("Showing an offline copy") }
        if showsLastReading { return L10n.text("Last known readings") }
        if case .unavailable = state.identity.availability { return state.identity.availability.displayName }
        if usesCompactOverview, state.isCharging,
           visibleQuickControls.contains(.charging), state.hasFreshReading(.charging) { return nil }
        return state.activeVerdict(now: now)
    }

    /// The controls are off only because the data is too old to act on. Said once above the cards,
    /// with the button that fixes it, instead of on every card.
    var needsRefresh: Bool {
        guard panelRefresh != nil else { return false }
        let lock: RemoteCommand = state.exteriorStatus?.isLocked == true ? .unlock : .lock
        return [lock, .stopClimate, .startChargingOverride, .setChargeTarget(chargeBounds.targetRange.upperBound)]
            .contains { commandGate.availability($0) == .unavailableUntilRefresh }
    }

    var modelName: String { state.identity.modelName ?? state.model.displayName }

    func ageLine(at now: Date) -> String {
        // The panel used to report only when Hisingen fetched. On a car whose cloud data is hours
        // old that read "Checked just now" above an odometer from the previous day, which is the
        // one line a reader trusts to judge everything below it. When the vehicle's own report is
        // materially behind the fetch, say so and give its time instead.
        guard let reportedAt = state.vehicleReportedAt,
              state.fetchedAt.timeIntervalSince(reportedAt) > Self.reportLagThreshold else {
            return L10n.format("Checked %@", Format.relativeAge(since: state.fetchedAt, now: now))
        }
        return L10n.format("Reported %@", Format.relativeAge(since: reportedAt, now: now))
    }

    /// How far the vehicle's own report may trail the fetch before the header quotes it instead
    /// of quoting the fetch. Ten minutes covers ordinary delivery lag without alarming on it.
    static let reportLagThreshold: TimeInterval = 600

    static func readingAge(_ reading: VehicleReading, in state: VehicleState, now: Date = Date()) -> String? {
        guard let reportedAt = state.reportedDate(for: reading) else {
            return L10n.text("Reading time unknown")
        }
        let age = now.timeIntervalSince(reportedAt)
        guard age >= -60 else { return L10n.text("Reading time unknown") }
        if state.freshness.readingObservations?[reading]?.isCached == true {
            return L10n.format("Last known: %@", Format.relativeAge(since: reportedAt, now: now))
        }
        guard state.freshness.isCached || age > 600 || state.fetchedAt.timeIntervalSince(reportedAt) > 120 else {
            return nil
        }
        return L10n.format("Reported %@", Format.relativeAge(since: reportedAt, now: now))
    }

    static func inspectedReadings(in state: VehicleState) -> [VehicleReading] {
        var readings: [VehicleReading] = [.range, .locks, .climateStatus, .odometer, .location, .health]
        if state.powertrain.hasElectricRange { readings.insert(contentsOf: [.battery, .charging], at: 0) }
        return readings + VehicleReading.allCases.filter {
            !readings.contains($0) && state.reportedDate(for: $0) != nil
        }
    }

    static func commonAge(in state: VehicleState, now: Date = Date()) -> String? {
        let ages = Set(inspectedReadings(in: state).map { readingAge($0, in: state, now: now) })
        guard ages.count == 1 else { return nil }
        return ages.first ?? nil
    }

    var sharedReadingAge: String? { Self.commonAge(in: state) }

    func ownAge(_ reading: VehicleReading) -> String? {
        let age = Self.readingAge(reading, in: state)
        return age == sharedReadingAge ? nil : age
    }

    var attentionMessage: VehicleStateSummary? {
        let summary = state.stateSummary
        if summary.kind == .softwareFailure,
           let software = state.softwareInfo, dismissedSoftwareEventIdentifier == software.eventIdentifier { return nil }
        guard showsAttention || [.lowBattery, .lowFuel, .chargingFault].contains(summary.kind) else { return nil }
        guard summary.severity == .critical || summary.severity == .warning else { return nil }
        // The lock control already shows the warning and offers the recovery, and the header line says
        // that the car cannot be reached unless it has older news to give.
        guard summary.kind != .unlocked,
              summary.kind != .unavailable || state.freshness.isCached || showsLastReading else { return nil }
        return summary
    }

    var featuredWarning: (title: String, detail: String?, tint: Color, destination: TabItemID?)? {
        let summary = state.stateSummary
        let tyreWarningTitle = L10n.text("Tyre pressure warning")
        if showsAttention, preferences.features.contains(.tyreAndWarnings),
           summary.severity != .critical,
           attentionMessage == nil || summary.concernsTyres {
            let tyres = state.maintenance.details?.tyres.filter { $0.warning.needsAttention } ?? []
            if !tyres.isEmpty {
                let detail = tyres.map { "\($0.position.displayName) · \($0.warning.displayName)" }
                    .joined(separator: ", ")
                return (tyreWarningTitle, detail, HisingenTheme.semanticWarning, .infoTyres)
            }
        }
        guard let summary = attentionMessage else { return nil }
        let destination: TabItemID?
        if summary.severity == .warning, state.exteriorStatus?.itemsNeedingAttention.isEmpty == false {
            destination = .infoDoors
        } else {
            destination = nil
        }
        return (summary.message, nil, summary.severity == .critical
                ? HisingenTheme.semanticCritical : HisingenTheme.semanticWarning, destination)
    }

    @ViewBuilder
    var warningNotice: some View {
        if let warning = featuredWarning {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .hisSymbolSize(15)
                    .foregroundStyle(warning.tint)
                    .accessibilityHidden(true)
                if let destination = warning.destination, let action = carSectionAction?(destination) {
                    NavigationRow(title: warning.title, detail: warning.detail,
                                  destination: BuiltInTab.info.title, action: action)
                } else {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(warning.title)
                            .hisType(.body, weight: .medium)
                            .foregroundStyle(HisingenTheme.ink)
                        if let detail = warning.detail {
                            Text(detail)
                                .hisType(.label)
                                .foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
            .padding(12)
            .hisNotice(warning.tint)
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: usesCompactOverview ? 12 : 16) {
            header
            if usesCompactOverview { warningNotice }
            if summaryOnly {
                readings(alignment: .leading, spread: !typeSize.isAccessibilitySize)
            } else {
                energyBlock
            }
            if state.powertrain.hasElectricRange { chargeLine }
            quickStatusStrip
            if preferences.compactNowSummary {
                Button(summaryExpanded ? L10n.text("Compact summary") : L10n.text("Show All")) {
                    withAnimation(Motion.resolve(Motion.layout)) { summaryExpanded.toggle() }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
            PanelVisitChanges(state: state)
        }
        .hisAnimation(Motion.layout, value: status(at: Date()) == nil)
        .padding(.horizontal, inset)
        .onChange(of: state.identity.vin) { summaryExpanded = false }
        .onChange(of: preferences.compactNowSummary) { summaryExpanded = false }
        .accessibilityElement(children: .contain)
    }

    var header: some View {
        HStack(alignment: .top, spacing: 12) {
            headerReadings
            if showsWeatherIcon, preferences.features.contains(.vehicleWeather),
               let weather = state.weather, weather.hasCurrentConditions {
                NowWeatherButton(state: state, weather: weather)
            }
        }
    }

    var headerReadings: some View {
        VStack(alignment: .leading, spacing: 5) {
            ViewThatFits(in: .horizontal) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    headerTitle
                    inlineIdentity
                }
                .fixedSize(horizontal: true, vertical: false)

                VStack(alignment: .leading, spacing: 4) {
                    headerTitle
                    inlineIdentity
                }
            }
            if preferences.vehicleModelBadgePosition == .subheadline, let modelBadge {
                identityLabel(modelBadge)
            }
            let registration = preferences.registrationBadgePosition
            if registration == .belowGreeting || registration == .platePill {
                plateBadge
            }
            if preferences.features.contains(.ownerGreeting), !preferences.privacyRedactionEnabled,
               let name = state.identity.ownerFirstName, !name.isEmpty {
                Text(Format.greeting(name))
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            // Redrawn each minute, so an open panel does not go on saying "just now".
            TimelineView(.periodic(from: state.fetchedAt, by: 60)) { context in
                VStack(alignment: .leading, spacing: 5) {
                    freshnessLabel(at: context.date)
                    if let status = status(at: context.date) {
                        Text(status)
                            .hisType(.subhead)
                            .foregroundStyle(showsLastReading ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
                            .fixedSize(horizontal: false, vertical: true)
                            .contentTransition(.opacity)
                            .hisAnimation(Motion.stateChange, value: status)
                    }
                }
            }
            if needsRefresh {
                HStack(alignment: .center, spacing: 10) {
                    Text(panelRefresh?.blockedReason ?? L10n.text("Refresh to use the controls."))
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                    InlineRefreshButton()
                }
                .padding(.top, 2)
            }
            if !usesCompactOverview, let attentionMessage {
                Label(attentionMessage.message, systemImage: attentionSymbol(for: attentionMessage))
                    .hisType(.subhead)
                    .foregroundStyle(attentionMessage.severity == .critical
                                     ? HisingenTheme.semanticCritical : HisingenTheme.semanticWarning)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    var headerTitle: some View {
        Text(title)
            .hisType(.display)
            .foregroundStyle(HisingenTheme.ink)
            .fixedSize(horizontal: false, vertical: true)
            .accessibilityAddTraits(.isHeader)
    }

    var modelBadge: String? {
        guard preferences.features.contains(.vehicleIdentity),
              title.range(of: modelName, options: .caseInsensitive) == nil else { return nil }
        return [modelName, state.identity.modelYear].compactMap { $0 }.joined(separator: " · ")
    }

    @ViewBuilder
    var inlineIdentity: some View {
        if preferences.vehicleModelBadgePosition == .inlineHeader, let modelBadge {
            identityLabel(modelBadge)
        }
        if preferences.registrationBadgePosition == .inlineHeader { plateBadge }
    }

    func identityLabel(_ model: String) -> some View {
        Text(model)
            .hisType(.label)
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    @ViewBuilder
    var plateBadge: some View {
        if preferences.features.contains(.vehicleIdentity), !preferences.privacyRedactionEnabled,
           let plate = state.identity.registrationNo, !plate.isEmpty,
           title.range(of: plate, options: .caseInsensitive) == nil {
            LicensePlateBadge(plate: plate, style: preferences.registrationBadgePosition,
                              showsSwedishFlag: state.identity.accountMarket?.uppercased() == "SE")
        }
    }

    @ViewBuilder
    func overlayIdentity(leading: Bool) -> some View {
        let modelPosition: VehicleModelBadgePosition = leading ? .topLeftOverlay : .topRightOverlay
        let platePosition: RegistrationNumberBadgePosition = leading ? .topLeftOverlay : .topRightOverlay
        VStack(alignment: leading ? .leading : .trailing, spacing: 4) {
            if preferences.vehicleModelBadgePosition == modelPosition, let modelBadge {
                identityLabel(modelBadge)
                    .padding(5)
                    .background(HisingenTheme.canvas)
            }
            if preferences.registrationBadgePosition == platePosition { plateBadge }
        }
    }

    func attentionSymbol(for summary: VehicleStateSummary) -> String {
        if summary.severity == .critical { return "exclamationmark.octagon.fill" }
        if state.exteriorStatus?.itemsNeedingAttention == [.tailgate] { return "car.side.rear.open" }
        return "exclamationmark.triangle.fill"
    }

    /// The car straight on the canvas, grounded by its own render shadow.
    func profile(height: CGFloat) -> some View {
        // Straight on the canvas: the render's own shadow grounds the car.
        InstrumentVehicleProfile(state: state, imageCache: imageCache, height: height, fillsWidth: true)
            .padding(.vertical, usesCompactOverview ? 0 : 6)
            .frame(maxWidth: .infinity)
            .overlay(alignment: .topLeading) { overlayIdentity(leading: true) }
            .overlay(alignment: .topTrailing) { overlayIdentity(leading: false) }
    }

    private enum EnergyBlockPart: Hashable {
        case readings, profile
    }

    var profileHeight: CGFloat {
        if typeSize >= .accessibility3 && condensed { return 48 }
        if usesCompactOverview { return condensed ? 64 : min(104, HisingenTheme.layoutWidth * 0.18) }
        return condensed ? 104 : min(196, HisingenTheme.layoutWidth * 0.30)
    }

    var energyBlock: some View {
        let position = preferences.nowReadingsPosition
        let stacked = typeSize.isAccessibilitySize || position == .above || position == .below
        let reverseSides = !stacked && layoutDirection == .rightToLeft
        let readingsFirst = (position == .left || position == .above) != reverseSides
        let order: [EnergyBlockPart] = readingsFirst ? [.readings, .profile] : [.profile, .readings]
        let alignment: HorizontalAlignment = stacked || readingsFirst ? .leading : .trailing
        let layout = stacked
            ? AnyLayout(VStackLayout(alignment: .leading, spacing: usesCompactOverview ? 10 : 16))
            : AnyLayout(HStackLayout(alignment: .center, spacing: 16))

        return layout {
            ForEach(order, id: \.self) { part in
                switch part {
                case .readings:
                    readings(alignment: alignment, spread: stacked && !typeSize.isAccessibilitySize)
                        .layoutPriority(1)
                case .profile:
                    profile(height: profileHeight)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    func readings(alignment: HorizontalAlignment, spread: Bool) -> some View {
        let showsBattery = state.powertrain.hasElectricRange
        let first = preferences.nowFirstReading
        // Side by side, the second figure takes the trailing edge so it ends where the charge
        // line's target label ends, instead of starting at the midpoint.
        let batteryTrails = spread && showsBattery && first == .range
        let rangeTrails = spread && showsBattery && first == .battery
        let battery = figure(state.energy.batteryPercentage, name: "battery", unit: "%", size: condensed ? 44 : 54,
                             label: L10n.text("Battery"), reading: .battery,
                             alignment: batteryTrails ? .trailing : alignment)
            .frame(maxWidth: spread ? .infinity : nil, alignment: batteryTrails ? .trailing : .leading)
        let range = figure(rangeValue, name: "range.\(preferences.distanceUnit.rawValue)", unit: rangeUnit,
                           size: spread || !showsBattery ? (condensed ? 44 : 54) : 32,
                           label: L10n.text("Estimated Range"), reading: .range,
                           alignment: rangeTrails ? .trailing : alignment)
            .frame(maxWidth: spread ? .infinity : nil, alignment: rangeTrails ? .trailing : .leading)
        let layout = spread
            ? AnyLayout(HStackLayout(alignment: .top, spacing: 20))
            : AnyLayout(VStackLayout(alignment: alignment, spacing: 8))

        return layout {
            if showsBattery && first == .battery { battery }
            range
            if showsBattery && first == .range { battery }
        }
    }

    func figure(_ reported: Double?, name: String, unit: String,
                        size: CGFloat, label: String, reading: VehicleReading,
                        alignment: HorizontalAlignment) -> some View {
        let value = reported.map { String(format: "%.0f", locale: L10n.displayLocale, $0) } ?? "–"
        let age = value == "–" ? nil : ownAge(reading)
        return VStack(alignment: alignment, spacing: 2) {
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                CountingFigure(reported, figure: seen(name))
                    .hisType(size: size, relativeTo: .largeTitle)
                if value != "–" {
                    Text(unit)
                        .hisType(size: max(14, size * 0.40), relativeTo: .title3)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
            }
            .foregroundStyle(HisingenTheme.ink)
            .lineLimit(1)
            .minimumScaleFactor(0.7)
            Text(label)
                .hisType(.subhead)
                .foregroundStyle(HisingenTheme.inkMuted)
                .multilineTextAlignment(alignment == .trailing ? .trailing : .leading)
                .fixedSize(horizontal: false, vertical: true)
            if let age {
                Text(age)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        // A figure, its unit and its label move as one when a row above them comes or goes.
        .geometryGroup()
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(label)
        .accessibilityValue([value == "–" ? L10n.text("Unavailable") : "\(value) \(unit)", age].compactMap { $0 }.joined(separator: ", "))
    }

    var chargeLine: some View {
        EnergyLine(level: state.energy.batteryPercentage, target: state.energy.targetPercentage.map(Double.init),
                   isCharging: state.isCharging && state.hasFreshReading(.charging),
                   isHistorical: showsLastReading || !state.hasFreshReading(.battery),
                   isComplete: state.isComplete, figure: seen("line"),
                   // Finishing is the moment a VoiceOver reader is not watching the figure.
                   onComplete: {
                       AccessibilityNotification.Announcement(L10n.text("Charging complete")).post()
                   })
            .geometryGroup()
    }

    /// The reader's chosen controls that this car and their feature switches can actually use.

    func freshnessLabel(at now: Date) -> some View {
        let lines = [ageLine(at: now), Self.commonAge(in: state, now: now)].compactMap { $0 }
        return Button {
            showsReadingTimes.toggle()
        } label: {
            HStack(spacing: 5) {
                Text(lines.joined(separator: " · "))
                    .hisType(.body)
                    .monospacedDigit()
                    .fixedSize(horizontal: false, vertical: true)
                Image(systemName: "info.circle").hisSymbolSize(12)
            }
            .foregroundStyle(HisingenTheme.inkMuted)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(L10n.text("Reading Freshness"))
        .accessibilityLabel(L10n.text("Reading Freshness"))
        .accessibilityValue(lines.joined(separator: ", "))
        .popover(isPresented: $showsReadingTimes) {
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    Text(L10n.text("Reading Freshness"))
                        .hisType(.subhead, weight: .semibold)
                        .accessibilityAddTraits(.isHeader)
                    Text(L10n.format("Checked %@", Format.dateTimeFormatter.string(from: state.fetchedAt)))
                        .hisType(.body)
                    if state.freshness.isCached {
                        Text(L10n.text("Showing an offline copy")).hisType(.body)
                    }
                    Text(L10n.text("Vehicle timestamps are separate from when Hisingen refreshed. A missing timestamp cannot confirm a current reading."))
                        .hisType(.body)
                        .foregroundStyle(HisingenTheme.inkMuted)
                    PanelRule()
                    ForEach(Self.inspectedReadings(in: state), id: \.self) { reading in
                        if let date = state.reportedDate(for: reading), date.timeIntervalSinceNow <= 60 {
                            KVRow(reading.title, InfoTabView.freshnessValue(
                                reportedAt: date, receivedAt: state.freshness.metaReceivedDates?[reading],
                                source: state.freshness.source(for: reading)),
                                symbol: "clock", valueWarning: InfoTabView.readingLags(reading, in: state))
                        } else {
                            KVRow(reading.title, L10n.text("Reading time unknown"), symbol: "clock")
                        }
                    }
                }
                .padding(16)
            }
            .frame(width: 350, height: 380)
        }
    }
}

/// The car's reported time remaining and when it reported it, so a card can count down.
struct CardCountdownSource: Equatable {
    let minutes: Int
    let reportedAt: Date
}

/// A control card's live state: a running climate or air-cleaning session, or a charge. Every
/// kind fills with the theme's ``Palette/activeFill`` and writes on it in ``Palette/activeOn``, so
/// active controls follow the reader's theme. The state is always written on the card as well.
enum CardActivity: Equatable {
    case running
    case live

    @MainActor var fill: Color { HisingenTheme.palette.activeFill }
    @MainActor var foreground: Color { HisingenTheme.palette.activeOn }
    @MainActor var secondary: Color { foreground.opacity(0.78) }
}

@MainActor
struct InstrumentVehicleProfile: View {
    let state: VehicleState
    let imageCache: CarImageCache
    let height: CGFloat
    var fillsWidth = false

    @Environment(\.preferencesStore) var preferences
    /// The stored render, read off the main thread and only when the snapshot carries none.
    /// `body` used to query the image tier directly.
    @State var storedRender: (vin: String, data: Data)?

    var body: some View {
        let vin = state.identity.vin
        let angle = preferences.carRenderAngle.rawValue
        let data = state.identity.imageData ?? (storedRender?.vin == vin ? storedRender?.data : nil)

        Group {
            if preferences.features.contains(.vehicleImage), let data {
                VehiclePresentationView(identity: .init(vin: vin, angle: angle), imageData: data,
                                        fitHeight: height, fillsInstrumentWidth: fillsWidth)
                    .accessibilityHidden(true)
            } else {
                VehicleSideProfileDoorsView(openings: state.exteriorStatus?.openings ?? [],
                                            model: state.model, brand: state.model.brand,
                                            profileHeight: height, instrumentAppearance: true)
                    .accessibilityLabel(L10n.format("%@ vehicle profile", state.model.displayName))
            }
        }
        .frame(maxWidth: .infinity)
        .frame(height: height)
        .clipped()
        .task(id: "\(vin)|\(angle)|\(state.identity.imageData == nil)") {
            guard state.identity.imageData == nil else { storedRender = nil; return }
            let cache = imageCache
            let loaded = await Task.detached(priority: .userInitiated) {
                cache.image(for: vin, angle: angle) ?? cache.image(for: vin)
            }.value
            guard !Task.isCancelled else { return }
            storedRender = loaded.map { (vin: vin, data: $0) }
        }
    }
}
