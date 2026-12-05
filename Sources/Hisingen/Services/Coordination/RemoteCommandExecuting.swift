import Foundation
@testable import HisingenDomain


protocol RemoteCommandExecuting: Sendable {
    var brand: VehicleBrand { get }
    func executeRemoteCommand(_ command: RemoteCommand, vin: String) async throws -> RemoteCommandResult
}

extension RemoteCommandExecuting {
    var commandCatalog: ProviderCommandCatalog { ProviderCommandCatalog(brand: brand) }
}
