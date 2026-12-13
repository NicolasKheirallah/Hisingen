import Testing
@testable import Hisingen

@MainActor
struct LogFilterTests {
    @Test
    func notesStayWithTheirSessionsAndFailedWritesAreReported() {
        let scoped = ScopedPreferences(label: "NoteDraft")
        let database = VehicleDatabase.inMemory()
        let history = HistoryWorkspace(database: database, preferences: scoped.store)
        #expect(history.setSessionNote(" First ", sessionID: "one", vin: "TEST"))
        #expect(history.setSessionNote("Second", sessionID: "two", vin: "TEST"))
        #expect(database.history.sessionNotes(for: "TEST") == ["one": "First", "two": "Second"])
        let unavailable = VehicleDatabase(database: .unavailable(path: ":test-unavailable:"))
        let offline = HistoryWorkspace(database: unavailable, preferences: scoped.store)
        #expect(!offline.setSessionNote("Draft", sessionID: "one", vin: "TEST"))
        #expect(!offline.setSessionNote("", sessionID: "two", vin: "TEST"))
    }

    @Test
    func allTermsMustMatchWithinOneCategory() {
        let filter = LogFilter(category: .charging, text: "cafe  12")
        #expect(filter.matches(category: .charging, content: "12 kWh Café"))
        #expect(!filter.matches(category: .charging, content: "Café"))
        #expect(!filter.matches(category: .commands, content: "12 kWh Café"))
        #expect(LogFilter().matches(category: .trips, content: ""))
    }

    @Test
    func savedSearchesAreExplicitDeduplicatedAndScoped() {
        let scoped = ScopedPreferences(label: "LogFilter")
        let store = scoped.store
        let filter = LogFilter(category: .trips, text: "  Business ")
        store.setLogFilter(filter, saved: true, for: " vehicle ")
        store.setLogFilter(filter.normalized, saved: true, for: "VEHICLE")
        #expect(store.logFilters(for: "vehicle") == [filter.normalized])
        #expect(store.logFilters(for: "OTHER").isEmpty)
        store.privacyRedactionEnabled = true
        #expect(store.logFilters(for: "vehicle").isEmpty)
        store.setLogFilter(LogFilter(category: .commands), saved: true, for: "vehicle")
        store.privacyRedactionEnabled = false
        #expect(store.logFilters(for: "vehicle") == [filter.normalized])
        store.setLogFilter(filter, saved: false, for: "VEHICLE")
        #expect(store.logFilters(for: "vehicle").isEmpty)
    }
}
