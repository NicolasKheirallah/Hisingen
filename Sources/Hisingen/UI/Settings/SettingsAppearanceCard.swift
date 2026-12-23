import AppKit
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

/// The Appearance pages and the panel page. Every value is read from the store when the page draws,
/// so an undo or an import shows at once.
@MainActor
struct SettingsAppearanceCard: View {
    enum Group { case themes, text, vehicle, panel }

    var state: VehicleState?
    var imageCache: CarImageCache
    let binder: PreferenceBinder
    let group: Group
    var onOpenGarage: (() -> Void)?

    /// The theme being created or edited, and whether it is new.
    @State private var editingTheme: CustomThemeDefinition?
    @State private var editingIsNew = false
    @State private var shareProblem: String?
    /// Read once per vehicle and refresh, never from `body`: the lookup reaches the image database.
    @State private var availableAngles: [CarRenderAngle] = []

    private var preferences: PreferencesStore { binder.preferences }
    private var vin: String { state?.identity.vin ?? preferences.vin }

    var body: some View {
        content
            .sheet(item: $editingTheme) { definition in
                CustomThemeEditor(
                    definition: definition, isNew: editingIsNew,
                    onSave: { saved in
                        CustomThemeStore.save(saved, defaults: preferences.d)
                        editingTheme = nil
                        if editingIsNew { select(saved.theme) } else { preferences.syncAppThemeStorageKey() }
                        commit()
                    },
                    onDelete: editingIsNew ? nil : {
                        CustomThemeStore.delete(id: definition.id, defaults: preferences.d)
                        preferences.syncAppThemeStorageKey()
                        editingTheme = nil
                        commit()
                    },
                    onCancel: { editingTheme = nil })
            }
            .task(id: "\(vin)|\(state?.freshness.fetchedAt.timeIntervalSince1970 ?? 0)") { await loadAngles() }
    }

    @ViewBuilder
    private var content: some View {
        switch group {
        case .themes: themes
        case .text: text
        case .vehicle: vehicle
        case .panel: panel
        }
    }

    private func commit() {
        binder.bump()
        binder.notify(.presentation)
    }

    // MARK: Theme

    private var themes: some View {
        SettingsCard(L10n.text("Theme"), accessory: {
            Button(L10n.text("Import Theme…"), action: importTheme)
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        }, content: {
            SettingsRow(L10n.text("Mode")) {
                SettingsMenuPicker(L10n.text("Mode"), selection: binder(\.appearanceMode, .presentation),
                                   options: AppearanceMode.allCases) { $0.title }
            }
            scope
            if let shareProblem { InlineValidationLabel(message: shareProblem).padding(.vertical, 6) }
            grid.padding(.vertical, 8)
            SettingsNote(L10n.text("Monochrome Precision and Heritage Blue are independent themes based on publicly documented design principles from Polestar and Volvo Cars. No affiliation or endorsement is implied."))
        })
    }

