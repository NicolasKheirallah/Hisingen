import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsAppearanceCard: View {
    var state: VehicleState?
    var imageCache: CarImageCache
    let binder: PreferenceBinder
    var group: PreferenceGroup? = nil
    var onOpenGarage: (() -> Void)? = nil

    enum PreferenceGroup {
        case themes, vehicle, menuBar, panel

        var title: String {
            switch self {
            case .themes: "Appearance & Themes"
            case .vehicle: "Vehicle Presentation"
            case .menuBar: "Menu Bar"
            case .panel: "Panel"
            }
        }

        var symbol: String {
            switch self {
            case .themes: "paintpalette"
            case .vehicle: "car.side"
            case .menuBar: "menubar.rectangle"
            case .panel: "macwindow"
            }
        }
    }

    @State private var appTheme: AppTheme = .hisingen
    @State private var appearanceMode: AppearanceMode = .system
    @State private var carRenderAngle: CarRenderAngle = .frontThreeQuarter
    @State private var panelSize = PanelSize.standard
    @State private var contentDensity = ContentDensity.standard
    @State private var textSize = TextSize.standard
    @State private var customSizeEnabled = false
    @State private var customWidth: Double = 0
    @State private var customHeight: Double = 0
    @State private var selectedThemeCategory: ThemeCategory = .all
    /// The reader's own themes, reloaded after every save or delete.
    @State private var customThemes: [CustomThemeDefinition] = []
    /// The theme being created or edited, and whether it is new.
    @State private var editingTheme: CustomThemeDefinition?
    @State private var editingIsNew = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var preferences: PreferencesStore { binder.preferences }
    private var settingsVehicleVIN: String { state?.identity.vin ?? preferences.vin }

    private var resolvedLayout: PanelLayout {
        PanelLayout.resolve(
            panelSizeRaw: panelSize.rawValue,
            densityRaw: contentDensity.rawValue,
            customEnabled: customSizeEnabled,
            customWidth: customWidth,
            customHeight: customHeight
        )
    }

    /// Read once per vehicle and refresh, never from `body`: the lookup reaches the image database.
    @State private var availableRenderAngles: [CarRenderAngle] = []

    private var showsVehicleGroup: Bool { group == nil || group == .vehicle }

    private var renderAnglesKey: String {
        "\(settingsVehicleVIN)|\(state?.freshness.fetchedAt.timeIntervalSince1970 ?? 0)"
    }

    private func loadRenderAngles() async {
        guard showsVehicleGroup else { return }
        let stored = await imageCache.exteriorAngles(for: settingsVehicleVIN)
        guard !Task.isCancelled else { return }
        availableRenderAngles = CarRenderAngle.allCases.filter { stored.contains($0.rawValue) }
        if let firstAvailable = availableRenderAngles.first,
           !availableRenderAngles.contains(preferences.carRenderAngle) {
            carRenderAngle = firstAvailable
            preferences.carRenderAngle = firstAvailable
        }
    }

    /// Shipped themes first, then the reader's own.
    private var everyTheme: [AppTheme] {
        AppTheme.allCases + customThemes.map(\.theme)
    }

    private var filteredThemes: [AppTheme] {
        if selectedThemeCategory == .all {
            return everyTheme
        }
        return everyTheme.filter { $0.category == selectedThemeCategory }
    }

    /// Two equal flexible columns; LazyVGrid replaces the old stride-chunked row
    /// stacks and their odd-row Spacer padding.
    private static let twoFlexibleColumns = [
        GridItem(.flexible(), spacing: 8),
        GridItem(.flexible(), spacing: 8)
    ]

    private func themeCategoryCount(_ category: ThemeCategory) -> Int {
        if category == .all { return everyTheme.count }
        return everyTheme.filter { $0.category == category }.count
    }

    private func resetPanelGeometry() {
        panelSize = .standard
        contentDensity = .standard
        textSize = .standard
        customSizeEnabled = false
        customWidth = Double(PanelSize.standard.width)
        customHeight = Double(PanelSize.standard.idealHeight)
        preferences.panelSize = .standard
        preferences.contentDensity = .standard
        preferences.textSize = .standard
        preferences.customPanelSizeEnabled = false
        preferences.customPanelWidth = customWidth
        preferences.customPanelHeight = customHeight
        binder.notify(.presentation)
    }

    /// Single persistence path for Panel Size: the dropdown Picker and the
    /// SegmentedPresetRow both write the same `$panelSize` binding, and the card-level
    /// observer below applies the side effects for either.
    private func applyPanelSize(_ newSize: PanelSize) {
        preferences.panelSize = newSize
        // A picked preset replaces any custom override.
        customSizeEnabled = false
        preferences.customPanelSizeEnabled = false
        binder.notify(.presentation)
    }

    /// Single persistence path for Content Density (same dual-control setup as panel size).
    private func applyContentDensity(_ newDensity: ContentDensity) {
        preferences.contentDensity = newDensity
        binder.notify(.presentation)
    }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 12) {
                let visibleGroup = group ?? .themes
                CardHeader(
                    symbol: visibleGroup.symbol,
                    title: L10n.text(visibleGroup.title),
                    color: HisingenTheme.accent
                )

                if group == nil || group == .themes {
                    appearanceModeSection
                    themeScopeRow
                    themeCategorySection
                    themeGridSection
                }
                if showsVehicleGroup {
                    vehicleImageSection(availableAngles: availableRenderAngles,
                                        supportsMultipleAngles: availableRenderAngles.count > 1)
                    nowReadingsSection.settingsMatch(L10n.text("First reading"))
                    vehicleLabels
                }
                if group == nil || group == .menuBar {
                    menuBarSection.settingsMatch(L10n.text("Menu bar display"))
                }
                if group == nil || group == .panel {
                    panelCloseRow.settingsMatch(L10n.text("Panel auto-close"))
                    floatingChargingPanelRow.settingsMatch(L10n.text("Floating Charging Panel"))
                    panelSizeSection.settingsMatch(L10n.text("Panel Size"))
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    textSizeSection.settingsMatch(L10n.text("Text Size"))
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    contentDensitySection.settingsMatch(L10n.text("Content Density"))
                    Divider().opacity(HisingenTheme.dividerOpacity)
                    chargeLevelChartRow.settingsMatch(L10n.text("Charge level chart"))
                }
            }
        }
        .onChange(of: panelSize) { _, newSize in
            applyPanelSize(newSize)
        }
        .onChange(of: contentDensity) { _, newDensity in
            applyContentDensity(newDensity)
        }
        .onChange(of: textSize) { _, newSize in
            preferences.textSize = newSize
            binder.bump()
            binder.notify(.presentation)
        }
        .sheet(item: $editingTheme) { definition in
            CustomThemeEditor(
                definition: definition,
                isNew: editingIsNew,
                onSave: { saved in
                    CustomThemeStore.save(saved)
                    customThemes = CustomThemeStore.all()
                    editingTheme = nil
                    if editingIsNew { select(saved.theme) } else { preferences.syncAppThemeStorageKey() }
                    binder.bump()
                },
                onDelete: editingIsNew ? nil : {
                    CustomThemeStore.delete(id: definition.id)
                    preferences.syncAppThemeStorageKey()
                    customThemes = CustomThemeStore.all()
                    editingTheme = nil
                    appTheme = preferences.brandTheme(for: preferences.activeBrand)
                    binder.notify(.presentation)
                },
                onCancel: { editingTheme = nil }
            )
        }
        .task(id: renderAnglesKey) { await loadRenderAngles() }
        .onAppear {
            customThemes = CustomThemeStore.all()
            appTheme = preferences.brandTheme(for: preferences.activeBrand)
            appearanceMode = preferences.appearanceMode
            carRenderAngle = preferences.carRenderAngle
            panelSize = preferences.panelSize
            contentDensity = preferences.contentDensity
            textSize = preferences.textSize
            customSizeEnabled = preferences.customPanelSizeEnabled
            customWidth = preferences.customPanelWidth > 0
                ? preferences.customPanelWidth
                : Double(PanelSize.standard.width)
            customHeight = preferences.customPanelHeight > 0
                ? preferences.customPanelHeight
                : Double(PanelSize.standard.idealHeight)
        }
    }

    @ViewBuilder
    private var vehicleLabels: some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Model badge position"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("Placement of model & year label"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker("", selection: binder(\.vehicleModelBadgePosition, .presentation)) {
                ForEach(VehicleModelBadgePosition.allCases, id: \.self) { pos in
                    Text(pos.title).tag(pos)
                }
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("Model badge position"))
            .controlSize(.small)
            .frame(maxWidth: 160)
        }

        Divider().opacity(HisingenTheme.dividerOpacity)

        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("License plate position"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("Placement of registration plate"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker("", selection: binder(\.registrationBadgePosition, .presentation)) {
                ForEach(RegistrationNumberBadgePosition.allCases, id: \.self) { pos in
                    Text(pos.title).tag(pos)
                }
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("License plate position"))
            .controlSize(.small)
            .frame(maxWidth: 160)
        }

        Divider().opacity(HisingenTheme.dividerOpacity)

        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Vehicle display name"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("Shown in footer switcher, menus, and vehicle headers"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker("", selection: binder(\.vehicleLabelFormat, .presentation)) {
                ForEach(VehicleLabelFormat.allCases, id: \.self) { format in
                    Text(format.title).tag(format)
                }
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("Vehicle display name"))
            .controlSize(.small)
            .frame(maxWidth: 160)
        }

        let previewTitle = preferences.formattedVehicleTitle(
            vin: settingsVehicleVIN,
            modelName: state?.identity.modelName,
            modelYear: state?.identity.modelYear,
            registrationNo: state?.identity.registrationNo,
            format: preferences.vehicleLabelFormat
        )
        HStack(spacing: 6) {
            Text(L10n.text("Preview:"))
                .hisType(.label, weight: .medium)
                .foregroundStyle(.secondary)
            HStack(spacing: 4) {
                Image(systemName: preferences.activeBrand == .polestar ? "bolt.car" : "car")
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.accent)
                Text(previewTitle)
                    .hisType(.label, weight: .semibold)
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 3)
            .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 0))
            Spacer()
        }
        .padding(.vertical, 2)
    }

    private var floatingChargingPanelRow: some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Floating Charging Panel"))
                    .hisType(.label, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                Text(L10n.text("Small always-on-top panel with charge progress while plugged in."))
                    .hisType(.micro)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: binder(\.floatingChargingPanelEnabled, .presentation))
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .accessibilityLabel(L10n.text("Floating Charging Panel"))
        }
        .padding(.vertical, 2)
    }

    private var chargeLevelChartRow: some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Charge level chart"))
                    .hisType(.body, weight: .medium)
                Text(preferences.chargeLevelChartStyle.subtitle)
                    .hisType(.caption)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker("", selection: binder(\.chargeLevelChartStyle, .presentation)) {
                ForEach(ChargeLevelChartStyle.allCases, id: \.self) { style in
                    Text(style.title).tag(style)
                }
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("Charge level chart"))
            .controlSize(.small)
            .frame(maxWidth: 160)
        }
    }

    private var panelCloseRow: some View {
        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Panel auto-close"))
                    .hisType(.body, weight: .medium)
                Text(preferences.panelCloseBehavior.subtitle)
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Picker("", selection: binder(\.panelCloseBehavior, .presentation)) {
                ForEach(PanelCloseBehavior.allCases, id: \.self) { behavior in
                    Text(behavior.title).tag(behavior)
                }
            }
            .labelsHidden()
            .accessibilityLabel(L10n.text("Panel close behavior"))
            .controlSize(.small)
            .frame(maxWidth: 220)
        }
    }

    @ViewBuilder
    private var menuBarSection: some View {
        HStack {
            Text(L10n.text("Menu bar display"))
                .hisType(.body)
            Spacer()
            Picker("", selection: binder(\.menuBarStyle, .presentation)) {
                ForEach(MenuBarStyle.allCases, id: \.self) { style in
                    Text(style.title).tag(style)
                }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(maxWidth: 160)
            .accessibilityLabel(L10n.text("Menu bar display"))
        }

        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Dock icon"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("Show Hisingen in the Dock, the app switcher and the warning badge"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: binder.toggle(\.showDockIcon, .dockIcon))
                .labelsHidden()
                .accessibilityLabel(L10n.text("Dock icon"))
                .toggleStyle(.switch)
                .controlSize(.small)
        }

        let previewSample = VehicleState(
            energy: EnergyAndChargingSnapshot(
                batteryPercentage: 82,
                rangeKm: 348,
                chargingState: .charging,
                estimatedTimeToFullMinutes: 102,
                targetPercentage: 90,
                powerWatts: 7200,
                currentAmps: 16,
                voltageVolts: 230,
                type: .ac,
                connection: .connected
            ),
            identity: VehicleIdentitySnapshot(
                availability: .available,
                modelName: "Polestar 2",
                modelYear: "2024",
                vin: "YSMTEST"
            ),
            maintenance: MaintenanceAndHealthSnapshot(odometerKm: 12500),
            freshness: SnapshotFreshness(fetchedAt: Date(), vehicleReportedAt: Date()),
            exteriorStatus: ExteriorSnapshot(openings: [], isLocked: false, alarmTriggered: false),
        )
        let previewText = Format.barTitle(for: previewSample, style: preferences.menuBarStyle, unit: preferences.distanceUnit)
        HStack(spacing: 6) {
            Text(L10n.text("Preview:"))
                .hisType(.label, weight: .medium)
                .foregroundStyle(.secondary)
            HStack(spacing: 4) {
                if let glyphImage = MenuBarGlyphImageProvider.shared.image(for: .charging) {
                    Image(nsImage: glyphImage)
                        .renderingMode(.template)
                        .frame(width: 16, height: 16)
                        .foregroundStyle(preferences.tintMenuBarIcon ? HisingenTheme.semanticGood : Color.primary)
                } else {
                    Image(systemName: Format.icon(for: previewSample))
                        .hisType(.caption)
                        .foregroundStyle(preferences.tintMenuBarIcon ? HisingenTheme.semanticGood : Color.primary)
                }
                if preferences.menuBarStyle == .lockAndBattery,
                   let lockSymbol = Format.lockStatusSymbol(for: previewSample) {
                    Image(systemName: lockSymbol)
                        .hisType(.body, weight: .bold)
                        .foregroundStyle(HisingenTheme.semanticWarning)
                }
                Text(previewText)
                    .hisType(.label, weight: .medium)
                    .monospacedDigit()
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 3)
            .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 0))
            Spacer()
        }
        .padding(.vertical, 2)

        HStack {
            VStack(alignment: .leading, spacing: 1) {
                Text(L10n.text("Dynamic status bar tinting"))
                    .hisType(.body, weight: .medium)
                Text(L10n.text("Color icon green while charging and orange below 20%"))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("", isOn: binder.toggle(\.tintMenuBarIcon, .presentation))
                .labelsHidden()
                .accessibilityLabel(L10n.text("Dynamic status bar tinting"))
                .toggleStyle(.switch)
                .controlSize(.small)
        }
    }

    private var themeScopeRow: some View {
        VStack(alignment: .leading, spacing: 5) {
            Text(L10n.format("Default theme for %@ vehicles", preferences.activeBrand.displayName))
                .hisType(.label, weight: .semibold)
            if let override = preferences.vehicleThemeOverride(for: settingsVehicleVIN) {
                Text(L10n.format("This vehicle uses %@. Change its theme in Garage.", override.title))
                    .hisType(.caption)
                    .foregroundStyle(.secondary)
            }
            if let onOpenGarage, !settingsVehicleVIN.isEmpty {
                NavigationRow(title: L10n.text("Open Garage"), action: onOpenGarage)
            }
        }
    }

    @ViewBuilder
    private var appearanceModeSection: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L10n.text("Mode"))
                .hisType(.label, weight: .semibold)
                .foregroundStyle(HisingenTheme.ink)

            HStack(spacing: 8) {
                ForEach(AppearanceMode.allCases, id: \.self) { mode in
                    let isModeSelected = appearanceMode == mode
                    Button {
                        withAnimation(reduceMotion ? nil : Motion.interaction) {
                            appearanceMode = mode
                            preferences.appearanceMode = mode
                        }
                        binder.notify(.presentation)
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: mode.symbol)
                                .hisType(.label, weight: isModeSelected ? .semibold : .regular)
                            Text(mode.title)
                                .hisType(.label, weight: isModeSelected ? .semibold : .regular)
                        }
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 6)
                        .background(
                            isModeSelected ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.04),
                            in: RoundedRectangle(cornerRadius: 0, style: .continuous)
                        )
                        .overlay(
                            RoundedRectangle(cornerRadius: 0, style: .continuous)
                                .stroke(isModeSelected ? HisingenTheme.accent.opacity(0.55) : Color.clear, lineWidth: 1)
                        )
                        .foregroundStyle(isModeSelected ? HisingenTheme.accent : HisingenTheme.ink)
                    }
                    .buttonStyle(.pressable)
                    .accessibilityAddTraits(isModeSelected ? [.isSelected] : [])
                }
            }
        }
    }

    /// Vehicle Image Perspective & Studio Render Preview.
    @ViewBuilder
    private func vehicleImageSection(availableAngles: [CarRenderAngle], supportsMultipleAngles: Bool) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(L10n.text(supportsMultipleAngles ? "Vehicle Perspective" : "Vehicle Image"))
                    .hisType(.label, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                Spacer()
                if supportsMultipleAngles {
                    Text(carRenderAngle.title)
                        .hisType(.caption, weight: .medium)
                        .foregroundStyle(.secondary)
                }
            }

            // Live Studio Render Preview (Async Decoded & Cached)
            SettingsStudioRenderPreview(
                vin: settingsVehicleVIN,
                angle: supportsMultipleAngles ? carRenderAngle.rawValue : (availableAngles.first ?? carRenderAngle).rawValue,
                imageCache: imageCache
            )

            if supportsMultipleAngles {
                LazyVGrid(columns: Self.twoFlexibleColumns, spacing: 8) {
                    ForEach(availableAngles, id: \.self) { angle in
                        let isAngleSelected = carRenderAngle == angle
                        Button {
                            withAnimation(reduceMotion ? nil : Motion.interaction) {
                                carRenderAngle = angle
                                preferences.carRenderAngle = angle
                            }
                            binder.notify(.presentation)
                        } label: {
                            HStack(spacing: 5) {
                                Image(systemName: angle.symbol)
                                    .hisType(.label, weight: isAngleSelected ? .semibold : .regular)
                                Text(angle.title)
                                    .hisType(.label, weight: isAngleSelected ? .semibold : .regular)
                                    .lineLimit(1)
                                    .minimumScaleFactor(0.9)
                            }
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 6)
                            .padding(.horizontal, 4)
                            .background(
                                isAngleSelected ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.04),
                                in: RoundedRectangle(cornerRadius: 0, style: .continuous)
                            )
                            .overlay(
                                RoundedRectangle(cornerRadius: 0, style: .continuous)
                                    .stroke(isAngleSelected ? HisingenTheme.accent.opacity(0.55) : Color.clear, lineWidth: 1)
                            )
                            .foregroundStyle(isAngleSelected ? HisingenTheme.accent : HisingenTheme.ink)
                        }
                        .buttonStyle(.pressable)
                        .accessibilityAddTraits(isAngleSelected ? [.isSelected] : [])
                    }
                }
            }
        }
    }

    private var nowReadingsSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L10n.text("Battery and Range"))
                .hisType(.label, weight: .semibold)
                .foregroundStyle(HisingenTheme.ink)
                .accessibilityAddTraits(.isHeader)

            Picker(L10n.text("Position relative to car"), selection: binder(\.nowReadingsPosition, .panelLayout)) {
                ForEach(NowReadingsPosition.allCases, id: \.self) { position in
                    Text(position.title).tag(position)
                }
            }

            Picker(L10n.text("First reading"), selection: binder(\.nowFirstReading, .panelLayout)) {
                ForEach(NowFirstReading.allCases, id: \.self) { reading in
                    Text(reading.title).tag(reading)
                }
            }

        }
        .pickerStyle(.menu)
        .controlSize(.small)
        .hisType(.body)
    }

    @ViewBuilder
    private var themeCategorySection: some View {
        // Category Filter Pills
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 6) {
                ForEach(ThemeCategory.allCases, id: \.self) { cat in
                    categoryFilterButton(cat)
                }
            }
            .padding(.vertical, 2)
        }
    }

    @ViewBuilder
    private var themeGridSection: some View {
        // 2-Column Responsive Grid of Themes
        LazyVGrid(columns: Self.twoFlexibleColumns, spacing: 8) {
            ForEach(filteredThemes, id: \.self) { theme in
                themeTile(theme)
            }
            if selectedThemeCategory == .all || selectedThemeCategory == .custom {
                createThemeTile
            }
        }

        Text(L10n.text("Monochrome Precision and Heritage Blue are independent themes based on publicly documented design principles from Polestar and Volvo Cars. No affiliation or endorsement is implied."))
            .hisType(.micro)
            .foregroundStyle(.secondary)
            .hisCaptionLeading()
            .fixedSize(horizontal: false, vertical: true)

        Divider().opacity(HisingenTheme.dividerOpacity)
    }

    @ViewBuilder
    private var panelSizeSection: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                VStack(alignment: .leading, spacing: 1) {
                    HStack(spacing: 5) {
                        Text(L10n.text("Panel Size"))
                            .hisType(.body, weight: .medium)
                        if customSizeEnabled {
                            Text(L10n.text("Custom"))
                                .hisType(.micro, weight: .bold)
                                .padding(.horizontal, 6)
                                .padding(.vertical, 1.5)
                                .background(HisingenTheme.accent.opacity(0.12), in: RoundedRectangle(cornerRadius: 0))
                                .foregroundStyle(HisingenTheme.accent)
                        }
                    }
                    Text(L10n.text("Dropdown panel preset: applies instantly"))
                        .hisType(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Picker("", selection: $panelSize) {
                    ForEach(PanelSize.allCases, id: \.self) { size in
                        Text(size.title).tag(size)
                    }
                }
                .accessibilityLabel(L10n.text("Panel Size"))
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 160)
            }

            PanelCustomSizeControls(
                isEnabled: $customSizeEnabled,
                width: $customWidth,
                height: $customHeight,
                hasCommittedSize: preferences.customPanelSizeEnabled,
                seedValues: { [panelSize] in
                    (Double(panelSize.width), Double(panelSize.idealHeight))
                },
                onCommit: {
                    preferences.customPanelSizeEnabled = customSizeEnabled
                    preferences.customPanelWidth = customWidth
                    preferences.customPanelHeight = customHeight
                    binder.notify(.presentation)
                }
            )

            HStack(spacing: 8) {
                HStack(spacing: 6) {
                    Text(L10n.text("Current:"))
                        .hisType(.label, weight: .medium)
                        .foregroundStyle(.secondary)
                    Image(systemName: "ruler")
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.accent)
                    Text(resolvedLayout.dimensionsLabel)
                        .hisType(.label, weight: .semibold)
                        .monospacedDigit()
                }
                Spacer(minLength: 8)
                PanelProportionPreview(layout: resolvedLayout)
                Button {
                    resetPanelGeometry()
                } label: {
                    Text(L10n.text("Reset Sizes"))
                        .hisType(.caption, weight: .semibold)
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(L10n.text("Back to Standard panel and density"))
            }
            .padding(.vertical, 2)
        }
    }

    private var textSizeSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L10n.text("Text Size"))
                .hisType(.body, weight: .medium)
            UnderlineSegments(
                options: TextSize.allCases.map { ($0, $0.title) },
                selection: $textSize,
                accessibilityLabel: L10n.text("Text Size")
            )
            Text(L10n.text("Applies to the panel and Settings. From 125% cards stack in one column."))
                .hisType(.label)
                .hisCaptionLeading()
                .foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var contentDensitySection: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                VStack(alignment: .leading, spacing: 1) {
                    Text(L10n.text("Content Density"))
                        .hisType(.body, weight: .medium)
                    Text(L10n.text("How tightly rows and cards are packed"))
                        .hisType(.caption)
                        .hisCaptionLeading()
                        .fixedSize(horizontal: false, vertical: true)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Picker("", selection: $contentDensity) {
                    ForEach(ContentDensity.allCases, id: \.self) { density in
                        Text(density.title).tag(density)
                    }
                }
                .accessibilityLabel(L10n.text("Content Density"))
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 160)
            }

            HStack(spacing: 6) {
                Text(L10n.text("Current:"))
                    .hisType(.label, weight: .medium)
                    .foregroundStyle(.secondary)
                HStack(spacing: 4) {
                    Image(systemName: contentDensity.symbol)
                        .hisType(.caption)
                        .foregroundStyle(HisingenTheme.accent)
                    Text(contentDensity.subtitle)
                        .hisType(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.9)
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 3)
                .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 0))
                Spacer()
            }
            .padding(.vertical, 2)
        }
    }

    // MARK: - Helpers

    private func categoryFilterButton(_ cat: ThemeCategory) -> some View {
        let isSelected = selectedThemeCategory == cat
        let count = themeCategoryCount(cat)
        return Button {
            withAnimation(reduceMotion ? nil : Motion.interaction) {
                selectedThemeCategory = cat
            }
        } label: {
            HStack(spacing: 4) {
                Text(cat.title)
                Text("\(count)")
                    .hisType(.micro, weight: .bold)
                    .opacity(0.85)
            }
            .hisType(.label, weight: isSelected ? .semibold : .regular)
            .padding(.horizontal, 9)
            .padding(.vertical, 4)
            .background(
                isSelected ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.05),
                in: RoundedRectangle(cornerRadius: 0)
            )
            .foregroundStyle(isSelected ? HisingenTheme.accent : Color.primary)
        }
        .buttonStyle(.pressable)
    }

    private func select(_ theme: AppTheme) {
        withAnimation(reduceMotion ? nil : Motion.interaction) {
            appTheme = theme
            preferences.setBrandTheme(theme, for: preferences.activeBrand)
        }
        binder.notify(.presentation)
    }

    private func beginEditing(_ id: String) {
        guard let definition = CustomThemeStore.definition(id: id) else { return }
        editingIsNew = false
        editingTheme = definition
    }

    /// Starts a new theme from the active one's colours, so the first preview already looks like
    /// the panel the reader is used to.
    private var createThemeTile: some View {
        Button {
            let current = HisingenTheme.palette(for: appTheme)
            var definition = CustomThemeDefinition.blank(named: L10n.text("My Theme"))
            definition.accentHex = current.accentHex
            definition.lightBackgroundHex = ThemeRGB(r: current.canvasLightRGB.r, g: current.canvasLightRGB.g,
                                                     b: current.canvasLightRGB.b).hex
            definition.darkBackgroundHex = ThemeRGB(r: current.canvasDarkRGB.r, g: current.canvasDarkRGB.g,
                                                    b: current.canvasDarkRGB.b).hex
            editingIsNew = true
            editingTheme = definition
        } label: {
            HStack(spacing: 6) {
                Image(systemName: "plus")
                    .hisSymbolSize(12)
                    .accessibilityHidden(true)
                Text(L10n.text("Create Theme"))
                    .hisType(.subhead)
                Spacer()
            }
            .foregroundStyle(HisingenTheme.ink)
            .padding(9)
            .frame(maxWidth: .infinity, minHeight: 70, alignment: .leading)
            .overlay(Rectangle().strokeBorder(HisingenTheme.hairline, lineWidth: 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
    }

    private func themeTile(_ theme: AppTheme) -> some View {
        let isSelected = appTheme == theme
        // Appearance-aware, unlike the fixed hex this replaced. The swatch dots below still use
        // `previewHexColors`, which are meant to be literal.
        let accentColor = HisingenTheme.accent(for: theme)
        return Button {
            guard appTheme != theme else { return }
            select(theme)
        } label: {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 4) {
                    HStack(spacing: 3) {
                        ForEach(theme.previewHexColors, id: \.self) { hex in
                            Circle()
                                .fill(swatchColor(hex))
                                .frame(width: 8, height: 8)
                        }
                    }
                    Spacer()
                    if isSelected {
                        Image(systemName: "checkmark.circle.fill")
                            .hisType(.heading, weight: .bold)
                            .foregroundStyle(accentColor)
                    } else {
                        Circle()
                            .stroke(Color.secondary.opacity(0.3), lineWidth: 1)
                            .frame(width: 12, height: 12)
                    }
                }

                Text(theme.title)
                    .hisType(.label, weight: isSelected ? .bold : .semibold)
                    .foregroundStyle(isSelected ? Color.primary : Color.primary.opacity(0.85))
                    .lineLimit(1)
                    .minimumScaleFactor(0.9)

                Text(theme.subtitle)
                    .hisType(.micro)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                    .hisCaptionLeading()
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(9)
            .frame(maxWidth: .infinity, minHeight: 70, alignment: .topLeading)
            .background(
                RoundedRectangle(cornerRadius: 0, style: .continuous)
                    .fill(isSelected ? accentColor.opacity(0.12) : Color.primary.opacity(0.04))
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(theme.title): \(theme.subtitle)")
        .accessibilityAddTraits(isSelected ? [.isSelected, .isButton] : .isButton)
        .overlay(alignment: .bottomTrailing) {
            if let id = theme.customID {
                Button { beginEditing(id) } label: {
                    HStack(spacing: 4) {
                        Text(L10n.text("Edit"))
                            .hisType(.label)
                        Image(systemName: "arrow.right")
                            .hisSymbolSize(9)
                            .accessibilityHidden(true)
                    }
                    .foregroundStyle(HisingenTheme.ink)
                    .padding(9)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.pressable)
                .accessibilityLabel(L10n.format("Edit %@", theme.title))
            }
        }
        .contextMenu {
            if let id = theme.customID {
                Button(L10n.text("Edit Theme")) { beginEditing(id) }
            }
        }
    }

    /// Swatch colour for a `Palette` preview hex. Those values are compile-time literals, so a
    /// parse failure is a programming error: it asserts in debug and falls back to the
    /// neutral ink token in release instead of an off-palette grey.
    private func swatchColor(_ hex: String) -> Color {
        guard let color = Color(hex: hex) else {
            assertionFailure("Invalid theme swatch hex: \(hex)")
            return HisingenTheme.inkMuted
        }
        return color
    }
}

@MainActor
struct SettingsStudioRenderPreview: View {
    let vin: String
    let angle: Int
    let imageCache: CarImageCache
    @State private var artwork: VehicleArtworkStore.Artwork?
    /// Bumped with every assignment: tying the Image's identity to it makes a new
    /// decode an insert+remove (both opacity-transitioning) instead of a content snap.
    @State private var artworkGeneration = 0

    var body: some View {
        ZStack {
            RadialGradient(
                colors: [Color.primary.opacity(0.05), Color.clear],
                center: .center,
                startRadius: 30,
                endRadius: 140
            )

            if let cgImage = artwork?.image {
                Image(decorative: cgImage, scale: 1.0)
                    .resizable()
                    .aspectRatio(contentMode: .fit)
                    .scaleEffect(1.22, anchor: .center)
                    .padding(.horizontal, 4)
                    .id(artworkGeneration)
                    .transition(.opacity)
            }
        }
        .frame(maxWidth: .infinity)
        .frame(height: 165)
        .background(Color.primary.opacity(0.03), in: RoundedRectangle(cornerRadius: 0, style: .continuous))
        .clipShape(RoundedRectangle(cornerRadius: 0, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 0, style: .continuous)
                .stroke(Color.primary.opacity(0.08), lineWidth: 1)
        )
        .hisAnimation(Motion.theme, value: angle)
        .task(id: "\(vin)#\(angle)") {
            let store = VehicleArtworkStore.shared
            let budget = 600
            let source = VehicleArtworkStore.source(vin: vin, angle: angle)
            if let data = await imageCache.displayImage(for: vin, angle: angle), !Task.isCancelled {
                if let cached = store.cached(source: source, data: data, pixelBudget: budget) {
                    assignArtwork(cached)
                } else {
                    assignArtwork(await store.artwork(source: source, data: data, pixelBudget: budget))
                }
            }
        }
    }

    /// Decodes finish outside any SwiftUI transaction; wrapping here is what lets
    /// the arrival transition (and the angle-swap crossfade) actually play.
    private func assignArtwork(_ newArtwork: VehicleArtworkStore.Artwork?) {
        withAnimation(Motion.resolveCrossfade(Motion.theme)) {
            artwork = newArtwork
            artworkGeneration += 1
        }
    }
}
