import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// A theme or a saved layout as a file someone can send to someone else.
///
/// Everything read back is treated as unknown input: the size is capped, colours have to parse,
/// and the item gets a new identity so it can never replace one that is already here.
@MainActor
enum SharedSettingsFile {
    enum Failure: LocalizedError {
        case unreadable, duplicateName
        var errorDescription: String? {
            switch self {
            case .unreadable: L10n.text("This is not a theme or layout file from Hisingen.")
            case .duplicateName: L10n.text("A saved layout with that name already exists.")
            }
        }
    }

    enum Content {
        case theme(CustomThemeDefinition)
        case layout(SavedLayout)
    }

    private struct File: Codable {
        var hisingen = 1
        var theme: CustomThemeDefinition?
        var layout: SavedLayout?
    }

    private static let sizeLimit = 500_000

    private static func encode(_ file: File) throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(file)
    }

    static func data(for theme: CustomThemeDefinition) throws -> Data { try encode(File(theme: theme)) }

    static func data(for layout: SavedLayout) throws -> Data { try encode(File(layout: layout)) }

    static func read(_ data: Data) throws -> Content {
        guard data.count <= sizeLimit, let file = try? JSONDecoder().decode(File.self, from: data) else {
            throw Failure.unreadable
        }
        if var theme = file.theme {
            let colors = [theme.accentHex, theme.lightBackgroundHex, theme.darkBackgroundHex]
            guard colors.allSatisfy({ ThemeRGB(hex: $0) != nil }) else { throw Failure.unreadable }
            theme.id = UUID().uuidString
            theme.name = String(theme.name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(40))
            if theme.name.isEmpty { theme.name = L10n.text("My Theme") }
            return .theme(theme)
        }
        if let layout = file.layout { return .layout(layout) }
        throw Failure.unreadable
    }

    static func filename(_ name: String) -> String {
        let safe = name.map { $0.isLetter || $0.isNumber ? $0 : "-" }
        return "hisingen-\(String(safe).lowercased()).json"
    }
}
