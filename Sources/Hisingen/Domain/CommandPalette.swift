import Foundation

enum CommandPaletteCategory: String, CaseIterable, Sendable {
    case navigation
    case vehicle
    case command
    case window
}

struct CommandPaletteItem: Identifiable, Equatable, Sendable {
    let id: String
    let title: String
    let subtitle: String?
    let symbol: String
    let category: CommandPaletteCategory
    let shortcutHint: String?
    let keywords: [String]

    init(
        id: String,
        title: String,
        subtitle: String? = nil,
        symbol: String,
        category: CommandPaletteCategory,
        shortcutHint: String? = nil,
        keywords: [String] = []
    ) {
        self.id = id
        self.title = title
        self.subtitle = subtitle
        self.symbol = symbol
        self.category = category
        self.shortcutHint = shortcutHint
        self.keywords = keywords
    }
}

/// Deterministic, case-insensitive substring and token-prefix filter for the ⌘K Command Palette.
enum CommandPaletteSearch {
    static func filter(_ items: [CommandPaletteItem], query: String) -> [CommandPaletteItem] {
        let trimmed = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !trimmed.isEmpty else { return items }
        let tokens = trimmed.split(whereSeparator: \.isWhitespace).map(String.init)
        guard !tokens.isEmpty else { return items }

        let scored: [(item: CommandPaletteItem, score: Int, index: Int)] = items.enumerated().compactMap { idx, item in
            let title = item.title.lowercased()
            let subtitle = item.subtitle?.lowercased() ?? ""
            let haystack = ([title, subtitle] + item.keywords.map { $0.lowercased() }).joined(separator: " ")
            guard tokens.allSatisfy({ haystack.contains($0) }) else { return nil }
            var score = 0
            if title == trimmed { score += 100 }
            else if title.hasPrefix(trimmed) { score += 60 }
            else if title.contains(trimmed) { score += 30 }
            for token in tokens where title.hasPrefix(token) { score += 15 }
            return (item, score, idx)
        }

        return scored
            .sorted { lhs, rhs in
                if lhs.score != rhs.score { return lhs.score > rhs.score }
                return lhs.index < rhs.index
            }
            .map(\.item)
    }
}
