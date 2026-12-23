import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Capability change log")
struct CapabilityChangeLogTests {
    private func state(_ answers: [VehicleCapability: VehicleCapabilitySupport], staleList: Bool? = nil,
                       cached: Bool = false) -> VehicleState {
        var state = vehicle(brand: .volvo)
        var probes = VehicleProbedCapabilities(results: answers)
        probes.commandListIsStale = staleList
        state.probedCapabilities = probes
        state.freshness.isCached = cached
        return state
    }

    private func log(_ previous: CapabilityChangeLog?, _ state: VehicleState, account: String? = "a",
                     _ minute: Double = 0) -> CapabilityChangeLog? {
        .updating(previous, with: state, account: account, at: Date(timeIntervalSince1970: 1_790_000_000 + minute * 60))
    }

    @Test func anExplicitLossIsRecordedAndReachesItsRoutines() throws {
        let first = try #require(log(nil, state([.locks: .supported, .engineStart: .unavailable])))
        #expect(first.changes.isEmpty, "the first answer is a starting point, not a change")
        let second = try #require(log(first, state([.locks: .unavailable, .engineStart: .unavailable]), 5))
        #expect(second.lost.map(\.capability) == [.locks])
        #expect(CommandRoutine(name: "Leave", steps: [.stopClimate, .lock]).uses(.locks))
        #expect(!CommandRoutine(name: "Warm", steps: [.stopClimate]).uses(.locks))
        let third = try #require(log(second, state([.locks: .supported]), 10))
        #expect(third.lost.isEmpty)
        #expect(third.changes.map(\.isAvailable) == [true, false])
    }

    @Test func anIncompleteRefreshRemovesNothing() throws {
        let first = try #require(log(nil, state([.locks: .supported])))
        #expect(log(first, state([:]), 5) == first)
        #expect(log(first, state([.locks: .unavailable], staleList: true), 5)?.changes.isEmpty == true)
        #expect(log(first, state([.locks: .unavailable], cached: true), 5) == first)
        #expect(log(first, state([.locks: .backendDependent]), 5)?.changes.isEmpty == true)
    }

    @Test func anotherAccountStartsItsOwnLog() throws {
        let first = try #require(log(nil, state([.locks: .supported])))
        let other = try #require(log(first, state([.locks: .unavailable]), account: "b", 5))
        #expect(other.changes.isEmpty)
        #expect(other.answers == [.locks: false])
    }
}
