import SwiftUI
@testable import HisingenSupport

/// Accounts for the active brand, plus the demo switch: one row per account, with Switch and Remove
/// on the ones not in use.
@MainActor
struct SettingsAccountList: View {
    let onSettingsChanged: (SettingsChange) -> Void
    @Environment(\.preferencesStore) private var preferences
    @State private var errorMessage: String?
    @State private var removalCandidate: StoredAccount?
    @State private var demoModeChanged = false

    private var accounts: [StoredAccount] {
        preferences.accountStore.accounts(for: preferences.activeBrand)
    }

    private var activeID: String? {
        preferences.accountStore.activeAccountID(for: preferences.activeBrand)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(accounts) { account in
                SettingsRow(account.label, detail: account.id == activeID ? L10n.text("Active") : nil) {
                    if account.id != activeID {
                        HStack(spacing: 8) {
                            Button(L10n.text("Switch")) { switchTo(account) }
                                .buttonStyle(.hisSecondary)
                                .accessibilityLabel(L10n.text("Switch") + ", " + account.label)
                            Button(L10n.text("Remove"), role: .destructive) { removalCandidate = account }
                                .buttonStyle(.hisSecondary(HisingenTheme.semanticCritical))
                                .accessibilityLabel(L10n.text("Remove") + ", " + account.label)
                        }
                        .controlSize(.small)
                    }
                }
            }
            if let errorMessage { InlineValidationLabel(message: errorMessage).padding(.vertical, 6) }
            if PreferencesStore.demoModeAvailable {
                SettingsToggleRow(
                    L10n.text("Demo mode"),
                    detail: demoModeChanged ? L10n.text("Relaunch Hisingen to apply.") : nil,
                    isOn: Binding(get: { preferences.isDemoMode }, set: {
                        preferences.isDemoMode = $0
                        demoModeChanged.toggle()
                    })
                ) {
                    if demoModeChanged {
                        Button(L10n.text("Relaunch"), action: AppRelauncher.relaunch)
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                    }
                }
            }
        }
        .confirmationDialog(
            L10n.format("Remove %@ from Hisingen?", removalCandidate?.label ?? ""),
            isPresented: Binding(get: { removalCandidate != nil }, set: { if !$0 { removalCandidate = nil } }),
            titleVisibility: .visible, presenting: removalCandidate
        ) { account in
            Button(L10n.text("Remove"), role: .destructive) { remove(account) }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: { _ in
            Text(L10n.text("The saved sign-in is deleted from this Mac. Vehicle history stays."))
        }
    }

    private func switchTo(_ account: StoredAccount) {
        do {
            try preferences.accountStore.switchTo(accountID: account.id)
            onSettingsChanged(.accountSwitched)
        } catch {
            errorMessage = L10n.text("The account could not be switched.")
        }
    }

    private func remove(_ account: StoredAccount) {
        let store = preferences.accountStore
        // Signing out is the way to remove the account in use: it also ends the running session.
        guard account.id != activeID else { return }
        let grants = store.exportedGrants(of: account.id)
        do {
            try store.removeAccount(id: account.id)
            StoredGrantRevoker.revoke(grants)
            errorMessage = nil
        } catch {
            errorMessage = L10n.text("Couldn't remove credentials from the Keychain. Please try again.")
        }
    }
}
