import Foundation
import Testing
@testable import HisingenDomain
@testable import HisingenSupport

@Suite struct PluralAndNumberFormatTests {
    private func text(_ language: String, _ body: () -> String) -> String {
        L10n.withInterfaceLanguageOverride(language, body: body)
    }

    @Test(arguments: [
        ("en", 1, "1 trip"), ("en", 2, "2 trips"), ("sv", 1, "1 resa"), ("sv", 5, "5 resor"),
        ("de", 1, "1 Fahrt"), ("fr", 1, "1 trajet"), ("fi", 1, "1 matka"), ("ko", 1, "주행 1회")
    ])
    func oneTripIsNotPlural(language: String, count: Int, expected: String) {
        #expect(text(language) { L10n.format("%d trips", count) } == expected)
    }

    @Test func agesAreGrammaticalAtOne() {
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        func age(_ seconds: TimeInterval) -> String {
            text("sv") { Format.relativeAge(since: now.addingTimeInterval(-seconds), now: now) }
        }
        #expect(age(3_700) == "för 1 timme sedan")
        #expect(age(7_300) == "för 2 timmar sedan")
        #expect(age(90_000) == "för 1 dag sedan")
    }

    @Test func polishUsesItsThreeForms() {
        let forms = [1, 2, 5].map { count in text("pl") { L10n.format("%d sessions", count) } }
        #expect(forms == ["1 sesja", "2 sesje", "5 sesji"])
    }

    @Test func countsKeepTheOtherArguments() {
        #expect(text("en") { L10n.format("%@ · %d trips", "Monday", 1) } == "Monday · 1 trip")
        #expect(text("en") { L10n.format("%d trips · %@ total", 3, "41 km") } == "3 trips · 41 km total")
    }

    @Test func percentFollowsTheLanguage() {
        #expect(text("en") { Format.percent(92.4, decimals: 1) } == "92.4%")
        #expect(text("sv") { Format.percent(92.4, decimals: 1) } == "92,4\u{00A0}%")
        #expect(text("de") { L10n.format("Set charge limit to %d%%", 80) }.contains("80\u{00A0}%"))
    }

    @Test func currencySignsStandWhereTheLanguagePutsThem() {
        #expect(text("en") { Format.currency(12.5, symbol: "€") } == "€12.50")
        #expect(text("en") { Format.currency(-12.5, symbol: "£") } == "−£12.50")
        #expect(text("sv") { Format.currency(12.5, symbol: "€") } == "12,50 €")
        #expect(text("en") { Format.currency(12.5, symbol: "kr") } == "12.50 kr")
        #expect(text("en") { Format.currency(12.5, symbol: nil) } == "12.50")
    }
}
