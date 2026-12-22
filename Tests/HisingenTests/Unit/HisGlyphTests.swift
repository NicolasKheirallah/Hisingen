import AppKit
import HisingenGlyphs
import Testing
@testable import Hisingen
@testable import HisingenDomain

/// The icon family, and the promise that every icon name in the sources draws something.
@Suite
struct HisGlyphTests {
    @Test
    func everyGlyphHasItsOwnDrawingOnTheGrid() {
        // A camera angle can put its mark near the edge; nothing may leave the 24-unit grid by more
        // than the overhang `HisGlyphShape` allows for.
        let grid = CGRect(x: 0, y: 0, width: 24, height: 24).insetBy(dx: -0.5, dy: -0.5)
        var seen: [(HisGlyph, CGPath)] = []
        for glyph in HisGlyph.allCases {
            let outline = glyph.outline
            #expect(!outline.isEmpty, "\(glyph) draws nothing")
            #expect(grid.contains(outline.boundingBoxOfPath), "\(glyph) \(outline.boundingBoxOfPath)")
            if let twin = seen.first(where: { $0.1 == outline }) {
                Issue.record("\(glyph) draws the same as \(twin.0)")
            }
            seen.append((glyph, outline))
        }
    }

    @Test
    func aGlyphNameRoundTripsAndAnUnknownOneFallsThrough() {
        for glyph in HisGlyph.allCases { #expect(HisGlyph(symbol: glyph.name) == glyph) }
        #expect(HisGlyph(symbol: "lock.fill") == HisGlyph(symbol: "lock"))
        #expect(HisGlyph(symbol: "chevron.right") == nil)
        #expect(HisGlyph(symbol: "his.nothing") == nil)
    }

    /// Settings lists every card, so two cards on one tab with one icon would be hard to tell apart.
    @Test
    func catalogueAndTabIconsResolve() {
        let names = TabItemCatalog.all.map(\.symbol) + CustomTab.symbolChoices
            + BuiltInTab.allCases.map(\.symbol) + CarRenderAngle.allCases.map(\.symbol)
        for name in names { #expect(Self.draws(name), "\(name)") }
        for name in TabItemCatalog.all.map(\.symbol) where HisGlyph(symbol: name) != nil {
            #expect(!name.hasSuffix(".fill"), "\(name) is a filled spelling of a drawn icon")
        }
    }

    /// An invalid symbol name compiles, logs once and draws an empty space. Seven shipped that way.
    /// This reads every name out of the sources, because the views that use them cannot be listed.
    @Test
    func everySymbolNameInTheSourcesDrawsSomething() throws {
        let root = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("Sources")
        let labelled = try Regex(#"(?:systemName|systemImage|systemImageName|systemSymbolName|hisSymbol|menuSymbol|symbol|icon):\s*(?:[A-Za-z.!=<>&|() ]+\?\s*)?"([a-z0-9.]+|his\.[A-Za-z]+)"(?:\s*:\s*"([a-z0-9.]+|his\.[A-Za-z]+)")?"#)
        let files = try #require(FileManager.default.enumerator(at: root, includingPropertiesForKeys: nil))
        var checked = 0
        for case let file as URL in files where file.pathExtension == "swift" {
            let text = try String(contentsOf: file, encoding: .utf8)
            for match in text.matches(of: labelled) {
                for index in 1..<match.output.count {
                    guard let name = match.output[index].substring.map(String.init), name.count > 2 else { continue }
                    checked += 1
                    #expect(Self.draws(name), "\(file.lastPathComponent): \(name)")
                }
            }
        }
        #expect(checked > 200, "the pattern no longer finds the names")
    }

    private static func draws(_ name: String) -> Bool {
        HisGlyph(symbol: name) != nil || NSImage(systemSymbolName: name, accessibilityDescription: nil) != nil
    }
}
