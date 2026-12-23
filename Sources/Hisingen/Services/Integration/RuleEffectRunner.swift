import AppKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Carries out a rule's effect. It holds no way to reach the car.
@MainActor
final class RuleEffectRunner {
    /// A rule's effect runs at most once in this time, so a reading that flaps, or a Shortcut that
    /// changes the car and starts the same rule again, does not loop.
    static let cooldown: TimeInterval = 5 * 60

    typealias Post = @MainActor (URL, Data) async -> String?

    private let preferences: PreferencesStore
    private let notify: @MainActor (String, String) -> Void
    private let open: @MainActor (URL) -> Bool
    private let post: Post
    private let now: @MainActor () -> Date
    private var lastRun: [UUID: Date] = [:]

    init(preferences: PreferencesStore,
         notify: @escaping @MainActor (String, String) -> Void,
         open: @escaping @MainActor (URL) -> Bool = { NSWorkspace.shared.open($0) },
         post: @escaping Post = RuleEffectRunner.send,
         now: @escaping @MainActor () -> Date = { Date() }) {
        self.preferences = preferences
        self.notify = notify
        self.open = open
        self.post = post
        self.now = now
    }

    func run(_ effect: RuleEffect, ruleID: UUID, kind: String) async {
        let moment = now()
        if let last = lastRun[ruleID], moment.timeIntervalSince(last) < Self.cooldown { return }
        lastRun[ruleID] = moment
        var failure: String?
        switch effect {
        case .notify:
            notify(L10n.text("Automation"), L10n.format("A rule started: %@", kind))
        case .shortcut(let name):
            if let url = RuleEffect.shortcutURL(name), open(url) {} else {
                failure = L10n.text("The Shortcut could not be opened.")
            }
        case .webhook(let text):
            if let url = RuleEffect.webhookURL(text) {
                failure = await post(url, RuleEffect.webhookBody(ruleID: ruleID, kind: kind, at: moment))
            } else {
                failure = L10n.text("The webhook address is not valid.")
            }
        }
        preferences.setRuleEffectFailure(failure, for: ruleID)
    }

    /// The reason the delivery failed, or `nil`. It is not retried.
    static func send(_ url: URL, _ body: Data) async -> String? {
        var request = URLRequest(url: url, timeoutInterval: 15)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = body
        do {
            let (_, response) = try await URLSession(configuration: .ephemeral).data(for: request)
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            return (200..<300).contains(status) ? nil : L10n.format("The server answered %d.", status)
        } catch {
            return error.localizedDescription
        }
    }
}
