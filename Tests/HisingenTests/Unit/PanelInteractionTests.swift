import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Presses the panel's controls through the accessibility tree, so a test fails when a control is
/// unreachable by VoiceOver as well as when it does the wrong thing.
@MainActor
private final class Pressed<Content: View> {
    private let window: NSWindow
    private let host: NSHostingView<AnyView>

    init(_ content: Content, preferences: PreferencesStore, size: CGSize = CGSize(width: 400, height: 520)) {
        host = NSHostingView(rootView: AnyView(content
            .environment(\.preferencesStore, preferences)
            .defaultAppStorage(preferences.d)))
        window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = host
        // SwiftUI builds its tree only once an assistive client has announced itself.
        NSApplication.shared.perform(NSSelectorFromString("accessibilitySetValue:forAttribute:"), with: true, with: "AXEnhancedUserInterface")
        settle()
    }

    func close() { window.close() }

    func settle(_ seconds: TimeInterval = 0.1) {
        host.layoutSubtreeIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(seconds))
        host.layoutSubtreeIfNeeded()
    }

    /// SwiftUI's nodes answer the accessibility selectors without adopting `NSAccessibilityProtocol`.
    @MainActor
    struct Element {
        let node: NSObject
        private func read(_ key: String) -> Any? {
            node.responds(to: Selector((key))) ? node.value(forKey: key) : nil
        }
        var role: NSAccessibility.Role? { (read("accessibilityRole") as? String).map { NSAccessibility.Role(rawValue: $0) } }
        var words: [String] { ["accessibilityLabel", "accessibilityTitle", "accessibilityValue"].compactMap { read($0) as? String } }
        var children: [Element] { ((read("accessibilityChildren") as? [Any]) ?? []).compactMap { ($0 as? NSObject).map(Element.init) } }
        var isEnabled: Bool { node.value(forKey: "accessibilityEnabled") as? Bool ?? true }
        func act(_ selector: String) -> Bool {
            let selector = Selector((selector))
            guard node.responds(to: selector) else { return false }
            node.perform(selector)
            return true
        }
    }

    var elements: [Element] {
        func walk(_ element: Element, _ depth: Int) -> [Element] {
            depth > 60 ? [] : [element] + element.children.flatMap { walk($0, depth + 1) }
        }
        return walk(Element(node: host), 0)
    }

    var text: String { elements.flatMap(\.words).joined(separator: "\n") }

    @discardableResult
    func press(_ label: String, _ index: Int = 0) -> Bool {
        let found = elements.filter { $0.role == .button && $0.words.contains(label) }
        guard found.indices.contains(index), found[index].isEnabled else { return false }
        defer { settle() }
        return found[index].act("accessibilityPerformPress")
    }

    func increment(_ label: String) -> Bool {
        defer { settle() }
        return elements.first { $0.words.contains(label) }?.act("accessibilityPerformIncrement") ?? false
    }

    /// Replaces the text of the only field, through its editor as typing does.
    func type(_ text: String) {
        func field(_ view: NSView) -> NSTextField? {
            if let field = view as? NSTextField, field.isEditable { return field }
            return view.subviews.lazy.compactMap(field).first
        }
        guard let field = field(host) else { return }
        window.makeFirstResponder(field)
        field.currentEditor()?.selectAll(nil)
        field.currentEditor()?.insertText(text)
        settle()
    }
}

