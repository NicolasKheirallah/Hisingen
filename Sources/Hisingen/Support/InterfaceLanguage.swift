import Foundation

enum AppTimeFormat: String, CaseIterable, Sendable {
    case twentyFourHour = "24h"
    case twelveHour = "12h"

    static let storageKey = "time_format"

    static var current: Self {
        UserDefaults.standard.string(forKey: storageKey).flatMap(Self.init(rawValue:)) ?? .twentyFourHour
    }

    var title: String {
        switch self {
        case .twentyFourHour: L10n.text("24-hour")
        case .twelveHour: L10n.text("12-hour (AM/PM)")
        }
    }

    func locale(basedOn locale: Locale) -> Locale {
        var components = Locale.Components(locale: locale)
        components.hourCycle = self == .twentyFourHour ? .zeroToTwentyThree : .oneToTwelve
        return Locale(components: components)
    }
}

enum InterfaceLanguage: String, CaseIterable {
    case system
    case english
    case swedish
    case german
    case norwegian
    case danish
    case dutch
    case french
    case spanish
    case italian
    case finnish
    case portuguese
    case polish
    case chinese
    case korean

    var languageCode: String? {
        switch self {
        case .system: return nil
        case .english: return "en"
        case .swedish: return "sv"
        case .german: return "de"
        case .norwegian: return "nb"
        case .danish: return "da"
        case .dutch: return "nl"
        case .french: return "fr"
        case .spanish: return "es"
        case .italian: return "it"
        case .finnish: return "fi"
        case .portuguese: return "pt"
        case .polish: return "pl"
        case .chinese: return "zh"
        case .korean: return "ko"
        }
    }

    var title: String {
        switch self {
        case .system: return L10n.text("System Default")
        case .english: return L10n.text("English")
        case .swedish: return L10n.text("Swedish")
        case .german: return L10n.text("German")
        case .norwegian: return L10n.text("Norwegian")
        case .danish: return L10n.text("Danish")
        case .dutch: return L10n.text("Dutch")
        case .french: return L10n.text("French")
        case .spanish: return L10n.text("Spanish")
        case .italian: return L10n.text("Italian")
        case .finnish: return L10n.text("Finnish")
        case .portuguese: return L10n.text("Portuguese")
        case .polish: return L10n.text("Polish")
        case .chinese: return L10n.text("Chinese (Simplified)")
        case .korean: return L10n.text("Korean")
        }
    }

    var effectiveLanguageCode: String {
        languageCode ?? Locale.preferredLanguages.first.map { String($0.prefix(2)) } ?? "en"
    }
}
