import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Vehicles: the garage, and under it one page for the car chosen in it.
@MainActor
struct SettingsFleetCard: View {
    let fleet: FleetSnapshot
    let imageCache: CarImageCache
    let binder: PreferenceBinder
    /// The car whose settings are open. Shared with the references below, so both describe one car.
    @Binding var selection: String?

    private var prefs: PreferencesStore { binder.preferences }
    private var vins: [String] { fleet.vehicles(orderedBy: prefs.garageVehicleOrder) }

    /// The chosen car while it is still in the garage, otherwise the one the app shows.
    static func resolved(_ selection: String?, vins: [String], active: String) -> String? {
        if let selection, vins.contains(selection) { return selection }
        return vins.contains(active) ? active : vins.first
    }

    var body: some View {
        let vins = vins
        let chosen = Self.resolved(selection, vins: vins, active: prefs.vin)
        VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
            SettingsCard(L10n.text("Garage"), note: vins.count > 1
                ? L10n.text("Choose a car to change its settings. The arrows set the order used everywhere in Hisingen.") : nil) {
                if vins.isEmpty {
                    SettingsNote(L10n.text("No vehicles yet. Sign in under Connections to add your cars."))
                }
                ForEach(Array(vins.enumerated()), id: \.element) { index, vin in
                    row(vin, at: index, of: vins, isChosen: vin == chosen && vins.count > 1)
                }
                if vins.count > 1, let totals { SettingsNote(totals).padding(.top, 10) }
                if !detached.isEmpty { signedOut }
            }
            if let chosen { page(for: chosen) }
        }
    }

    // MARK: Garage list

    private func name(_ vin: String) -> String {
        automationVehicleTitle(vin, fleet: fleet, preferences: prefs)
    }

    private func brand(_ vin: String) -> VehicleBrand {
        fleet.snapshot(for: vin)?.model.brand ?? (VehicleBrand.isVolvoVIN(vin) ? .volvo : .polestar)
    }

    private func reading(_ vin: String) -> String {
        guard let state = fleet.snapshot(for: vin) else { return L10n.text("No reading yet") }
        var parts: [String] = []
        if let level = state.energy.batteryPercentage ?? state.fuelSystem.levelPercent { parts.append(Format.percent(level)) }
        if let range = state.primaryRangeKm { parts.append(Format.distance(km: range, unit: prefs.distanceUnit)) }
        if let locked = state.exteriorStatus?.isLocked { parts.append(locked ? L10n.text("Locked") : L10n.text("Unlocked")) }
        parts.append(state.freshnessDescription)
        return parts.joined(separator: " · ")
    }

    private func row(_ vin: String, at index: Int, of vins: [String], isChosen: Bool) -> some View {
        let title = name(vin)
        return HStack(spacing: 10) {
            Button { selection = vin } label: {
                HStack(spacing: 10) {
                    SettingsFleetThumbnailView(vin: vin, brandIcon: brand(vin) == .polestar ? "bolt.car" : "car", imageCache: imageCache)
                        .frame(width: 48)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(title).hisType(.body, weight: isChosen ? .semibold : .regular).foregroundStyle(HisingenTheme.ink)
                        Text(reading(vin)).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    }
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.pressable)
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(isChosen ? .isSelected : [])
            if vin == prefs.vin {
                SettingsBadge(L10n.text("Shown now"))
            } else {
                Button(L10n.text("Show")) { binder.notify(.selectVehicle(vin)) }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
                    .accessibilityLabel(L10n.format("Show %@", title))
            }
            if vins.count > 1 {
                HStack(spacing: 0) {
                    arrow("arrow.up", L10n.format("Move %@ up", title)) { move(index, by: -1) }
                        .disabled(index == 0).opacity(index == 0 ? 0.25 : 1)
                    arrow("arrow.down", L10n.format("Move %@ down", title)) { move(index, by: 1) }
                        .disabled(index == vins.count - 1).opacity(index == vins.count - 1 ? 0.25 : 1)
                }
            }
        }
        .padding(.vertical, SettingsMetrics.rowPadding)
        .padding(.leading, vins.count > 1 ? 10 : 0)
        .overlay(alignment: .leading) {
            if isChosen { Rectangle().fill(HisingenTheme.ink).frame(width: 2).accessibilityHidden(true) }
        }
        .overlay(alignment: .bottom) { PanelRule() }
    }

    private func arrow(_ symbol: String, _ label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).hisType(.label).frame(width: 24, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .help(label)
        .accessibilityLabel(label)
    }

    private func move(_ index: Int, by offset: Int) {
        var order = vins
        guard order.indices.contains(index), order.indices.contains(index + offset) else { return }
        order.swapAt(index, index + offset)
        withAnimation(Motion.resolve(Motion.layout)) {
            prefs.garageVehicleOrder = order
            binder.bump()
        }
        binder.notify(.presentation)
    }

    /// One line for the garage as a whole, only when every car has the readings it adds up.
    private var totals: String? {
        let summary = VehicleFleetSummary(states: vins.compactMap { fleet.snapshot(for: $0) })
        guard let range = summary.rangeKm, let odometer = summary.odometerKm else { return nil }
        return L10n.format("Together: %@ of range and %@ driven.",
                           Format.distance(km: range, grouped: true, unit: prefs.distanceUnit),
                           Format.distance(km: odometer, grouped: true, unit: prefs.distanceUnit))
    }

    // MARK: One car

    private func page(for vin: String) -> some View {
        SettingsCard(name(vin)) {
            SettingsFieldRow(L10n.text("Nickname"), placeholder: L10n.text("Nickname"), width: 170,
                             value: prefs.vehicleNickname(for: vin)) { text in
                prefs.setVehicleNickname(text, for: vin)
                changed(.presentation)
                return nil
            }
            SettingsPickerRow(
                L10n.text("Theme"), detail: L10n.text("Used whenever this car is shown."),
                selection: Binding<AppTheme?>(
                    get: { prefs.vehicleThemeOverride(for: vin) },
                    set: {
                        prefs.setVehicleTheme($0, for: vin)
                        prefs.syncAppThemeStorageKey()
                        changed(.presentation)
                    }),
                options: [nil] + (AppTheme.allCases + CustomThemeStore.all(defaults: prefs.d).map(\.theme)).map(Optional.some)
            ) { $0?.title ?? L10n.text("Use Brand Default") }
            SettingsToggleRow(
                L10n.text("Mute alerts"), detail: L10n.text("No alerts about this car, whatever is on under Notifications."),
                isOn: Binding(get: { prefs.isMuted(vin: vin) }, set: {
                    prefs.setMuted($0, for: vin)
                    Notifier.shared?.vehicleMuteDidChange(vin: vin)
                    changed(.notifications)
                }))
            SettingsRow(L10n.text("VIN")) {
                Text(prefs.privacyRedactionEnabled ? "•••·\(vin.suffix(4))" : vin)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .textSelection(.enabled)
                    .privacySensitive(prefs.privacyRedactionEnabled)
            }
        }
        .id(vin)
    }

    private func changed(_ change: SettingsChange) {
        binder.bump()
        binder.notify(change)
    }

    // MARK: Signed out

    private var detached: [DetachedVehicle] {
        let order = prefs.garageVehicleOrder.map(\.normalizedVIN)
        return prefs.detachedVehicles(for: prefs.activeBrand).sorted {
            let left = order.firstIndex(of: $0.vin.normalizedVIN) ?? Int.max
            let right = order.firstIndex(of: $1.vin.normalizedVIN) ?? Int.max
            return left == right ? $0.vin < $1.vin : left < right
        }
    }

    /// The saved label was captured before the per-vehicle clear dropped the nickname. Hide it
    /// again when privacy redaction is on now, not only when it was on at sign-out.
    private func detachedTitle(_ vehicle: DetachedVehicle) -> String {
        guard !prefs.privacyRedactionEnabled else { return vehicle.brand.displayName }
        let title = vehicle.title.trimmingCharacters(in: .whitespacesAndNewlines)
        return title.isEmpty ? vehicle.brand.displayName : title
    }

    @ViewBuilder
    private var signedOut: some View {
        SettingsGroupHeading(L10n.text("Signed Out Vehicles"))
        SettingsNote(L10n.text("These vehicles stay on your account. Bring one back to use it here."))
        ForEach(detached, id: \.vin) { vehicle in
            SettingsActionRow(
                title: detachedTitle(vehicle), detail: prefs.displayVIN(vehicle.vin), button: L10n.text("Bring Back"),
                accessibilityName: L10n.format("Bring back %@", detachedTitle(vehicle))
            ) { binder.notify(.reconnectVehicle(vehicle.vin)) }
        }
    }
}

