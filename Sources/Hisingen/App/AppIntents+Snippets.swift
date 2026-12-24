import AppIntents
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What Siri shows beside its spoken answer. Every figure on the card is also in the sentence,
/// and neither carries a VIN, plate or place. Privacy Mode also leaves the car's name out.
struct CarAnswer: Equatable, Sendable {
    struct Figure: Equatable, Sendable {
        let label: String
        let value: String
    }

    let name: String
    let figures: [Figure]
    /// How old the reading is. A spoken answer must not sound current when it is not.
    let age: String

    var spoken: String {
        let figures = figures.map { "\($0.label): \($0.value)" }.joined(separator: ", ")
        return "\(L10n.format("%@: %@.", name, figures)) \(L10n.format("Data %@.", age))"
    }

    @MainActor
    static func name(for state: VehicleState, preferences: PreferencesStore) -> String {
        guard !preferences.privacyRedactionEnabled else { return L10n.text("Vehicle") }
        let nickname = preferences.vehicleNickname(for: state.identity.vin)
        return nickname.isEmpty ? (state.identity.modelName ?? L10n.text("Vehicle")) : nickname
    }

    @MainActor
    static func make(state: VehicleState, preferences: PreferencesStore, figures: [Figure],
                     now: Date = Date()) -> CarAnswer {
        CarAnswer(name: name(for: state, preferences: preferences), figures: figures,
                  age: Format.relativeAge(since: state.dataTimestamp, now: now))
    }

    @MainActor
    static func energyFigures(state: VehicleState, unit: DistanceUnit) -> [Figure] {
        var figures: [Figure] = []
        if let battery = state.energy.batteryPercentage {
            figures.append(Figure(label: L10n.text("Battery"), value: Format.percent(battery)))
        } else if let fuel = state.fuelSystem.levelPercent {
            figures.append(Figure(label: L10n.text("Fuel"), value: Format.percent(fuel)))
        }
        if let range = state.primaryRangeKm {
            figures.append(Figure(label: L10n.text("Range"), value: Format.distance(km: range, unit: unit)))
        }
        if state.isCharging {
            let power = state.energy.powerWatts.flatMap { $0 > 0 ? Format.kilowatts(watts: $0) : nil }
            figures.append(Figure(label: L10n.text("Charging"), value: power ?? L10n.text("currently charging")))
        }
        return figures
    }
}

struct CarAnswerView: View {
    let answer: CarAnswer

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(answer.name).font(.headline)
            ForEach(answer.figures, id: \.label) { figure in
                HStack {
                    Text(figure.label).foregroundStyle(.secondary)
                    Spacer()
                    Text(figure.value).monospacedDigit()
                }
                .accessibilityElement(children: .combine)
            }
            Text(L10n.format("Data %@.", answer.age)).font(.caption).foregroundStyle(.secondary)
        }
        .padding()
    }
}

/// The view for an answer that may not exist, so every path of an intent returns one type.
struct OptionalCarAnswerView: View {
    let answer: CarAnswer?

    var body: some View {
        if let answer { CarAnswerView(answer: answer) }
    }
}
