import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsIntegrationTests {
    @Test
    func everySettingsDestinationHasSearchMetadata() {
        #expect(SettingsSection.allCases.count == 13)
        for section in SettingsSection.allCases {
            #expect(!section.title.isEmpty)
            #expect(SettingsDestination.allCases.contains { $0.section == section })
        }
        #expect(SettingsSection.updates.matches("release"))
        #expect(SettingsSection.privacyData.matches("retention"))
        #expect(SettingsSection.electricity.matches("spot price"))
        #expect(!SettingsSection.features.matches("elspot"))
    }

    @Test
    func capabilityFiltersPartitionEverySupportState() {
        let supports: [VehicleCapabilitySupport] = [.supported, .vehicleManaged, .unavailable, .backendDependent]
        for support in supports {
            #expect(CapabilityFilter.all.matches(support))
            #expect(CapabilityFilter.allCases.filter { $0 != .all && $0.matches(support) }.count == 1)
        }
    }

    @Test
    func remoteControlsRemainOutsideSafeBulkActions() {
        #expect(Set(AppFeature.safeBulkEnableCases).isDisjoint(with: AppFeature.remoteFeatures))
        #expect(AppFeature.userSelectableCases.contains(.realTimeUpdates))
    }
}
