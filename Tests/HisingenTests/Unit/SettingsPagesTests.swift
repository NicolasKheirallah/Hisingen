import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsPagesTests {
    // MARK: Overview

    @Test func nothingWrongMeansNothingListed() {
        #expect(SettingsAttention.list(.init()).isEmpty)
        // A refused permission only matters for something that is on.
        #expect(SettingsAttention.list(.init(notificationsDenied: true, calendarDenied: true)).isEmpty)
    }

    @Test func everyFaultNamesThePageThatFixesIt() {
        let items = SettingsAttention.list(.init(
            needsSignIn: true, brand: "Polestar", refreshError: "timeout", wantsNotifications: true, notificationsDenied: true,
            wantsCalendar: true, calendarDenied: true, charger: .unauthorized, meter: .meterMissing,
            supplierProblem: "Token rejected", newVersion: "2.0"))
        #expect(items.map(\.destination) == [
            .account, .homeCharging, .houseMeter, .electricitySupplier, .notifications, .automation, .updates
        ])
        #expect(Set(items.map(\.id)).count == items.count)
        #expect(SettingsAttention.counts(items)[.notifications] == 1)
    }

    @Test func aFailedRefreshIsListedWhenSignedIn() {
        let items = SettingsAttention.list(.init(refreshError: "timeout"))
        #expect(items.map(\.kind) == [.refresh])
        #expect(items.first?.detail == "timeout")
    }

    // MARK: Links

    @Test func linksOpenPagesAndSections() {
        #expect(SettingsDestination(linkName: "quiethours") == nil)
        #expect(SettingsDestination(linkName: "homecharging") == .homeCharging)
        #expect(SettingsDestination(linkName: "Notifications") == .notifications)
        #expect(SettingsDestination(linkName: "menubarpanel")?.section == .menuBarPanel)
        for page in SettingsDestination.allCases { #expect(SettingsDestination(linkName: page.rawValue) == page) }
        for option in SettingsPageOption.allCases { #expect(option.destination?.section.rawValue == option.rawValue) }
        #expect(SettingsPageOption.allCases.count == SettingsSection.allCases.count)
    }

    // MARK: Focus

    @Test func aFocusAppliesItsLayoutByName() {
        let store = ScopedPreferences(label: "FocusLayout").store
        store.compactNowSummary = true
        #expect(store.saveLayout(named: "Work"))
        store.compactNowSummary = false
        let applied = FocusFilterMapping.resolve(vehicle: nil, policy: .all, layout: " work ", preferences: store)
        FocusFilterMapping.apply(applied, to: store)
        #expect(store.compactNowSummary)
        #expect(FocusFilterMapping.resolve(vehicle: nil, policy: .all, layout: " ", preferences: store).layout == nil)
    }

    @Test func aLayoutKeepsMinutesAndMenuBarItems() throws {
        let store = ScopedPreferences(label: "LayoutProfile").store
        store.quietHoursStartMinuteOfDay = 22 * 60 + 30
        store.menuBarLayout = MenuBarLayout(idle: [.range], charging: [.power], showsLock: true)
        store.saveLayout(named: "Mine", includeProfile: true)
        store.quietHoursStartMinuteOfDay = 60
        store.menuBarLayout = MenuBarLayout()
        store.applyLayout(try #require(store.savedLayout(named: "mine")))
        #expect(store.quietHoursStartMinuteOfDay == 22 * 60 + 30)
        #expect(store.menuBarLayout == MenuBarLayout(idle: [.range], charging: [.power], showsLock: true))
    }

    // MARK: Menu bar

    @Test func theMenuBarShowsTheReadersOwnOrder() {
        let car = vehicle(battery: 72, rangeKm: 310, target: 90)
        let layout = MenuBarLayout(idle: [.range, .battery, .chargeLimit], charging: [], showsLock: true)
        let title = Format.barTitle(for: car, style: .custom, unit: .kilometers, layout: layout)
        #expect(title.hasSuffix("→90%"))
        #expect(title.hasPrefix("310"))
        #expect(Format.barShowsLock(style: .custom, layout: layout))
        #expect(!Format.barShowsLock(style: .battery, layout: layout))
        #expect(Format.barTitle(for: car, style: .custom, unit: .kilometers, layout: MenuBarLayout(idle: [])) == "")
    }

    // MARK: Shortcuts

    @Test func keysThatClashAreRefusedWithTheReason() {
        let set = GlobalHotkeySet.default
        #expect(SettingsHotkeysSection.objection(to: set.previousVehicle, for: \.togglePanel, in: set) != nil)
        #expect(SettingsHotkeysSection.objection(to: set.togglePanel, for: \.togglePanel, in: set) == nil)
        #expect(SettingsHotkeysSection.objection(
            to: GlobalHotkeyBinding(key: "3", modifiers: [.control, .option]), for: \.togglePanel, in: set) != nil)
        #expect(SettingsHotkeysSection.objection(
            to: GlobalHotkeyBinding(key: "p", modifiers: [.shift]), for: \.togglePanel, in: set) != nil)
        #expect(set.conflict(with: GlobalHotkeyBinding(key: "[", modifiers: [.control, .option, .shift]), excluding: \.togglePanel)
                == \.previousVehicle)
    }

    // MARK: Vehicles

    @Test func theOpenCarFallsBackToTheActiveOne() {
        #expect(SettingsFleetCard.resolved("B", vins: ["A", "B"], active: "A") == "B")
        #expect(SettingsFleetCard.resolved("gone", vins: ["A", "B"], active: "B") == "B")
        #expect(SettingsFleetCard.resolved(nil, vins: ["A"], active: "gone") == "A")
        #expect(SettingsFleetCard.resolved(nil, vins: [], active: "A") == nil)
    }

    @Test func anEmptyReferenceIsAnAnswerAndNonsenseIsNot() {
        #expect(SettingsVehicleReferencesCard.parse("", in: 10...200) == .init(number: nil))
        #expect(SettingsVehicleReferencesCard.parse("78", in: 10...200) == .init(number: 78))
        #expect(SettingsVehicleReferencesCard.parse("780", in: 10...200) == nil)
        #expect(SettingsVehicleReferencesCard.parse("abc", in: 10...200) == nil)
    }

    // MARK: Electricity

    @Test func onlyVattenfallHasTwoTariffsToCompare() {
        #expect(SettingsGridTariffCard.comparesTariffs(.vattenfallTime))
        #expect(!SettingsGridTariffCard.comparesTariffs(.ellevioSweden))
        #expect(SettingsGridTariffCard.perKwh(26.5, region: .sweden).contains("öre"))
        for region in GridTariffRegion.allCases where region != .sweden {
            #expect(!SettingsGridTariffCard.perKwh(26.5, region: region).contains("öre"))
        }
    }

    // MARK: Home Assistant on the network

    @Test func onlyPlainWebAddressesAreOffered() {
        let found = HomeAssistantFinder.server(service: "Home", record: ["internal_url": "http://192.0.2.4:8123", "location_name": "Cabin"])
        #expect(found == .init(name: "Cabin", address: "http://192.0.2.4:8123"))
        #expect(HomeAssistantFinder.server(service: "Home", record: ["internal_url": "", "base_url": "https://ha.example"])?.name == "Home")
        for address in ["file:///etc/passwd", "http://user@host", "javascript:alert(1)", ""] {
            #expect(HomeAssistantFinder.server(service: "Home", record: ["internal_url": address]) == nil)
        }
    }

    // MARK: Files

    @Test func aSharedThemeGetsItsOwnIdentityAndRubbishIsRefused() throws {
        let theme = CustomThemeDefinition.blank(named: "Fjord")
        guard case .theme(let read) = try SharedSettingsFile.read(SharedSettingsFile.data(for: theme)) else {
            Issue.record("not a theme")
            return
        }
        #expect(read.name == "Fjord")
        #expect(read.id != theme.id)
        #expect(throws: SharedSettingsFile.Failure.self) { try SharedSettingsFile.read(Data("{}".utf8)) }
        var broken = theme
        broken.accentHex = "purple"
        #expect(throws: SharedSettingsFile.Failure.self) { try SharedSettingsFile.read(SharedSettingsFile.data(for: broken)) }
    }

    @Test func aSharedLayoutNeverReplacesOneWithItsName() throws {
        let store = ScopedPreferences(label: "SharedLayout").store
        store.saveLayout(named: "Work")
        let layout = try #require(store.savedLayout(named: "Work"))
        #expect(!store.addSharedLayout(layout))
        store.deleteLayout(layout.id)
        #expect(store.addSharedLayout(layout))
    }

    // MARK: Layout

    @Test func rowsStackOnlyWhenTheColumnIsNarrowForTheText() {
        #expect(!SettingsMetrics.stacksRows(contentWidth: 700, textScale: 1))
        #expect(SettingsMetrics.stacksRows(contentWidth: 300, textScale: 1))
        #expect(SettingsMetrics.showsSidebar(width: 1_020, textScale: 1))
        #expect(!SettingsMetrics.showsSidebar(width: 480, textScale: 1))
    }
}
