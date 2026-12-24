import Foundation
import Observation
@testable import HisingenDomain
@testable import HisingenSupport

/// What the reader changed in Settings since Hisingen started, so any of it can be taken back.
///
/// It compares stored values instead of asking each control to describe itself: a control that
/// writes three keys, a preset that flips twenty switches and an import are each one change.
@MainActor
@Observable
final class SettingsChangeHistory {
    struct Change: Identifiable {
        let id = UUID()
        var date: Date
        let page: SettingsDestination
        /// A Focus made this change, and takes it back when it ends.
        var isFromFocus = false
        fileprivate var before: [SettingsCatalog.Part: NSObject?]
        fileprivate var after: [SettingsCatalog.Part: NSObject?]
        /// What a running Focus had replaced before this change. An import takes settings over from it.
        fileprivate var focus: [String: Any]?

        /// Worked out when shown, so it follows a change of language.
        @MainActor var names: [String] {
            SettingsCatalog.names(of: after.keys)
        }
        @MainActor var title: String { SettingsCatalog.summary(of: names) }
    }

    private static let limit = 30
    /// Typing in a field writes on every key. Changes to the same settings this close together are
    /// one change.
    private static let coalescing: TimeInterval = 20

    private(set) var changes: [Change] = []
    /// Bumped when values were replaced from outside a control, so open pages rebuild from them.
    private(set) var replacements = 0

    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private var known: [String: NSObject]

    init(defaults: UserDefaults) {
        self.defaults = defaults
        _ = CustomThemeStore.all(defaults: defaults)
        known = SettingsCatalog.snapshot(defaults)
    }

    /// Takes the current values as the starting point without calling it a change. Used before
    /// Settings opens, because a menu, a Focus or a shortcut may have changed something meanwhile.
    func synchronize() {
        // Themes the database brings back must not look like a change.
        _ = CustomThemeStore.all(defaults: defaults)
        known = SettingsCatalog.snapshot(defaults)
    }

    func record(on page: SettingsDestination, isFromFocus: Bool = false, now: Date = Date()) {
        let current = SettingsCatalog.snapshot(defaults)
        var before: [SettingsCatalog.Part: NSObject?] = [:], after: [SettingsCatalog.Part: NSObject?] = [:]
        for key in Set(current.keys).union(known.keys) where current[key] != known[key] {
            for (part, values) in SettingsCatalog.differences(in: key, from: known[key], to: current[key]) {
                before.updateValue(values.old, forKey: part)
                after.updateValue(values.new, forKey: part)
            }
        }
        known = current
        guard !after.isEmpty else { return }
        if var last = changes.first, Set(last.after.keys) == Set(after.keys), last.page == page, last.isFromFocus == isFromFocus,
           now.timeIntervalSince(last.date) < Self.coalescing {
            last.after = after
            last.date = now
            // Back where it started: nothing is left to undo.
            if last.after.allSatisfy({ SettingsCatalog.same(last.before[$0.key] ?? nil, $0.value) }) {
                changes.removeFirst()
            } else {
                changes[0] = last
            }
            return
        }
        let change = Change(date: now, page: page, isFromFocus: isFromFocus, before: before, after: after)
        changes.insert(change, at: 0)
        changes = Array(changes.prefix(Self.limit))
    }

    /// A change can be taken back while every value it set is still the one in use. Otherwise a
    /// newer choice for the same setting would be lost.
    func canUndo(_ change: Change) -> Bool {
        change.after.allSatisfy { SettingsCatalog.same(SettingsCatalog.value(of: $0.key, in: defaults), $0.value) }
    }

    /// Returns whether anything was restored. The caller tells the rest of the app.
    @discardableResult
    func undo(_ id: Change.ID, preferences: PreferencesStore) -> Bool {
        guard let change = changes.first(where: { $0.id == id }), canUndo(change) else { return false }
        for (part, value) in change.before { SettingsCatalog.set(value, for: part, in: defaults) }
        // The themes' lasting copy is in the database, which would otherwise bring back what this undid.
        if change.before.keys.contains(where: { $0.key == CustomThemeStore.key }) {
            CustomThemeStore.adoptPreferences(defaults: defaults)
        }
        changes.removeAll { $0.id == id }
        if let focus = change.focus, let began = focus["began"] as? Date,
           defaults.dictionary(forKey: PreferencesStore.focusKey)?["began"] as? Date == began {
            defaults.set(focus, forKey: PreferencesStore.focusKey)
        }
        preferences.settingsWereReplaced()
        synchronize()
        replacements &+= 1
        return true
    }

    /// Runs a replacement of many settings and keeps it as one change.
    func replace(on page: SettingsDestination, isFromFocus: Bool = false, _ work: () throws -> Void) rethrows {
        synchronize()
        let focus = defaults.dictionary(forKey: PreferencesStore.focusKey), newest = changes.first?.id
        try work()
        record(on: page, isFromFocus: isFromFocus)
        if let first = changes.first, first.id != newest { changes[0].focus = focus }
        replacements &+= 1
    }

    /// The Focus took its own change back, so there is nothing left to undo. A change the reader made
    /// meanwhile replaced the Focus's value, and undoing it now has to lead to their own instead.
    func focusEnded(_ record: [String: Any]) {
        changes.removeAll(where: \.isFromFocus)
        let own = record["before"] as? [String: NSObject] ?? [:], chosen = record["after"] as? [String: NSObject] ?? [:]
        let began = record["began"] as? Date ?? .distantFuture
        for key in Set(own.keys).union(chosen.keys) {
            for (part, values) in SettingsCatalog.differences(in: key, from: own[key], to: chosen[key]) {
                for index in changes.indices where changes[index].date >= began {
                    guard let before = changes[index].before[part], SettingsCatalog.same(before, values.new) else { continue }
                    changes[index].before.updateValue(values.old, forKey: part)
                }
            }
        }
        synchronize()
        replacements &+= 1
    }

    func clear() { changes = [] }
}