@Suite(.serialized)
@MainActor
struct PanelInteractionTests {
    private func store(_ label: String = #function) -> PreferencesStore { ScopedPreferences(label: label).store }

    private func remoteStore(_ label: String = #function) -> PreferencesStore {
        let preferences = store(label)
        preferences.activeBrand = .polestar
        preferences.vin = "YSMTEST"
        preferences.features = FeatureSelection(enabled: preferences.features.enabled.union(AppFeature.remoteFeatures))
        return preferences
    }

    private func gate(_ state: VehicleState, _ preferences: PreferencesStore,
                      send: @escaping (RemoteCommand) -> Void) -> ControlsCommandGate {
        ControlsCommandGate(state: state, brand: .polestar, preferences: preferences,
                            remoteCommandInProgress: false, inFlightCommandID: nil, onRemoteCommand: send)
    }

    /// A nested run loop does not run main-actor tasks, and the delayed sends wait in one.
    private func wait(until done: () -> Bool) async throws {
        for _ in 0..<60 where !done() { try await Task.sleep(for: .milliseconds(100)) }
        try await Task.sleep(for: .milliseconds(300))
    }

    // MARK: Command results

    private func result(_ success: Bool, vin: String = "YSMTEST", issuedAt: Date = Date(),
                        followUp: RemoteCommandFollowUp? = nil) -> RemoteCommandFeedback {
        RemoteCommandFeedback(title: "Lock", message: success ? "Sent" : "The car did not answer", success: success,
                              issuedAt: issuedAt, followUp: followUp, commandIdentifier: "lock", targetVIN: vin)
    }

    private struct NoticeHarness: View {
        let state: VehicleState
        let feedback: RemoteCommandFeedback
        let onFollowUp: (RemoteCommand) -> Void
        @State private var dismissed: UUID?
        var body: some View {
            CommandResultNotice(state: state, feedback: feedback, dismissedID: $dismissed,
                                onAuthorizeRemoteCommands: {}, onFollowUp: onFollowUp)
        }
    }

    @Test func aFailedCommandOffersRetryAndThenGoesAway() {
        var sent: [RemoteCommand] = []
        let feedback = result(false, followUp: RemoteCommandFollowUp(kind: .retry, command: .lock, targetVIN: "YSMTEST"))
        let panel = Pressed(NoticeHarness(state: vehicle(), feedback: feedback) { sent.append($0) }, preferences: store())
        defer { panel.close() }
        #expect(panel.text.contains("The car did not answer"))
        #expect(panel.press(L10n.text("Retry")))
        #expect(sent == [.lock])
        panel.settle(0.6)
        #expect(!panel.text.contains("The car did not answer"))
    }

    @Test func aClosedOldOrForeignResultIsNotShown() {
        let now = Date()
        let state = vehicle()
        let failure = result(false, issuedAt: now)
        func shown(_ feedback: RemoteCommandFeedback, dismissed: UUID? = nil, at date: Date = now) -> Bool {
            CommandResultNotice.visible(feedback, for: state, dismissedID: dismissed, now: date) != nil
        }
        #expect(shown(failure))
        #expect(!shown(failure, dismissed: failure.id), "A result closed on one tab must not return on the next")
        #expect(!shown(failure, at: now.addingTimeInterval(46)))
        #expect(!shown(result(false, vin: "ANOTHERCAR", issuedAt: now)))
    }

    @Test func aSuccessIsShownEvenWhenTheTabHoldsItsReceipt() {
        let now = Date()
        var state = vehicle()
        state.commandState.receipts = [CommandReceipt(commandIdentifier: "lock", issuedAt: now)]
        #expect(CommandResultNotice.visible(result(true, issuedAt: now), for: state, dismissedID: nil, now: now) != nil,
                "The receipt can be scrolled out of view")
        #expect(result(false).spoken == "Lock. The car did not answer")
    }

    @Test func aChargerCommandIsSpokenWhenItMovesOn() {
        let now = Date()
        var card = HomeChargingCardModel(tone: .connected, title: "Home", vehicleLine: "", actions: [], accessibilitySummary: "")
        card.notice = .init(level: .error, text: "Rejected", detail: "Offline")
        #expect(card.announcement(for: .rejected(.start, reason: "Offline", at: now)) == "Rejected. Offline")
        #expect(card.announcement(for: .confirmed(.start, at: now, outcome: .charging(powerKw: 7))) == L10n.text("Charging started"))
        #expect(card.announcement(for: .confirmed(.pause, at: now, outcome: .stopped)) == L10n.text("Charging paused"))
        #expect(card.announcement(for: .sending(.start, since: now)) == nil)
        #expect(card.announcement(for: .idle) == nil)
    }

    // MARK: Sliders

    private struct SliderHarness: View {
        let gate: ControlsCommandGate
        @State private var draft = CommandDraft<Int>()
        var body: some View {
            CommandSlider(label: "Limit", position: 80, current: 80, range: 50...100, step: 5, gate: gate,
                          draft: $draft, format: { "\($0) %" }, command: { .setChargeTarget($0) })
        }
    }

    @Test func aSliderMovedFromTheKeyboardSendsItsLastValueOnce() async throws {
        let preferences = remoteStore()
        var sent: [RemoteCommand] = []
        let gate = gate(vehicle(), preferences) { sent.append($0) }
        try #require(gate.availability(.setChargeTarget(90)) == .available)
        let panel = Pressed(SliderHarness(gate: gate), preferences: preferences)
        defer { panel.close() }
        #expect(panel.increment("Limit"))
        #expect(panel.increment("Limit"))
        #expect(sent.isEmpty, "Nothing is sent while the reader is still choosing")
        try await wait { !sent.isEmpty }
        #expect(sent == [.setChargeTarget(90)])
    }

    @Test func aLimitCardSteppedByVoiceOverSendsItsLastValueOnce() async throws {
        let preferences = remoteStore()
        var sent: [RemoteCommand] = []
        let panel = Pressed(LimitStepperCard(
            symbol: "battery.75", name: "Charge Limit", range: 40...100, step: .five, current: 80, queued: nil,
            note: nil, age: nil, vin: "YSMTEST", entry: nil, gate: gate(vehicle(), preferences) { sent.append($0) },
            refreshIsExplained: false, format: { "\($0) %" }, command: { .setChargeTarget($0) }), preferences: preferences)
        defer { panel.close() }
        #expect(panel.increment("Charge Limit"))
        #expect(panel.increment("Charge Limit"))
        #expect(sent.isEmpty)
        try await wait { !sent.isEmpty }
        #expect(sent == [.setChargeTarget(90)])
    }

