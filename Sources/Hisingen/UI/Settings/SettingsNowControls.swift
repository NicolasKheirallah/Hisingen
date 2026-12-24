import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsNowControls: View {
    let binder: PreferenceBinder
    let state: VehicleState?

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var preferences: PreferencesStore { binder.preferences }

    private var vin: String { state?.identity.vin.normalizedVIN ?? "" }
    private var chosen: [NowQuickControl] { preferences.customNowControls(for: vin) ?? preferences.nowQuickControls }

    /// Which control cards sit under the car on Now, drawn as the cards themselves. A chosen tile
    /// carries its position on Now; the order is the order the reader picked them in.
    var body: some View {
        SettingsCard(L10n.text("Controls on Now"),
                     note: L10n.text("Choose the control cards shown under the car. Each still needs its remote feature turned on.")) {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 112), spacing: 8, alignment: .top)],
                      alignment: .leading, spacing: 8) {
                ForEach(NowQuickControl.allCases, id: \.self) { control in
                    nowControlTile(control, position: chosen.firstIndex(of: control).map { $0 + 1 })
                }
            }
            .padding(.vertical, 8)
            if let first = chosen.first, chosen.count > 1 {
                SettingsPickerRow(L10n.text("First control"), selection: Binding(
                    get: { first },
                    set: { primary in save([primary] + chosen.filter { $0 != primary }) }
                ), options: chosen) { $0.title }
            }
            if !vin.isEmpty {
                SettingsToggleRow(
                    L10n.text("Customize controls for this vehicle"),
                    detail: L10n.text("Your other vehicles keep the shared set."),
                    isOn: Binding(
                        get: { preferences.customNowControls(for: vin) != nil },
                        set: { enabled in
                            preferences.setCustomNowControls(enabled ? preferences.nowQuickControls : nil, for: vin)
                            binder.bump()
                            binder.notify(.panelLayout)
                        }))
            }
            SettingsToggleRow(L10n.text("Compact summary"), isOn: binder(\.compactNowSummary, .panelLayout))
            SettingsPickerRow(
                L10n.text("Limit step"),
                detail: L10n.text("How far each press of minus or plus moves a limit, as a share of the highest value your car allows."),
                selection: binder(\.nowLimitStep, .panelLayout), options: LimitStep.allCases) { $0.title }
        }
    }

    private func toggleNowControl(_ control: NowQuickControl) {
        var chosen = self.chosen
        if let index = chosen.firstIndex(of: control) {
            chosen.remove(at: index)
        } else {
            chosen.append(control)
        }
        save(chosen)
    }

    private func save(_ controls: [NowQuickControl]) {
        withAnimation(reduceMotion ? nil : Motion.selection) {
            if preferences.customNowControls(for: vin) != nil {
                preferences.setCustomNowControls(controls, for: vin)
            } else {
                preferences.nowQuickControls = controls
            }
        }
        binder.bump()
        binder.notify(.panelLayout)
    }

    /// Why a chosen control will not draw on this car, or nil when it will.
    private func nowControlBlocker(_ control: NowQuickControl) -> String? {
        let features = preferences.features.enabled
        if !features.contains(control.feature), control != .locks, control != .climate, control != .charging {
            return L10n.format("%@ · %@", control.feature.title, L10n.text("Off"))
        }
        guard let state else { return nil }
        let drawn = NowQuickControl.applicable(
            [control], features: features,
            hasElectricRange: state.powertrain.hasElectricRange,
            profile: state.capabilityProfile,
            supportsTrunkControl: state.otaCapabilities?.supportsTrunkControl == true
        )
        return drawn.isEmpty ? L10n.text("Unavailable") : nil
    }

    private func nowControlSymbol(_ control: NowQuickControl) -> String {
        switch control {
        case .locks: return "lock"
        case .climate: return "fan"
        case .charging: return "bolt"
        case .chargeLimit: return "battery.75percent"
        case .currentLimit: return "gauge.with.dots.needle.bottom.100percent"
        case .airCleaning: return "aqi.medium"
        case .windows: return "car.window.left"
        case .locate: return "light.beacon.max"
        case .tailgate: return "car.side.rear.open"
        }
    }

    private func nowControlTile(_ control: NowQuickControl, position: Int?) -> some View {
        let selected = position != nil
        let blocker = nowControlBlocker(control)
        return Button { toggleNowControl(control) } label: {
            VStack(alignment: .leading, spacing: 6) {
                HStack(alignment: .top) {
                    Text(position.map { "\($0)" } ?? " ")
                        .hisType(.label)
                        .monospacedDigit()
                        .foregroundStyle(HisingenTheme.ink)
                        .accessibilityHidden(true)
                    Spacer()
                    HisSymbol(nowControlSymbol(control))
                        .hisSymbolSize(13)
                        .foregroundStyle(selected ? HisingenTheme.ink : HisingenTheme.inkMuted)
                        .accessibilityHidden(true)
                }
                Text(control.title)
                    .hisType(.subhead)
                    .foregroundStyle(selected ? HisingenTheme.ink : HisingenTheme.inkMuted)
                    .lineLimit(1)
                    .minimumScaleFactor(0.85)
                if let blocker {
                    Text(blocker)
                        .hisType(.micro)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .lineLimit(2)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(10)
            .frame(maxWidth: .infinity, minHeight: 72, alignment: .topLeading)
            .background(selected ? HisingenTheme.palette.studioFill : HisingenTheme.canvas)
            .overlay(
                Rectangle().strokeBorder(selected ? HisingenTheme.ink : HisingenTheme.hairline,
                                         lineWidth: selected ? 2 : 1)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .accessibilityLabel(control.title)
        .accessibilityValue([position.map { L10n.format("%d of %d cards", $0, chosen.count) }, blocker]
            .compactMap { $0 }.joined(separator: ", "))
        .accessibilityAddTraits(selected ? [.isSelected, .isButton] : .isButton)
    }

}
