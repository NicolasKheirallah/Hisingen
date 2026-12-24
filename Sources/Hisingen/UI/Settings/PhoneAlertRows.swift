import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Sends the alerts chosen above to a phone as well, through ntfy or the reader's Home Assistant.
@MainActor
struct PhoneAlertRows: View {
    private enum Service: Hashable { case ntfy, homeAssistant }

    let binder: PreferenceBinder
    @State private var service = Service.ntfy
    @State private var server = ""
    @State private var topic = ""
    @State private var token = ""
    @State private var action = ""
    @State private var saved: PhoneAlertTarget?
    @State private var message: String?
    @State private var failed = false
    @State private var busy = false

    private var preferences: PreferencesStore { binder.preferences }
    private var sender: PhoneAlertSender {
        PhoneAlertSender(keychain: preferences.keychain,
                         homeAssistantAddress: HomeChargingStore(defaults: preferences.d, keychain: preferences.keychain).address,
                         genericDestinations: preferences.genericPhoneDestinations)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            NotificationToggleRow(
                title: "Phone Alerts",
                detail: "Also send these alerts to your phone. The text passes through the service you choose.",
                isOn: Binding(get: { preferences.phoneAlertsEnabled }, set: { on in
                    preferences.phoneAlertsEnabled = on
                    binder.bump()
                }))
            if preferences.phoneAlertsEnabled {
                VStack(alignment: .leading, spacing: 0) {
                    SettingsPickerRow(L10n.text("Phone service"), isDependent: true, selection: $service,
                                      options: [.ntfy, .homeAssistant]) { $0 == .ntfy ? "ntfy" : "Home Assistant" }
                    if service == .ntfy {
                        field(L10n.text("Server"), prompt: PhoneAlertTarget.defaultServer, text: $server)
                        field(L10n.text("Topic"), detail: L10n.text("Anyone who knows the topic can read its alerts, so pick a name that is hard to guess. Subscribe to it in the ntfy app."),
                              prompt: "hisingen-4f9c2a", text: $topic)
                        SettingsRow(L10n.text("Access token (optional)"), isDependent: true) {
                            HisSecureField("", text: $token, label: L10n.text("Access token (optional)")).frame(width: Self.fieldWidth)
                        }
                    } else {
                        field(L10n.text("Action"), detail: L10n.text("Uses the Home Assistant connection from Home Charging and the companion app on your phone."),
                              prompt: "notify.mobile_app_my_phone", text: $action)
                    }
                    privacyRows
                    HStack(spacing: 8) {
                        Button(L10n.text("Save and Test")) { submit() }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                            .disabled(busy || (service == .ntfy ? topic.isEmpty : action.isEmpty))
                        if saved != nil {
                            Button(L10n.text("Remove")) { remove() }
                                .buttonStyle(.hisSecondary)
                                .controlSize(.small)
                                .disabled(busy)
                        }
                        if busy { ProgressView().controlSize(.small) }
                    }
                    .padding(.leading, SettingsMetrics.dependentInset)
                    .padding(.vertical, SettingsMetrics.rowPadding)
                    if let message {
                        SettingsFeedbackLine(message: message, isError: failed).padding(.leading, SettingsMetrics.dependentInset)
                    }
                }
                .task { await load() }
            }
        }
    }

    private static let fieldWidth: CGFloat = 230

    private var destination: PhoneDestination { service == .ntfy ? .ntfy : .homeAssistant }

    /// The choice for the selected service, and the lock-screen message it will produce.
    @ViewBuilder
    private var privacyRows: some View {
        let forced = preferences.privateNotificationDetails
        let generic = preferences.genericPhoneDestinations.contains(destination)
        let sample = PhoneAlert(title: L10n.text("Vehicle left open"), body: L10n.text("Driver door"))
        let shown = generic ? sample.generic : sample
        SettingsToggleRow(
            L10n.text("Send only a generic message"),
            detail: forced ? L10n.text("On because private notification details is on.") : nil,
            isDependent: true,
            isOn: Binding(get: { generic }, set: { on in
                preferences.setGenericPhoneAlerts(on, for: destination)
                binder.bump()
            }))
            .disabled(forced)
        SettingsRow(L10n.text("Lock screen preview"),
                    detail: generic ? nil : L10n.text("Example. Real alerts carry the car's name and details."),
                    isDependent: true) {
            VStack(alignment: .leading, spacing: 1) {
                Text(shown.title).hisType(.label, weight: .semibold)
                Text(shown.body).hisType(.label)
            }
            .padding(8)
            .frame(width: Self.fieldWidth, alignment: .leading)
            .background(HisingenTheme.palette.studioFill)
            .accessibilityElement(children: .combine)
        }
    }

    private func field(_ title: String, detail: String? = nil, prompt: String, text: Binding<String>) -> some View {
        SettingsRow(title, detail: detail, isDependent: true) {
            HisTextField(prompt, text: text, label: title).frame(width: Self.fieldWidth)
        }
    }

    private func load() async {
        do {
            saved = try await sender.readTarget()
        } catch {
            show(error)
            return
        }
        switch saved {
        case .ntfy(let server, let topic, let token):
            (service, self.server, self.topic, self.token) = (.ntfy, server, topic, token ?? "")
        case .homeAssistant(let name):
            (service, action) = (.homeAssistant, "notify." + name)
        case nil: break
        }
    }

    private func submit() {
        busy = true
        message = nil
        Task {
            defer { busy = false }
            do {
                let target = service == .ntfy ? try PhoneAlertTarget.ntfy(server: server, topic: topic, tokenText: token)
                    : try PhoneAlertTarget.homeAssistant(serviceText: action)
                try sender.save(target)
                saved = target
                try await sender.send(PhoneAlert(title: L10n.text("Test notification"),
                                                 body: L10n.text("This is how Hisingen alerts will look.")))
                failed = false
                message = L10n.text("Saved. A test alert was sent to your phone.")
            } catch {
                show(error)
            }
        }
    }

    private func remove() {
        do {
            try preferences.keychain.deletePhoneAlertTarget()
            (saved, message, topic, token, action) = (nil, nil, "", "", "")
            preferences.phoneAlertsEnabled = false
            binder.bump()
        } catch {
            show(error)
        }
    }

    private func show(_ error: any Error) {
        failed = true
        message = error.localizedDescription
    }
}