@MainActor
struct SettingsFleetThumbnailView: View {
    let vin: String
    let brandIcon: String
    let imageCache: CarImageCache
    @State private var artwork: VehicleArtworkStore.Artwork?

    var body: some View {
        Group {
            if let cgImage = artwork?.image {
                Image(decorative: cgImage, scale: 1.0)
                    .resizable()
                    .aspectRatio(contentMode: .fit)
                    .frame(width: 44, height: 26)
                    .background(Color.primary.opacity(0.035), in: RoundedRectangle(cornerRadius: 0))
                    .transition(.opacity)
            } else {
                ZStack {
                    RoundedRectangle(cornerRadius: 0)
                        .fill(HisingenTheme.palette.studioFill)
                        .frame(width: 28, height: 28)
                    HisSymbol(brandIcon)
                        .hisType(.body)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
                .transition(.opacity)
            }
        }
        .task(id: vin) {
            let store = VehicleArtworkStore.shared
            let budget = 128
            let source = VehicleArtworkStore.source(vin: vin, angle: 0)
            if let data = await imageCache.displayImage(for: vin), !Task.isCancelled {
                // Decode finishes outside any transaction; wrapping the assignment
                // here is what lets the placeholder→artwork crossfade play.
                if let cached = store.cached(source: source, data: data, pixelBudget: budget) {
                    withAnimation(Motion.resolveCrossfade(Motion.theme)) { artwork = cached }
                } else {
                    let decoded = await store.artwork(source: source, data: data, pixelBudget: budget)
                    withAnimation(Motion.resolveCrossfade(Motion.theme)) { artwork = decoded }
                }
            }
        }
    }
}
