import Foundation
import SwiftUI
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.serialized)
@MainActor
struct CountingFigureTests {
    private func reading(_ value: Double) -> String {
        Odometer.wheels(for: value).filter { $0.presence == 1 }.map { String($0.digit) }.joined()
    }

    @Test func eightyToNinetyShowsEveryNumberAndNoOther() {
        var seen: [String] = []
        for step in 0...1_000 {
            let value = 80 + Double(step) / 100
            let shown = reading(value)
            if seen.last != shown { seen.append(shown) }
        }
        #expect(seen == (80...90).map(String.init))
    }

    @Test func aWheelTurnsOnlyWhileTheOneToItsRightPassesZero() {
        let before = Odometer.wheels(for: 88.5)
        #expect(before[0].turn == 0 && before[1].turn > 0)
        let carrying = Odometer.wheels(for: 89.5)
        #expect(carrying[0].turn == carrying[1].turn && carrying[0].turn > 0)
        // Every number rests before the next one comes.
        #expect(Odometer.wheels(for: 89.1).allSatisfy { $0.turn == 0 })
    }

    @Test func aNewLeadingDigitGrowsInAndALeadingZeroNeverShows() {
        let wheels = Odometer.wheels(for: 99.5)
        #expect(wheels.count == 3)
        #expect(wheels[0].presence > 0 && wheels[0].presence < 1)
        #expect(Odometer.wheels(for: 100).allSatisfy { $0.presence == 1 && $0.turn == 0 })
        #expect(Odometer.wheels(for: 0) == [.init(place: 0, digit: 0, turn: 0, presence: 1)])
        #expect(Odometer.wheels(for: .nan).count == 1)
    }

    @Test func aLongCountStaysShort() {
        #expect(CountPace.duration(from: 80, to: 90) > 1)
        #expect(CountPace.duration(from: 40, to: 412) <= 1.6)
        #expect(CountPace.duration(from: 80, to: 80) == 0)
    }

    @Test func theFigureOpensOnTheValueLastSeenAndForgetsARemovedCar() {
        let original = VehicleMotionPreference.reduceMotionOverride
        defer { VehicleMotionPreference.reduceMotionOverride = original }
        VehicleMotionPreference.reduceMotionOverride = false

        let figure = SeenFigure(vin: "COUNT-VIN", name: "battery")
        let ledger = SeenFigureLedger.shared
        #expect(CountingFigure.opening(90, figure: figure) == 90)
        ledger.record(80, for: figure)
        #expect(CountingFigure.opening(90, figure: figure) == 80)
        #expect(CountingFigure.opening(nil, figure: figure) == nil)

        VehicleMotionPreference.reduceMotionOverride = true
        #expect(CountingFigure.opening(90, figure: figure) == 90)

        ledger.dropCachedVehicles(.vehicle("COUNT-VIN"))
        #expect(ledger.last(figure) == nil)
    }
}

@MainActor
struct VehicleCrossoverTests {
    @Test func bothPicturesFollowTheCurrentDirection() {
        let crossover = VehicleCrossover()
        crossover.direction = .towardRear
        crossover.motion = .resolve(direction: .towardRear, reduceMotion: false)
        #expect(crossover.offset(in: .didDisappear) < 0)
        #expect(crossover.offset(in: .willAppear) > 0)

        crossover.direction = .towardFront
        #expect(crossover.offset(in: .didDisappear) > 0)
        #expect(crossover.offset(in: .willAppear) < 0)
        #expect(crossover.offset(in: .identity) == 0)
    }
}

@MainActor
struct FlickVelocityTests {
    @Test func theSettleInheritsTheHandsSpeedWithinReason() {
        // Heading for the target gives positive velocity, heading away negative.
        #expect(Motion.relativeVelocity(-600, from: 0, to: -200) == 3)
        #expect(Motion.relativeVelocity(300, from: 100, to: 0) == -3)
        #expect(Motion.relativeVelocity(5_000, from: 0, to: 2) == 14)
        #expect(Motion.relativeVelocity(5_000, from: 0, to: 0) == 0)
    }

    @Test func theRowResistsAtItsEnds() {
        let free = InstrumentMath.swipeDisplacement(translation: 200, hasDestination: true)
        let stopped = InstrumentMath.swipeDisplacement(translation: 200, hasDestination: false)
        #expect(stopped > 0 && stopped < free / 2)
    }
}

