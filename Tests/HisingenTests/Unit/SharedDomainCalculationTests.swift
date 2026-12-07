import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct SharedDomainCalculationTests {
    @Test func matchesSharedContract() throws {
        let repository = (0..<4).reduce(URL(fileURLWithPath: #filePath)) { url, _ in
            url.deletingLastPathComponent()
        }
        let source = repository.appendingPathComponent("Shared/Fixtures/domain-calculations.json")
        let root = try JSONSerialization.jsonObject(with: Data(contentsOf: source)) as! [String: Any]
        let epoch = (root["epoch"] as! NSNumber).doubleValue
        let cases = root["cases"] as! [[String: Any]]

        for item in cases {
            let group = item["group"] as! String
            let name = item["name"] as! String
            let input = item["input"] as! [String: Any]
            let expected = item["expected"] as! [String: Any]

            switch group {
            case "median":
                expect(Statistics.median(numbers(input["values"])), expected, name)
            case "percentile":
                let p = (input["p"] as! NSNumber).doubleValue
                expect(Statistics.percentile(numbers(input["values"]), p), expected, name)
            case "regression":
                let fit = Statistics.linearRegression(labeledPoints(input["points"]))
                if isNull(expected) {
                    #expect(fit == nil, Comment(rawValue: name))
                } else {
                    #expect(fit?.slope == (expected["slope"] as! NSNumber).doubleValue, Comment(rawValue: name))
                    #expect(fit?.intercept == (expected["intercept"] as! NSNumber).doubleValue, Comment(rawValue: name))
                }
            case "theil-sen":
                expect(Statistics.theilSenSlope(points(input["points"])), expected, name)
            case "pearson":
                expect(Statistics.pearsonCorrelation(points(input["points"])), expected, name)
            case "moving-average":
                let actual = Statistics.movingAverage(numbers(input["values"]),
                                                       windowSize: (input["windowSize"] as! NSNumber).intValue)
                let wanted = numbers(expected["values"])
                #expect(actual == wanted, Comment(rawValue: name))
            case "limit-size":
                let step = LimitStep(rawValue: (input["step"] as! NSNumber).intValue)!
                expectAsDouble(LimitStepping.size(upperBound: (input["upperBound"] as! NSNumber).intValue, step: step),
                               expected, name)
            case "limit-raised":
                let step = LimitStep(rawValue: (input["step"] as! NSNumber).intValue)!
                expectAsDouble(LimitStepping.raised((input["current"] as! NSNumber).intValue,
                                                    within: range(input), step: step), expected, name)
            case "limit-lowered":
                let step = LimitStep(rawValue: (input["step"] as! NSNumber).intValue)!
                expectAsDouble(LimitStepping.lowered((input["current"] as! NSNumber).intValue,
                                                     within: range(input), step: step), expected, name)
            case "limit-restart":
                expectAsDouble(LimitStepping.restartValue(within: range(input)), expected, name)
            case "limit-pressed":
                let step = LimitStep(rawValue: (input["step"] as! NSNumber).intValue)!
                let pressed = LimitStepping.pressed((input["current"] as! NSNumber).intValue,
                                                    within: range(input), step: step)
                expectAsDouble(pressed.value, expected, name)
                #expect(pressed.restarts == (expected["restarts"] as! Bool), Comment(rawValue: name))
            case "limit-entry":
                let text = input["text"] as! String
                expectAsDouble(LimitStepping.entry(text, within: range(input)), expected, name)
            case "countdown":
                let reported = Date(timeIntervalSince1970: epoch)
                let now = reported.addingTimeInterval((input["elapsedSeconds"] as! NSNumber).doubleValue)
                expectAsDouble(ClimateCountdown.minutesRemaining(reported: (input["minutes"] as! NSNumber).intValue,
                                                                 at: reported, now: now), expected, name)
            default:
                Issue.record("Unknown vector group \(group)")
            }
        }

        #expect(cases.count == 29)
    }

    private func numbers(_ value: Any?) -> [Double] {
        (value as! [NSNumber]).map(\.doubleValue)
    }

    private func points(_ value: Any?) -> [(Double, Double)] {
        (value as! [[NSNumber]]).map { ($0[0].doubleValue, $0[1].doubleValue) }
    }

    private func labeledPoints(_ value: Any?) -> [(x: Double, y: Double)] {
        (value as! [[NSNumber]]).map { (x: $0[0].doubleValue, y: $0[1].doubleValue) }
    }

    private func range(_ input: [String: Any]) -> ClosedRange<Int> {
        (input["lower"] as! NSNumber).intValue...(input["upper"] as! NSNumber).intValue
    }

    private func isNull(_ expected: [String: Any]) -> Bool {
        expected["isNull"] as? Bool == true
    }

    private func expect(_ actual: Double?, _ expected: [String: Any], _ name: String) {
        if isNull(expected) {
            #expect(actual == nil, Comment(rawValue: name))
        } else {
            #expect(actual == (expected["value"] as! NSNumber).doubleValue, Comment(rawValue: name))
        }
    }

    private func expectAsDouble(_ actual: Int?, _ expected: [String: Any], _ name: String) {
        expect(actual.map(Double.init), expected, name)
    }
}
