import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// One line per mapped job, with what is wrong with it.
@MainActor
struct HomeChargerMappingFindings: View {
    let findings: [HomeChargerMappingFinding]

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            ForEach(findings) { finding in
                VStack(alignment: .leading, spacing: 1) {
                    Text(finding.role.title).hisType(.body, weight: .medium).foregroundStyle(HisingenTheme.ink)
                    if let entity = finding.entityID {
                        Text(entity).hisType(.micro).foregroundStyle(HisingenTheme.inkMuted)
                    }
                    Text(finding.explanation)
                        .hisType(.label)
                        .foregroundStyle(finding.problem == nil ? HisingenTheme.inkMuted : HisingenTheme.semanticWarning)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .accessibilityElement(children: .combine)
            }
        }
    }
}

/// Checks the paired charger's entities and repairs them one at a time.
@MainActor
struct HomeChargerMappingSection: View {
    @ObservedObject var model: HomeChargingModel
    let pairing: HomeChargingPairing

    @State private var report: HomeChargerMappingReport?
    @State private var map = HomeChargerEntityMap()
    @State private var problem: String?
    @State private var isChecking = false

    private var missing: [String] { model.missingEntities.filter(pairing.entities.allEntityIDs.contains) }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if !missing.isEmpty {
                Text(L10n.format("Home Assistant no longer has %@. Check the entity mapping.", missing.joined(separator: ", ")))
                    .hisType(.label).foregroundStyle(HisingenTheme.ink)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(9)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .hisNotice(HisingenTheme.semanticWarning)
            }
            Button { Task { await check() } } label: {
                Text(isChecking ? L10n.text("Checking…") : L10n.text("Check entity mapping")).frame(minHeight: 24)
            }
            .buttonStyle(.hisSecondary)
            .disabled(isChecking)
            .accessibilityHint(L10n.text("Reads Home Assistant. No switch or limit is changed."))
            if let problem {
                Text(problem).hisType(.label).foregroundStyle(HisingenTheme.semanticCritical)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if let report { results(report) }
        }
        .onChange(of: pairing.identity) { _, _ in report = nil; problem = nil }
    }

    private func results(_ report: HomeChargerMappingReport) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(report.access.explanations(needsNumber: pairing.entities.currentLimitNumber != nil), id: \.self) { line in
                Text(line).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HomeChargerMappingFindings(findings: report.findings)
            DisclosureGroup(L10n.text("Change entities")) {
                VStack(spacing: 6) {
                    ForEach(HomeChargerEntityRole.allCases, id: \.self) { picker($0, report) }
                }
                .padding(.top, 6)
            }
            .hisType(.body, weight: .medium)
            ForEach(report.findings.filter { $0.suggestion != nil && map[keyPath: $0.role.keyPath] == $0.entityID }) { finding in
                if let suggestion = finding.suggestion {
                    Button { map[keyPath: finding.role.keyPath] = suggestion } label: {
                        Text(L10n.format("Use %@ for %@", suggestion, finding.role.title)).frame(minHeight: 24)
                    }
                    .buttonStyle(.hisSecondary)
                }
            }
            if map != pairing.entities {
                Button {
                    model.applyMapping(map, states: report.states, to: pairing)
                    self.report = nil
                } label: { Text(L10n.text("Save mapping")).frame(minHeight: 24) }
                    .buttonStyle(.hisProminent)
                    .disabled(!map.isUsable)
            }
        }
    }

    private func picker(_ role: HomeChargerEntityRole, _ report: HomeChargerMappingReport) -> some View {
        let current = map[keyPath: role.keyPath] ?? ""
        let choices = report.states.filter { $0.domain == role.domain }.map(\.entityID).sorted()
        return HStack {
            Text(role.title).hisType(.body).foregroundStyle(HisingenTheme.inkMuted)
            Spacer()
            Picker("", selection: Binding(get: { current },
                                          set: { map[keyPath: role.keyPath] = $0.isEmpty ? nil : $0 })) {
                Text(role.isRequired ? L10n.text("Choose") : L10n.text("None")).tag("")
                // A missing id stays selectable, so opening the list does not clear it.
                if !current.isEmpty && !choices.contains(current) { Text(current).tag(current) }
                ForEach(choices, id: \.self) { Text($0).tag($0) }
            }
            .labelsHidden()
            .frame(maxWidth: 240)
            .accessibilityLabel(role.title)
        }
    }

    private func check() async {
        isChecking = true
        problem = nil
        defer { isChecking = false }
        do {
            let found = try await model.inspectMapping()
            map = model.pairing?.entities ?? pairing.entities
            report = found
        } catch {
            report = nil
            problem = error.localizedDescription
        }
    }
}