struct TrackpadSwipeTrackerTests {
    @Test func aSidewaysSwipeReportsTravelAndSpeed() {
        var tracker = TrackpadSwipeTracker()
        #expect(tracker.handle(.began, dx: -2, dy: 0, time: 0, maySwipe: true, mayPull: true) == .ignored)
        #expect(tracker.handle(.changed, dx: -10, dy: 1, time: 0.01) == .swiped(-12))
        #expect(tracker.handle(.changed, dx: -10, dy: 6, time: 0.02) == .swiped(-22))
        guard case .swipeEnded(let translation, let velocity) =
            tracker.handle(.ended, dx: 0, dy: 0, time: 0.03) else {
            Issue.record("a swipe has to be released"); return
        }
        #expect(translation == -22)
        #expect(abs(velocity + 1_000) < 1)
        #expect(tracker.handle(.momentum, dx: -20, dy: 0, time: 0.04) == .absorbed)
    }

    @Test func aScrollThatDriftsSidewaysStaysAScroll() {
        var tracker = TrackpadSwipeTracker()
        _ = tracker.handle(.began, dx: 0, dy: -9, time: 0, maySwipe: true, mayPull: true)
        #expect(tracker.handle(.changed, dx: -80, dy: 0, time: 0.01) == .ignored)
        #expect(tracker.handle(.ended, dx: 0, dy: 0, time: 0.02) == .ignored)
        #expect(tracker.handle(.momentum, dx: 0, dy: -5, time: 0.03) == .ignored)
    }

    @Test func aPullStartsOnlyAtTheTopAndOnlyDownward() {
        var tracker = TrackpadSwipeTracker()
        _ = tracker.handle(.began, dx: 0, dy: 4, time: 0, mayPull: true)
        #expect(tracker.handle(.changed, dx: 1, dy: 20, time: 0.01) == .pulled(24))
        #expect(tracker.handle(.changed, dx: 0, dy: -30, time: 0.02) == .pulled(-6))
        #expect(tracker.handle(.cancelled, dx: 0, dy: 0, time: 0.03) == .pullEnded(translation: 0, velocity: 0))

        _ = tracker.handle(.began, dx: 0, dy: -4, time: 1, mayPull: true)
        #expect(tracker.handle(.changed, dx: 0, dy: -20, time: 1.01) == .ignored)
        _ = tracker.handle(.began, dx: 0, dy: 4, time: 2, maySwipe: true)
        #expect(tracker.handle(.changed, dx: 0, dy: 20, time: 2.01) == .ignored)
    }

    @Test func aPauseBeforeLettingGoLeavesNoSpeed() {
        var tracker = TrackpadSwipeTracker()
        _ = tracker.handle(.began, dx: -20, dy: 0, time: 0, maySwipe: true, mayPull: true)
        _ = tracker.handle(.changed, dx: -20, dy: 0, time: 0.01)
        #expect(tracker.handle(.ended, dx: 0, dy: 0, time: 0.5) == .swipeEnded(translation: -40, velocity: 0))
    }

    @Test func aStripThatScrollsSidewaysKeepsItsScroll() {
        var tracker = TrackpadSwipeTracker()
        _ = tracker.handle(.began, dx: -20, dy: 0, time: 0)
        #expect(tracker.handle(.changed, dx: -20, dy: 0, time: 0.01) == .ignored)
    }
}

struct SteadySpinTests {
    private let start = Date(timeIntervalSinceReferenceDate: 0)

    @Test(arguments: [(RefreshGlyph.secondsPerTurn, 1.0), (2.4, 4.0)])
    func aSpinSlowsFromItsOwnSpeedToRestWhereItLooksTheSame(secondsPerTurn: Double, symmetry: Double) throws {
        for length in [0, 0.2, 0.65, 3.1] {
            var spin = SteadySpin(began: start, secondsPerTurn: secondsPerTurn, symmetry: symmetry)
            let end = start.addingTimeInterval(length)
            spin.end(at: end)
            let rests = try #require(spin.rests)
            let steps = spin.turns(at: rests) * symmetry
            #expect(abs(steps - steps.rounded()) < 1e-6 && steps >= 1)
            #expect(rests.timeIntervalSince(end) < 2)

            // No jump and no change of speed at the moment the work ends.
            let after = spin.turns(at: end.addingTimeInterval(0.001)) - spin.turns(at: end)
            #expect(abs(after - 0.001 / secondsPerTurn) < 1e-4)
        }
    }

    @Test func workThatStartsAgainCarriesOnFromTheSameAngle() {
        var spin = SteadySpin(began: start, secondsPerTurn: 2.4, symmetry: 4)
        spin.end(at: start.addingTimeInterval(1))
        let again = start.addingTimeInterval(1.2)
        let angle = spin.turns(at: again)
        spin.resume(at: again)
        #expect(abs(spin.turns(at: again) - angle) < 1e-9)
        #expect(spin.turns(at: again.addingTimeInterval(1)) > angle + 0.4)
    }
}