    /// Says which cars the next click changes, because the answer depends on the car on screen.
    @ViewBuilder
    private var scope: some View {
        let brand = preferences.activeBrand.displayName
        if let override = preferences.vehicleThemeOverride(for: vin) {
            SettingsRow(L10n.text("This vehicle has its own theme"),
                        detail: L10n.format("Picking a theme below replaces %@ on this vehicle only.", override.title)) {
                Button(L10n.format("Use the %@ Theme", brand)) {
                    preferences.setVehicleTheme(nil, for: vin)
                    preferences.syncAppThemeStorageKey()
                    commit()
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
        } else {
            SettingsRow(L10n.format("Theme for %@ vehicles", brand),
                        detail: L10n.text("A vehicle can have its own under Vehicles.")) {
                if let onOpenGarage, !vin.isEmpty {
                    Button(L10n.text("Open Vehicles"), action: onOpenGarage)
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                }
            }
        }
    }

    private var grid: some View {
        let custom = CustomThemeStore.all(defaults: preferences.d).map(\.theme)
        return LazyVGrid(columns: [GridItem(.adaptive(minimum: 190), spacing: 8, alignment: .top)], spacing: 8) {
            ForEach(AppTheme.allCases + custom, id: \.self) { theme in
                ThemeTile(theme: theme, isSelected: preferences.appTheme == theme) { select(theme) }
                    .overlay(alignment: .topTrailing) {
                        if let id = theme.customID { customMenu(id, theme) }
                    }
            }
            createTile
        }
    }

    private func select(_ theme: AppTheme) {
        guard preferences.appTheme != theme else { return }
        withAnimation(Motion.resolve(Motion.interaction)) {
            preferences.selectTheme(theme, forShownVehicle: vin)
            binder.bump()
        }
        binder.notify(.presentation)
    }

    private func customMenu(_ id: String, _ theme: AppTheme) -> some View {
        Menu {
            Button(L10n.text("Edit Theme")) {
                guard let definition = CustomThemeStore.definition(id: id, defaults: preferences.d) else { return }
                editingIsNew = false
                editingTheme = definition
            }
            Button(L10n.text("Export Theme…")) { exportTheme(id) }
        } label: {
            Image(systemName: "ellipsis")
                .hisType(.label)
                .frame(width: 26, height: 26)
                .background(HisingenTheme.canvas)
                .contentShape(Rectangle())
        }
        .menuStyle(.button)
        .buttonStyle(.pressable)
        .menuIndicator(.hidden)
        .fixedSize()
        .padding(4)
        .accessibilityLabel(L10n.format("Options for %@", theme.title))
    }

    /// Starts from the active theme's colours, so the first preview already looks like the panel
    /// the reader is used to.
    private var createTile: some View {
        Button {
            let current = HisingenTheme.palette(for: preferences.appTheme)
            let light = current.canvasLightRGB, dark = current.canvasDarkRGB
            var definition = CustomThemeDefinition.blank(named: L10n.text("My Theme"))
            definition.accentHex = current.accentHex
            definition.lightBackgroundHex = ThemeRGB(r: light.r, g: light.g, b: light.b).hex
            definition.darkBackgroundHex = ThemeRGB(r: dark.r, g: dark.g, b: dark.b).hex
            editingIsNew = true
            editingTheme = definition
        } label: {
            let palette = HisingenTheme.palette(for: preferences.appTheme)
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 4) {
                    Image(systemName: "plus").hisType(.title).foregroundStyle(HisingenTheme.ink)
                    Spacer(minLength: 8)
                    // The three colours a theme is made of, starting from the one in use.
                    swatch(palette.accent)
                    swatch(Self.colour(palette.canvasLightRGB))
                    swatch(Self.colour(palette.canvasDarkRGB))
                }
                .padding(10)
                .overlay(alignment: .bottom) { Rectangle().fill(HisingenTheme.hairline).frame(height: 1) }
                .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(L10n.text("Create Theme")).hisType(.body).foregroundStyle(HisingenTheme.ink)
                    Text(L10n.text("Choose an accent and two backgrounds"))
                        .hisType(.label)
                        .hisCaptionLeading()
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .lineLimit(2, reservesSpace: true)
                        .multilineTextAlignment(.leading)
                }
                .padding(.horizontal, 10)
                .padding(.bottom, 10)
            }
            .frame(maxWidth: .infinity, minHeight: 100, alignment: .topLeading)
            .overlay(Rectangle().strokeBorder(HisingenTheme.hairline, lineWidth: 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
    }

    private func swatch(_ colour: Color) -> some View {
        Rectangle()
            .fill(colour)
            .overlay(Rectangle().strokeBorder(HisingenTheme.hairline, lineWidth: 1))
            .frame(width: 16, height: 16)
    }

    private static func colour(_ value: (r: Double, g: Double, b: Double)) -> Color {
        Color(red: value.r, green: value.g, blue: value.b)
    }

    private func exportTheme(_ id: String) {
        guard let definition = CustomThemeStore.definition(id: id, defaults: preferences.d),
              let data = try? SharedSettingsFile.data(for: definition) else { return }
        FileExport.save(data, type: .json, filename: SharedSettingsFile.filename(definition.name)) { _, error in
            shareProblem = error.map { L10n.format("Export failed: %@", $0.localizedDescription) }
        }
    }

    private func importTheme() {
        SettingsFilePicker.choose(.json) { result in
            do {
                guard case .theme(let theme) = try SharedSettingsFile.read(result.get()) else {
                    throw SharedSettingsFile.Failure.unreadable
                }
                CustomThemeStore.save(theme, defaults: preferences.d)
                shareProblem = nil
                select(theme.theme)
            } catch {
                shareProblem = L10n.format("Import failed: %@", error.localizedDescription)
            }
        }
    }

    // MARK: Text and density

    private var text: some View {
        SettingsCard(L10n.text("Text & Density")) {
            SettingsPickerRow(L10n.text("Text size"),
                              detail: L10n.text("Applies to the panel and Settings. From 125% cards stack in one column."),
                              selection: binder(\.textSize, .presentation), options: TextSize.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Content density"), detail: preferences.contentDensity.subtitle,
                              selection: binder(\.contentDensity, .presentation), options: ContentDensity.allCases) { $0.title }
        }
    }

    // MARK: Car on Now

    private var vehicle: some View {
        let angle = availableAngles.contains(preferences.carRenderAngle)
            ? preferences.carRenderAngle : availableAngles.first ?? preferences.carRenderAngle
        return SettingsCard(L10n.text("Car on Now")) {
            if !availableAngles.isEmpty {
                SettingsStudioRenderPreview(vin: vin, angle: angle.rawValue, imageCache: imageCache)
                    .padding(.vertical, 8)
            }
            if availableAngles.count > 1 {
                SettingsPickerRow(L10n.text("Vehicle Perspective"),
                                  selection: Binding(get: { angle }, set: { binder(\.carRenderAngle, .presentation).wrappedValue = $0 }),
                                  options: availableAngles) { $0.title }
            }
            SettingsPickerRow(L10n.text("First reading"), selection: binder(\.nowFirstReading, .panelLayout),
                              options: NowFirstReading.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Position relative to car"), selection: binder(\.nowReadingsPosition, .panelLayout),
                              options: NowReadingsPosition.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Model badge position"), detail: L10n.text("Placement of model & year label"),
                              selection: binder(\.vehicleModelBadgePosition, .presentation),
                              options: VehicleModelBadgePosition.allCases) { $0.title }
            SettingsPickerRow(L10n.text("License plate position"), detail: L10n.text("Placement of registration plate"),
                              selection: binder(\.registrationBadgePosition, .presentation),
                              options: RegistrationNumberBadgePosition.allCases) { $0.title }
            SettingsPickerRow(L10n.text("Vehicle display name"), detail: L10n.format("Shown as %@", shownTitle),
                              selection: binder(\.vehicleLabelFormat, .presentation),
                              options: VehicleLabelFormat.allCases) { $0.title }
        }
    }

    private var shownTitle: String {
        preferences.formattedVehicleTitle(
            vin: vin, modelName: state?.identity.modelName, modelYear: state?.identity.modelYear,
            registrationNo: state?.identity.registrationNo, format: preferences.vehicleLabelFormat)
    }

    private func loadAngles() async {
        guard group == .vehicle else { return }
        let stored = await imageCache.exteriorAngles(for: vin)
        guard !Task.isCancelled else { return }
        availableAngles = CarRenderAngle.allCases.filter { stored.contains($0.rawValue) }
    }

    // MARK: Panel

    private var panel: some View {
        SettingsCard(L10n.text("Panel"), accessory: {
            if preferences.panelSize != .standard || preferences.customPanelSizeEnabled {
                Button(L10n.text("Reset Size")) {
                    preferences.panelSize = .standard
                    preferences.customPanelSizeEnabled = false
                    commit()
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
            }
        }, content: {
            SettingsPickerRow(L10n.text("Panel auto-close"), detail: preferences.panelCloseBehavior.subtitle,
                              selection: binder(\.panelCloseBehavior, .presentation),
                              options: PanelCloseBehavior.allCases) { $0.title }
            SettingsToggleRow(L10n.text("Floating Charging Panel"),
                              detail: L10n.text("Small always-on-top panel with charge progress while plugged in."),
                              isOn: binder(\.floatingChargingPanelEnabled, .presentation))
            SettingsPickerRow(L10n.text("Panel size"), detail: panelMeasure, selection: Binding(
                get: { preferences.customPanelSizeEnabled ? nil : preferences.panelSize },
                set: { (choice: PanelSize?) in
                    if let choice {
                        preferences.panelSize = choice
                        preferences.customPanelSizeEnabled = false
                    } else {
                        startCustomSize()
                    }
                    commit()
                }), options: PanelSize.allCases.map(Optional.some) + [nil]) { $0?.title ?? L10n.text("Custom") }
            if preferences.customPanelSizeEnabled {
                VStack(spacing: 0) {
                    slider(L10n.text("Panel width"), \.customPanelWidth, PanelLayout.minimumWidth...PanelLayout.maximumWidth, step: 10)
                    slider(L10n.text("Panel height"), \.customPanelHeight, PanelLayout.minimumHeight...PanelLayout.maximumHeight, step: 20)
                }
                .transition(.hisDrop)
            }
        })
        .hisAnimation(Motion.layout, value: preferences.customPanelSizeEnabled)
    }

    private var panelMeasure: String {
        let layout = PanelLayout.resolve(from: preferences)
        return L10n.format("%@ × %@ points", Format.number(Double(layout.width), decimals: 0),
                           Format.number(Double(layout.unclampedHeight), decimals: 0))
    }

    /// Custom starts at the size on screen, so choosing it moves nothing, unless a custom size was
    /// saved earlier.
    private func startCustomSize() {
        if preferences.customPanelWidth <= 0 || preferences.customPanelHeight <= 0 {
            preferences.customPanelWidth = Double(preferences.panelSize.width)
            preferences.customPanelHeight = Double(preferences.panelSize.idealHeight)
        }
        preferences.customPanelSizeEnabled = true
    }

    private func slider(_ title: String, _ path: ReferenceWritableKeyPath<PreferencesStore, Double>,
                        _ range: ClosedRange<CGFloat>, step: Double) -> some View {
        SettingsRow(title, isDependent: true) {
            HStack(spacing: 10) {
                Slider(value: Binding(get: { preferences[keyPath: path] }, set: { value in
                    let snapped = (value / step).rounded() * step
                    guard snapped != preferences[keyPath: path] else { return }
                    preferences[keyPath: path] = snapped
                    commit()
                }), in: Double(range.lowerBound)...Double(range.upperBound))
                    .controlSize(.small)
                    .frame(width: 180)
                    .accessibilityLabel(title)
                Text(Format.number(preferences[keyPath: path], decimals: 0))
                    .hisType(.body)
                    .monospacedDigit()
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .frame(width: 42, alignment: .trailing)
            }
        }
    }
}

/// A theme as the panel would draw it: its surface, a figure, and its accent.
@MainActor
private struct ThemeTile: View {
    let theme: AppTheme
    let isSelected: Bool
    let action: () -> Void

    var body: some View {
        let palette = HisingenTheme.palette(for: theme)
        Button(action: action) {
            VStack(alignment: .leading, spacing: 8) {
                HStack(alignment: .lastTextBaseline, spacing: 8) {
                    Text(verbatim: "72").hisType(.title).foregroundStyle(palette.ink)
                    Rectangle().fill(palette.accent).frame(height: 4)
                }
                .padding(10)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(palette.canvas)
                .overlay(alignment: .bottom) { Rectangle().fill(HisingenTheme.hairline).frame(height: 1) }
                .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(theme.title).hisType(.body, weight: isSelected ? .semibold : .regular).foregroundStyle(HisingenTheme.ink)
                    Text(theme.subtitle)
                        .hisType(.label)
                        .hisCaptionLeading()
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .lineLimit(2, reservesSpace: true)
                        .multilineTextAlignment(.leading)
                }
                .padding(.horizontal, 10)
                .padding(.bottom, 10)
            }
            .frame(maxWidth: .infinity, minHeight: 100, alignment: .topLeading)
            .overlay(Rectangle().strokeBorder(isSelected ? HisingenTheme.ink : HisingenTheme.hairline, lineWidth: isSelected ? 2 : 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(theme.title): \(theme.subtitle)")
        .accessibilityAddTraits(isSelected ? [.isSelected, .isButton] : .isButton)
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
