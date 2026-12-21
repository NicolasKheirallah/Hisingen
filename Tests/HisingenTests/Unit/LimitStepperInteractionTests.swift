import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Clicks the real card in a window and counts what would have reached the car. Needs a window
/// server, so it runs only with `HISINGEN_FEATURE_RENDERS` set, like the other interaction tests.
@Suite(.serialized)
@MainActor
struct LimitStepperInteractionTests {
    private static let size = NSSize(width: 220, height: 120)
    private static let minus = NSPoint(x: 29, y: 26)
    private static let plus = NSPoint(x: 69, y: 26)

    @MainActor private struct Harness {
        let window: NSWindow
        let scoped: ScopedPreferences
        let sent: () -> [RemoteCommand]

        func click(_ point: NSPoint) async throws {
            for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
                let event = try #require(NSEvent.mouseEvent(
                    with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                    windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1))
                window.sendEvent(event)
            }
            try await Task.sleep(for: .milliseconds(150))
        }
    }

    private func harness(current: Int = 80) throws -> Harness {
        _ = NSApplication.shared
        let scoped = ScopedPreferences(label: "LimitStepper")
        let store = scoped.store
        store.activeBrand = .polestar
        store.vin = "YSMTEST"
        store.features = FeatureSelection(enabled: store.features.enabled.union([.remoteCharging]))
        let now = Date()
        let state = vehicle(vin: "YSMTEST", battery: 60, rangeKm: 250, target: current, odometerKm: 1,
                            fetchedAt: now, reportedAt: now)
        final class Log { var commands: [RemoteCommand] = [] }
        let log = Log()
        let gate = ControlsCommandGate(state: state, brand: .polestar, preferences: store,
                                       remoteCommandInProgress: false, inFlightCommandID: nil,
                                       onRemoteCommand: { log.commands.append($0) })
        try #require(gate.availability(.setChargeTarget(85)).isAvailable)
        let card = LimitStepperCard(
            symbol: "battery.75", name: "Charge Limit", range: 40...100, step: .five, current: current,
            queued: nil, note: nil, age: nil, vin: "YSMTEST", entry: nil, gate: gate,
            refreshIsExplained: false, format: { "\($0)%" }, command: { .setChargeTarget($0) })
            .frame(width: Self.size.width, height: Self.size.height)
            .environment(\.preferencesStore, store)
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: Self.size), styleMask: .borderless,
                              backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = NSHostingView(rootView: card)
        window.setFrameOrigin(NSPoint(x: -30_000, y: -30_000))
        window.makeKeyAndOrderFront(nil)
        window.contentView?.layoutSubtreeIfNeeded()
        return Harness(window: window, scoped: scoped, sent: { log.commands })
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func severalPressesSendOneCommandWithTheFinalValue() async throws {
        let card = try harness()
        defer { card.window.close() }
        try await Task.sleep(for: .milliseconds(300))
        try await card.click(Self.plus)
        try await card.click(Self.plus)
        try await card.click(Self.plus)
        try await card.click(Self.minus)
        #expect(card.sent().isEmpty, "nothing goes out while the reader is still pressing")
        try await Task.sleep(for: .milliseconds(1_600))
        #expect(card.sent() == [.setChargeTarget(90)])
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func steppingBackToTheStartSendsNothing() async throws {
        let card = try harness()
        defer { card.window.close() }
        try await Task.sleep(for: .milliseconds(300))
        try await card.click(Self.plus)
        try await card.click(Self.minus)
        try await Task.sleep(for: .milliseconds(1_600))
        #expect(card.sent().isEmpty)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func theButtonIsOffAtTheMaximum() async throws {
        let card = try harness(current: 100)
        defer { card.window.close() }
        try await Task.sleep(for: .milliseconds(300))
        try await card.click(Self.plus)
        try await Task.sleep(for: .milliseconds(1_600))
        #expect(card.sent().isEmpty)
    }

    @Test(.enabled(if: ProcessInfo.processInfo.environment["HISINGEN_FEATURE_RENDERS"] != nil))
    func switchingCarBeforeTheSendDropsTheChange() async throws {
        let card = try harness()
        defer { card.window.close() }
        try await Task.sleep(for: .milliseconds(300))
        try await card.click(Self.plus)
        card.scoped.store.vin = "ANOTHERCAR"
        card.window.contentView = nil
        try await Task.sleep(for: .milliseconds(1_600))
        #expect(card.sent().isEmpty)
    }
}
