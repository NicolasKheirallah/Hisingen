import Testing
@testable import Hisingen

@MainActor
struct CarCategoryTests {
    typealias Category = InfoTabView.InfoCategory

    @Test
    func everySectionHasASpecificDestination() {
        for section in InfoTabView.InfoSection.allCases {
            #expect(Category.available(for: [section]).contains { $0 != .all })
        }
    }

    @Test
    func missingSectionsDoNotLeaveEmptyFilters() {
        #expect(Category.available(for: []) == [.all])
        #expect(Category.available(for: [.tyres, .doors]) == [.all, .health, .access])
        #expect(Category.available(for: [.warranty]) == [.all, .ownership])
        #expect(Category.available(for: [.capabilities]) == [.all, .diagnostics])
    }
}
