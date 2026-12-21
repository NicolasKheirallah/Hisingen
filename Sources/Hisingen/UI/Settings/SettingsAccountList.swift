import SwiftUI
@testable import HisingenSupport

/// Accounts for the active brand, plus the demo switch. The list is deliberately small: one
/// row per account, Switch and Remove on the ones not in use, and Add Account that starts the existing sign-in
/// form against a fresh account record.
@MainActor
struct SettingsAccountList: View {
    let onSettingsChanged: (SettingsChange) -> Void
    @Environment(\.preferencesStore) private var preferences
    @State private var errorMessage: String?
    @State private var removalCandidate: StoredAccount?

    private var accounts: [StoredAccount] {
        preferences.accountStore.accounts(for: preferences.activeBrand)
    }

    private var activeID: String? {
        preferences.accountStore.activeAccountID(for: preferences.activeBrand)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(L10n.text("Accounts"))
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.inkMuted)
                Spacer()
                Button(L10n.text("Add Account")) {
                    addAccount()
                }
                .buttonStyle(.borderless)
            }
            ForEach(accounts) { account in
                HStack(spacing: 10) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(account.label)
                            .hisType(.body)
                            .foregroundStyle(HisingenTheme.ink)
                            .lineLimit(1)
                        if account.id == activeID {
                            Text(L10n.text("Active"))
                                .hisType(.caption)
                                .foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                    Spacer(minLength: 8)
                    if account.id != activeID {
                        Button(L10n.text("Switch")) {
                            switchTo(account)
                        }
                        .buttonStyle(.borderless)
                        .accessibilityLabel(L10n.text("Switch") + ", " + account.label)
                        Button(L10n.text("Remove"), role: .destructive) {
                            removalCandidate = account
                        }
                        .buttonStyle(.borderless)
                        .accessibilityLabel(L10n.text("Remove") + ", " + account.label)
                    }
                }
                Divider().opacity(HisingenTheme.dividerOpacity)
            }
            if let errorMessage {
                Text(errorMessage)
                    .hisType(.caption)
                    .foregroundStyle(HisingenTheme.semanticWarning)
            }
            if PreferencesStore.demoModeAvailable {
                Toggle(isOn: Binding(
                    get: { preferences.isDemoMode },
                    set: { preferences.isDemoMode = $0 }
                )) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(L10n.text("Demo mode"))
                            .hisType(.body)
                        Text(L10n.text("Relaunch Hisingen to apply."))
                            .hisType(.caption)
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .toggleStyle(.switch)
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

    private func addAccount() {
        do {
            _ = try preferences.accountStore.addAccount(
                brand: preferences.activeBrand, label: "")
            onSettingsChanged(.accountAdded)
        } catch {
            errorMessage = L10n.text("The account could not be added.")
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
