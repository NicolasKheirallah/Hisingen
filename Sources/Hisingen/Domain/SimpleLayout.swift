import Foundation

extension TabComposition {
    /// The fixed layout of Simple mode. It is drawn instead of the reader's arrangement and never
    /// stored over it. Warnings stay on Now, Car and Log.
    static let simple: TabComposition = {
        var layout = TabComposition()
        layout.tabContents = [
            TabRef.vehicle.storageKey: [.vehicleSwitcher, .vehicleHero, .vehicleReceipts, .vehicleAttention,
                                        .vehicleExceptions, .vehicleCharging],
            TabRef.controls.storageKey: [.controlsBanners, .controlsCharging, .vehicleReceipts,
                                         .controlsChargingPlanner, .controlsClimate],
            TabRef.history.storageKey: [.historyPeriodPicker, .historyOverview, .historyChargingSessions,
                                        .historyWarnings],
            TabRef.info.storageKey: [.infoNavBar, .infoOverview, .infoDoors, .infoTyres, .infoFluids,
                                     .infoService, .infoSoftware]
        ]
        return layout
    }()
}
