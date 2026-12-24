import Foundation
import Testing

@Suite
struct ExportedTypeDeclarationTests {
    /// macOS logs a fault for a type the code exports and the bundle does not declare.
    @Test
    func everyExportedTypeIsDeclaredInInfoPlist() throws {
        let root = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent()
        let plist = try #require(try PropertyListSerialization.propertyList(
            from: Data(contentsOf: root.appendingPathComponent("Resources/Info.plist")),
            format: nil) as? [String: Any])
        let declarations = try #require(plist["UTExportedTypeDeclarations"] as? [[String: Any]])
        let declared = Set(declarations.compactMap { $0["UTTypeIdentifier"] as? String })

        let sources = root.appendingPathComponent("Sources")
        let files = try #require(FileManager.default.enumerator(at: sources, includingPropertiesForKeys: nil))
        var exported: Set<String> = []
        for case let file as URL in files where file.pathExtension == "swift" {
            let text = try String(contentsOf: file, encoding: .utf8)
            for match in text.matches(of: /UTType\(exportedAs:\s*"([^"]+)"/) {
                exported.insert(String(match.1))
            }
        }

        #expect(!exported.isEmpty)
        #expect(exported.subtracting(declared).isEmpty)
    }
}