    // MARK: Typed limits

    @Test func aTypedLimitIsSentOnlyInsideTheRange() {
        var sent: [RemoteCommand] = []
        var closed = 0
        let entry = LimitEntry(title: "Charge Limit", unit: "%", range: 50...100, current: 80, rangeText: "From 50 % to 100 %",
                               command: { .setChargeTarget($0) })
        let panel = Pressed(LimitEntryForm(entry: entry, send: { sent.append($0) }, close: { closed += 1 }), preferences: store())
        defer { panel.close() }
        #expect(panel.press(L10n.text("Save")))
        #expect(sent.isEmpty && closed == 1, "The value the car already has is not sent again")
        panel.type("30")
        #expect(!panel.press(L10n.text("Save")), "30 is below the range")
        panel.type("9x5")
        #expect(panel.press(L10n.text("Save")))
        #expect(sent == [.setChargeTarget(95)])
        #expect(closed == 2)
    }

    // MARK: Climate on Plan

    @Test func onlyPlanLeavesOutStartingClimateAndOnlyWithSettingsToShow() {
        for (model, onPlan, starts) in [("Polestar 2", true, true), ("Polestar 4", true, false), ("Polestar 4", false, true)] {
            let preferences = remoteStore()
            let state = vehicle(brand: .polestar, modelName: model)
            #expect(state.capabilityProfile.hasSelectableSeatHeating == (model == "Polestar 4"))
            let panel = Pressed(ClimateControlCard(state: state, gate: gate(state, preferences) { _ in }, onShowSchedule: nil, isOnPlan: onPlan),
                                preferences: preferences)
            defer { panel.close() }
            #expect(panel.text.contains(L10n.text("Start Climate")) == starts, "\(model), on Plan: \(onPlan)")
        }
    }

    @Test func aReportDuringADragKeepsTheReadersValue() {
        var draft = CommandDraft<Int>()
        draft.edit(90)
        draft.reported()
        #expect(draft.commit(over: 85) == 90)
        draft.reported()
        #expect(draft == CommandDraft(), "Once sent, the car's report is the answer")
    }

    // MARK: Routine editor

    @Test func aRoutineIsReorderedTrimmedAndSaved() {
        var saved: [CommandRoutine] = []
        let routine = CommandRoutine(name: "Leave work", steps: [.lock, .stopClimate, .flashLights])
        let sheet = Pressed(RoutineEditorSheet(initial: routine, choices: [.lock], brand: .polestar, onSave: { saved.append($0) }, onDelete: { _ in }),
                            preferences: store())
        defer { sheet.close() }
        #expect(!sheet.press(L10n.text("Move step up")), "The first step has nowhere to go")
        #expect(sheet.press(L10n.text("Move step up"), 1))
        #expect(sheet.press(L10n.text("Remove step"), 2))
        #expect(sheet.press(L10n.text("Save Routine")))
        #expect(saved.map(\.steps) == [[.stopClimate, .lock]])
        #expect(saved.first?.id == routine.id)
    }

    @Test func aRoutineWithoutANameOrStepsCannotBeSaved() {
        var saved = 0
        let sheet = Pressed(RoutineEditorSheet(initial: nil, choices: [.lock], brand: .polestar, onSave: { _ in saved += 1 }, onDelete: { _ in }),
                            preferences: store())
        defer { sheet.close() }
        #expect(!sheet.press(L10n.text("Save Routine")))
        #expect(saved == 0)
    }

    // MARK: Sign-in

    @Test func signInShowsItsErrorAndFollowsTheChosenBrand() {
        let scoped = ScopedPreferences(label: "SignInPress")
        var webSignIns = 0
        let view = WelcomeSignInView(
            error: "The password was not accepted", onSettingsChanged: { if case .polestarWebSignIn = $0 { webSignIns += 1 } },
            accountConnection: AccountConnectionModel(preferences: scoped.store, keychain: scoped.keychain, builtinCredentials: .init()))
        let panel = Pressed(view, preferences: scoped.store, size: CGSize(width: 400, height: 700))
        defer { panel.close() }
        let webSignIn = L10n.text("Sign In with Polestar ID (Web)")
        #expect(panel.text.contains("The password was not accepted"))
        #expect(panel.press(webSignIn))
        #expect(webSignIns == 1)
        #expect(panel.press("Volvo"))
        panel.settle(0.6)
        #expect(!panel.text.contains(webSignIn), "The Polestar form must not stay under Volvo")
        #expect(panel.press("Polestar"))
        panel.settle(0.6)
        #expect(panel.text.contains(webSignIn))
    }
}
