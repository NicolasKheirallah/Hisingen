import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → About & Updates: one choice for what Hisingen does about new versions, and how often
/// it looks.
@MainActor
struct SettingsUpdatesCard: View {
    /// The three stored switches only ever make sense in these combinations: a download without a
    /// check can never happen.
    enum Policy: CaseIterable {
        case off, notify, download

        var title: String {
            switch self {
            case .off: L10n.text("Off")
            case .notify: L10n.text("Notify me")
            case .download: L10n.text("Download automatically")
            }
        }

        var detail: String {
            switch self {
            case .off: L10n.text("Hisingen only looks when you press Check Now.")
            case .notify: L10n.text("Check quietly in the background while Hisingen is running")
            case .download: L10n.text("Download verified updates in the background; installation still uses macOS confirmation.")
            }
        }

        @MainActor init(_ preferences: PreferencesStore) {
            guard preferences.features.contains(.updateChecks), preferences.automaticallyChecksForUpdates else {
                self = .off
                return
            }
            self = preferences.automaticallyDownloadsUpdates ? .download : .notify
        }

        @MainActor func apply(to preferences: PreferencesStore) {
            preferences.automaticallyChecksForUpdates = self != .off
            preferences.automaticallyDownloadsUpdates = self == .download
            if self != .off { preferences.features = preferences.features.adding([.updateChecks]) }
        }
    }

    let binder: PreferenceBinder
    var availableVersion: String?

    private var prefs: PreferencesStore { binder.preferences }

    var body: some View {
        let policy = Policy(prefs)
        SettingsCard(L10n.text("Hisingen Updates"),
                     note: L10n.text("Updates are downloaded from Hisingen’s signed update feed and verified before installation."),
                     accessory: {
            Button(L10n.text("Check Now")) {
                // Pressing the button is itself consent to contact the feed.
                if !prefs.features.contains(.updateChecks) {
                    prefs.features = prefs.features.adding([.updateChecks])
                    prefs.automaticallyChecksForUpdates = false
                    prefs.automaticallyDownloadsUpdates = false
                    binder.bump()
                    binder.notify(.updater)
                }
                binder.notify(.checkForUpdates)
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }, content: {
            if let availableVersion {
                SettingsNotice(symbol: "arrow.down.circle", title: L10n.format("Version %@ is available", availableVersion),
                               tint: HisingenTheme.accent, button: L10n.text("View")) { binder.notify(.checkForUpdates) }
                    .padding(.bottom, 6)
            }
            SettingsPickerRow(
                L10n.text("Automatic updates"), detail: policy.detail,
                selection: Binding(get: { Policy(prefs) }, set: { choice in
                    choice.apply(to: prefs)
                    binder.bump()
                    binder.notify(.updater)
                }),
                options: Policy.allCases) { $0.title }
            if policy != .off {
                SettingsPickerRow(L10n.text("Check frequency"), isDependent: true,
                                  selection: binder(\.updateCheckInterval, .updater),
                                  options: UpdateCheckInterval.allCases) { $0.title }
                    .transition(.hisDrop)
            }
            SettingsRow(L10n.text("Last checked")) {
                Text(lastCheck).hisType(.body).foregroundStyle(HisingenTheme.inkMuted)
            }
        })
        .hisAnimation(Motion.layout, value: policy)
    }

    /// Sparkle keeps the time of its last completed check in the app's own defaults.
    private var lastCheck: String {
        (prefs.d.object(forKey: "SULastCheckTime") as? Date)
            .map { Format.dateTimeFormatter.string(from: $0) } ?? L10n.text("Not yet")
    }
}
