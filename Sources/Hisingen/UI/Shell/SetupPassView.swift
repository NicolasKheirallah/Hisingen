import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The one-time panel shown after the first successful sign-in. Offers three feature
/// presets, one of them always chosen, and the Polestar command authorization, then never returns: `PreferencesStore.hasCompletedSetupPass` is set only when this view exits,
/// so updates and relaunches stay on the normal dashboard.
@MainActor
struct SetupPassView: View {
    let brand: VehicleBrand
    var modelName: String? = nil
    let onSettingsChanged: (SettingsChange) -> Void
    let onComplete: (SettingsDestination?) -> Void

    @State private var next: SettingsDestination?

    @State private var showRemoteConfirmation = false
    @State private var chosen: Preset?
    @State private var hasEntered = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.preferencesStore) private var preferences

    var body: some View {
        ScrollView(.vertical, showsIndicators: false) {
            VStack(alignment: .leading, spacing: HisingenTheme.sectionSpacing) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(L10n.text("Set up Hisingen"))
                        .hisType(.title, weight: .bold)
                        .foregroundStyle(HisingenTheme.ink)
                    Text(L10n.format("Connected to %@ Account", brand.displayName))
                        .hisType(.body)
                    if let modelName, !modelName.isEmpty, !preferences.privacyRedactionEnabled {
                        Text(modelName)
                            .hisType(.body, weight: .medium)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    Text(L10n.text("You can change this later in Settings → Data & Controls."))
                        .hisType(.label)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .accessibilityElement(children: .combine)
                .staggeredIn(index: 0, hasEntered: hasEntered, reduceMotion: reduceMotion)

                Card {
                    VStack(alignment: .leading, spacing: 10) {
                        CardHeader(symbol: "checklist", title: L10n.text("What Hisingen may do"), color: HisingenTheme.accent)
                        ForEach(Preset.allCases, id: \.self) { preset in
                            if preset != .recommended { PanelRule() }
                            presetRow(preset)
                        }
                    }
                }
                .staggeredIn(index: 1, hasEntered: hasEntered, reduceMotion: reduceMotion)

                if brand == .polestar {
                    Card {
                        VStack(alignment: .leading, spacing: 8) {
                            CardHeader(symbol: "key.horizontal", title: L10n.text("Remote commands"), color: HisingenTheme.accent)
                            Text(L10n.text("Polestar remote controls run through a separate one-time browser authorization."))
                                .hisType(.caption)
                                .foregroundStyle(.secondary)
                                .hisCaptionLeading()
                                .fixedSize(horizontal: false, vertical: true)
                            Button {
                                onSettingsChanged(.polestarCommandAuthorization)
                            } label: {
                                HStack(spacing: 4) {
                                    Image(systemName: "arrow.up.forward.app")
                                    Text(L10n.text("Authorize Remote Commands"))
                                }
                                .frame(maxWidth: .infinity, minHeight: 26)
                            }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                        }
                    }
                    .staggeredIn(index: 2, hasEntered: hasEntered, reduceMotion: reduceMotion)
                }

                Picker(L10n.text("Open"), selection: $next) {
                    Text(L10n.text("Dashboard")).tag(SettingsDestination?.none)
                    ForEach([SettingsDestination.garage, .general, .menuBar, .notifications, .homeCharging]) { destination in
                        Text(destination.title).tag(Optional(destination))
                    }
                }
                .pickerStyle(.menu)
                .hisType(.body)

                Button {
                    onComplete(next)
                } label: {
                    Text(L10n.text("Done"))
                        .frame(maxWidth: .infinity, minHeight: 28)
                }
                .buttonStyle(.hisProminent)
                .controlSize(.regular)
                .keyboardShortcut(.defaultAction)
                .staggeredIn(index: 3, hasEntered: hasEntered, reduceMotion: reduceMotion)
            }
            .padding(HisingenTheme.sectionSpacing)
        }
        .onAppear { hasEntered = true }
        .confirmationDialog(
            L10n.text("Enable every remote-control feature?"),
            isPresented: $showRemoteConfirmation,
            titleVisibility: .visible
        ) {
            Button(L10n.text("Enable Remote Controls")) {
                apply(.remote)
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("Remote features can change charging, climate, locks, windows, and vehicle software. Each command still requires an explicit action."))
        }
    }

    private enum Preset: CaseIterable {
        case recommended, everything, remote

        var title: String {
            switch self {
            case .recommended: return L10n.text("Recommended")
            case .everything: return L10n.text("Everything it can read")
            case .remote: return L10n.text("Recommended, plus remote controls")
            }
        }

        var detail: String {
            switch self {
            case .recommended: return L10n.text("Battery, range, doors, climate and location. Hisingen only reads; it cannot change the car.")
            case .everything: return L10n.text("Adds every other reading your car offers. Still only reads.")
            case .remote: return L10n.text("Adds lock, climate, charging and window commands. They are sent when you press them or when a routine you set up runs.")
            }
        }

        var features: FeatureSelection {
            switch self {
            case .recommended: return .default
            case .everything: return FeatureSelection(enabled: Set(AppFeature.safeBulkEnableCases))
            case .remote: return FeatureSelection.default.adding(AppFeature.remoteFeatures)
            }
        }
    }

    private func presetRow(_ preset: Preset) -> some View {
        let selected = (chosen ?? Preset.allCases.first { $0.features == preferences.features }) == preset
        return Button {
            if preset == .remote { showRemoteConfirmation = true } else { apply(preset) }
        } label: {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Image(systemName: selected ? "largecircle.fill.circle" : "circle")
                    .hisSymbolSize(14)
                    .foregroundStyle(selected ? HisingenTheme.ink : HisingenTheme.inkMuted)
                VStack(alignment: .leading, spacing: 2) {
                    Text(preset.title)
                        .hisType(.body, weight: .medium)
                        .foregroundStyle(HisingenTheme.ink)
                    Text(preset.detail)
                        .hisType(.label)
                        .hisCaptionLeading()
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
                .multilineTextAlignment(.leading)
                .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
            }
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(selected ? [.isButton, .isSelected] : .isButton)
    }

    private func apply(_ preset: Preset) {
        preferences.features = preset.features
        onSettingsChanged(.features)
        withAnimation(reduceMotion ? nil : Motion.stateChange) { chosen = preset }
    }
}

/// First-run cascade: each section rises in 50 ms after the previous one.
/// The stagger runs once per panel open; Reduce Motion keeps a quick fade
/// and no movement.
private extension View {
    @ViewBuilder
    func staggeredIn(index: Int, hasEntered: Bool, reduceMotion: Bool) -> some View {
        opacity(hasEntered ? 1 : 0)
            .offset(y: reduceMotion ? 0 : (hasEntered ? 0 : 10))
            .animation(reduceMotion ? Motion.resolveCrossfade(Motion.entrance)
                                    : Motion.entrance.delay(Double(index) * 0.05),
                       value: hasEntered)
    }
}
