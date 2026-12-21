import AppKit
import Testing
@testable import Hisingen

@MainActor
@Test func imageActionFailuresAreReportedAndFailedPreviewsRemoved() async {
    let image = NSImage(size: NSSize(width: 1, height: 1))
    #expect(InfoTabView.copyFailure(image) { _ in false } != nil)
    #expect(InfoTabView.copyFailure(image) { _ in true } == nil)
    var urls: [URL] = []
    for value: UInt8 in [1, 2] {
        let error = await InfoTabView.previewFailure(Data([value]), displayName: "Example") { url in
            urls.append(url)
            #expect((try? Data(contentsOf: url)) == Data([value]))
            return false
        }
        #expect(error != nil)
    }
    #expect(Set(urls).count == 2)
    #expect(urls.allSatisfy { !FileManager.default.fileExists(atPath: $0.path) })
}
