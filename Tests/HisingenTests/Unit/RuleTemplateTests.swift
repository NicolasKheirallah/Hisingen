import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Rule templates")
@MainActor
struct RuleTemplateTests {
    @Test func everyTemplateIsAddedSwitchedOff() {
        let preferences = PreferencesStore(defaults: UserDefaults(suiteName: "template-\(UUID().uuidString)")!)
        RuleTemplate.allCases.forEach { $0.install(in: preferences, targetVIN: nil) }
        let rules = AutomationRule.all(schedules: preferences.scheduledCommands, locations: preferences.locationTriggers,
                                       conditions: preferences.conditionTriggers, routines: [],
                                       effects: preferences.ruleEffects)
        #expect(rules.count == RuleTemplate.allCases.count)
        #expect(rules.allSatisfy { !$0.isEnabled })
    }
}
