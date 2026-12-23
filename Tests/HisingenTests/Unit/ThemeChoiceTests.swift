import Foundation
import Observation
import Synchronization
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct ThemeChoiceTests {
    @MainActor @Test
    func activePaletteObservesBrandAndVehicleSelections() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PreferencesStore(defaults: defaults)
        store.vin = "YV1TEST0000000001"
        for theme in [AppTheme.aurora, .polestar] {
            let changed = Mutex(false)
            _ = withObservationTracking {
                store.appTheme
            } onChange: {
                changed.withLock { $0 = true }
            }
            if theme == .aurora {
                store.setBrandTheme(theme, for: store.activeBrand)
            } else {
                store.setVehicleTheme(theme, for: store.vin)
            }
            let notified = changed.withLock { $0 }
            #expect(notified)
            #expect(PreferencesStore(defaults: defaults).appTheme == theme)
        }
    }


    @MainActor @Test
    func pickingAThemeReplacesTheShownVehiclesOwnTheme() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PreferencesStore(defaults: defaults)
        store.vin = "YV1TEST0000000001"
        store.setVehicleTheme(.polestar, for: store.vin)
        store.setVehicleTheme(.forest, for: "YV1TEST0000000002")

        store.selectTheme(.aurora, forShownVehicle: store.vin)

        #expect(store.appTheme == .aurora)
        #expect(store.vehicleThemeOverride(for: "YV1TEST0000000002") == .forest)
    }

    private func makeDefaults() throws -> (UserDefaults, String) {
        let suiteName = TestDefaults.suite("HisingenThemeChoiceTests.\(UUID().uuidString)")
        let defaults = try #require(UserDefaults(suiteName: suiteName))
        return (defaults, suiteName)
    }

    @Test
    func testResolveDefaultsByBrand() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        #expect(ThemeChoice.resolve(vin: "", brand: .polestar, defaults: defaults) == .polestar)
        #expect(ThemeChoice.resolve(vin: "", brand: .volvo, defaults: defaults) == .volvo)
    }

    @Test
    func testResolveFallsBackToGlobalAppTheme() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        defaults.set(AppTheme.aurora.rawValue, forKey: "app_theme")
        #expect(ThemeChoice.resolve(vin: "", brand: .polestar, defaults: defaults) == .aurora)
        #expect(ThemeChoice.resolve(vin: "", brand: .volvo, defaults: defaults) == .aurora)
    }

    @Test
    func testResolveBrandThemeOverridesGlobal() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        defaults.set(AppTheme.hisingen.rawValue, forKey: "app_theme")
        defaults.set(AppTheme.charcoalGold.rawValue, forKey: "theme_for_polestar")
        defaults.set(AppTheme.circuitBlue.rawValue, forKey: "theme_for_volvo")

        #expect(ThemeChoice.resolve(vin: "", brand: .polestar, defaults: defaults) == .charcoalGold)
        #expect(ThemeChoice.resolve(vin: "", brand: .volvo, defaults: defaults) == .circuitBlue)
    }

    @Test
    func testResolvePerVehicleVINOverridesBrandAndGlobal() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        let vin = "YS2E1234567890123"
        defaults.set(AppTheme.hisingen.rawValue, forKey: "app_theme")
        defaults.set(AppTheme.charcoalGold.rawValue, forKey: "theme_for_polestar")
        defaults.set([vin: AppTheme.sandDune.rawValue], forKey: "vehicle_themes_v1")

        #expect(ThemeChoice.resolve(vin: vin, brand: .polestar, defaults: defaults) == .sandDune)
        // Another VIN without mapping still uses brand
        #expect(ThemeChoice.resolve(vin: "OTHERVIN", brand: .polestar, defaults: defaults) == .charcoalGold)
    }

    @Test
    func testAssignVehicleScopeWritesVehicleAndAppTheme() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        let vin = "YS2E1234567890123"
        ThemeChoice.assign(.forest, scope: .vehicle(vin), defaults: defaults)

        let values = defaults.dictionary(forKey: "vehicle_themes_v1") as? [String: String]
        #expect(values?[vin] == AppTheme.forest.rawValue)
        #expect(defaults.string(forKey: "app_theme") == AppTheme.forest.rawValue)
        // Brand theme should not have been overwritten
        #expect(defaults.string(forKey: "theme_for_polestar") == nil)
    }

    @Test
    func testAssignBrandScopeWritesBrandAndAppTheme() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        ThemeChoice.assign(.nordicNight, scope: .brand(.polestar), defaults: defaults)

        #expect(defaults.string(forKey: "theme_for_polestar") == AppTheme.nordicNight.rawValue)
        #expect(defaults.string(forKey: "app_theme") == AppTheme.nordicNight.rawValue)
        #expect(defaults.dictionary(forKey: "vehicle_themes_v1") == nil)
    }

    @Test
    @MainActor
    func testRenamedThemeIdentifierKeepsSavedChoices() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        let vin = "YS2E1234567890123"
        defaults.set("swedishGold", forKey: "app_theme")
        defaults.set("swedishGold", forKey: "theme_for_polestar")
        defaults.set("cyanRacing", forKey: "theme_for_volvo")
        defaults.set([vin: "swedishGold", "OTHERVIN": AppTheme.forest.rawValue], forKey: "vehicle_themes_v1")
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )

        preferences.migrateRenamedThemeIdentifiers()

        #expect(defaults.string(forKey: "app_theme") == AppTheme.charcoalGold.rawValue)
        #expect(ThemeChoice.resolve(vin: "", brand: .polestar, defaults: defaults) == .charcoalGold)
        #expect(ThemeChoice.resolve(vin: vin, brand: .polestar, defaults: defaults) == .charcoalGold)
        #expect(ThemeChoice.resolve(vin: "OTHERVIN", brand: .polestar, defaults: defaults) == .forest)
        #expect(ThemeChoice.resolve(vin: "", brand: .volvo, defaults: defaults) == .circuitBlue)

        preferences.migrateRenamedThemeIdentifiers()
        #expect(defaults.string(forKey: "theme_for_polestar") == AppTheme.charcoalGold.rawValue)
    }

    @Test
    @MainActor
    func testLaunchRenameRunsOnceAndAnImportStillRenames() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }
        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        defaults.set("swedishGold", forKey: "app_theme")

        preferences.migrateRenamedThemeIdentifiersOnce()
        #expect(defaults.string(forKey: "app_theme") == AppTheme.charcoalGold.rawValue)

        defaults.set("swedishGold", forKey: "app_theme")
        preferences.migrateRenamedThemeIdentifiersOnce()
        #expect(defaults.string(forKey: "app_theme") == "swedishGold")

        preferences.migrateRenamedThemeIdentifiers()
        #expect(defaults.string(forKey: "app_theme") == AppTheme.charcoalGold.rawValue)
    }

    @Test
    @MainActor
    func testImportingAnOlderArchiveRenamesTheTheme() throws {
        let (defaults, suite) = try makeDefaults()
        defer { defaults.removePersistentDomain(forName: suite) }

        let preferences = PreferencesStore(
            defaults: defaults,
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)")
        )
        let archive = try PropertyListSerialization.data(
            fromPropertyList: ["app_theme": "swedishGold", "theme_for_polestar": "swedishGold", "theme_for_volvo": "cyanRacing"],
            format: .xml,
            options: 0
        )

        try preferences.importSettingsPropertyList(archive)

        #expect(defaults.string(forKey: "app_theme") == AppTheme.charcoalGold.rawValue)
        #expect(defaults.string(forKey: "theme_for_polestar") == AppTheme.charcoalGold.rawValue)
        #expect(defaults.string(forKey: "theme_for_volvo") == AppTheme.circuitBlue.rawValue)
    }
}
