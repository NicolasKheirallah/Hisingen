import AppKit
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// The time field on the Automations page, typed into the way a reader does. Clicking a button or a
/// switch leaves the focus in a field, so nothing here may depend on the field losing it.
@Suite(.serialized)
@MainActor
struct ClockTimeFieldTests {
    @MainActor
    private final class Page {
        let scoped = ScopedPreferences(label: "ClockTimeField")
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1_020, height: 900),
                              styleMask: [.titled], backing: .buffered, defer: false)
        var store: PreferencesStore { scoped.store }
        var minute: Int? { store.scheduledCommands.first.map { $0.hour * 60 + $0.minute } }

        func open() async throws {
            let database = VehicleDatabase.inMemory()
            window.isReleasedWhenClosed = false
            window.contentView = NSHostingView(rootView: SettingsView(
                notificationPermission: .denied, state: nil, fleet: FleetSnapshot(), database: database,
                imageCache: CarImageCache(database: database), showsHeaderBar: false,
                onSettingsChanged: { _ in }, onSignOut: { _ in },
                accountConnection: AccountConnectionModel(preferences: store, keychain: scoped.keychain, builtinCredentials: .init()),
                request: SettingsPageRequest(page: .automation))
                .environment(\.preferencesStore, store)
                .environment(\.homeCharging, HomeChargingModel(preferences: store, database: database))
                .defaultAppStorage(scoped.defaults))
            try await settle()
        }

        func settle(_ milliseconds: Int = 200) async throws {
            window.contentView?.layoutSubtreeIfNeeded()
            try await Task.sleep(for: .milliseconds(milliseconds))
        }

        func type(_ text: String, over shown: String) async throws {
            let root = try #require(window.contentView)
            let field = try #require(fields(in: root).first { $0.stringValue == shown })
            #expect(window.makeFirstResponder(field))
            let editor = try #require(field.currentEditor() as? NSTextView)
            editor.selectAll(nil)
            for character in text { editor.insertText(String(character), replacementRange: editor.selectedRange()) }
            try await settle()
        }

        private func fields(in view: NSView) -> [NSTextField] {
            ((view as? NSTextField).map { [$0] } ?? []) + view.subviews.flatMap(fields(in:))
        }
    }

    private func page() async throws -> Page {
        let page = Page()
        // A rule that is off starts out open for editing.
        page.store.scheduledCommands = [ScheduledCommand(hour: 7, minute: 30, command: .lock, isEnabled: false)]
        try await page.open()
        return page
    }

    @Test func aWholeTimeCountsAsItIsTyped() async throws {
        let page = try await page()
        defer { page.window.close() }
        try await page.type("6:45", over: "07:30")
        #expect(page.minute == 6 * 60 + 45)
    }

    @Test func aTimeStillBeingTypedIsKeptWhenThePageCloses() async throws {
        let page = try await page()
        try await page.type("8", over: "07:30")
        page.window.contentView = nil
        try await page.settle()
        #expect(page.minute == 8 * 60)
        page.window.close()
    }

    @Test func aShortTimeCountsAfterAPause() async throws {
        let page = try await page()
        defer { page.window.close() }
        try await page.type("8", over: "07:30")
        try await page.settle(1_000)
        #expect(page.minute == 8 * 60)
    }

    @Test func theArrowKeysStepTheTime() async throws {
        let page = try await page()
        defer { page.window.close() }
        try await page.type("0815", over: "07:30")
        let up = try #require(NSEvent.keyEvent(
            with: .keyDown, location: .zero, modifierFlags: [.numericPad, .function], timestamp: 0,
            windowNumber: page.window.windowNumber, context: nil, characters: "\u{F700}",
            charactersIgnoringModifiers: "\u{F700}", isARepeat: false, keyCode: 126))
        page.window.sendEvent(up)
        try await page.settle()
        #expect(page.minute == 8 * 60 + 30)
    }

    @Test func aRuleDeletedWhileItsTimeIsTypedStaysDeletedAndLeavesTheNextAlone() async throws {
        let page = try await page()
        defer { page.window.close() }
        let next = ScheduledCommand(hour: 21, minute: 0, command: .lock, isEnabled: true)
        page.store.scheduledCommands.append(next)
        try await page.type("8", over: "07:30")
        page.store.scheduledCommands = [next]
        page.window.contentView = nil
        try await page.settle()
        #expect(page.store.scheduledCommands == [next])
    }
}
