import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Names a trip's start or end, and renames, resizes or removes the places already named.
@MainActor
struct PlacesSheet: View {
    struct Request: Identifiable {
        /// A position to name, or nil to manage the existing places.
        var latitude: Double?
        var longitude: Double?

        var id: String { "\(latitude ?? 0),\(longitude ?? 0)" }
    }

    let request: Request
    let history: HistoryWorkspace
    let onChange: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var places: [NamedPlace] = []
    @State private var names: [String: String] = [:]
    @State private var newName = ""
    @State private var removing: NamedPlace?
    @State private var failed = false

    private static let radii: [Double] = [50, 150, 300, 1_000]

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Named Places")).hisType(.heading, weight: .semibold)
            if let latitude = request.latitude, let longitude = request.longitude,
               NamedPlace.at(latitude: latitude, longitude: longitude, in: places) == nil {
                HStack(alignment: .bottom) {
                    HistoryDashboardView.LabeledField(title: L10n.text("Name for this place"), text: $newName)
                    Button(L10n.text("Add")) {
                        save(NamedPlace(id: UUID().uuidString, name: newName, latitude: latitude, longitude: longitude))
                    }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(newName.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
            if places.isEmpty {
                note(L10n.text("No places yet. Name the start or end of a trip to add one."))
            } else {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 8) {
                        ForEach(places) { row($0) }
                    }
                }
                .frame(height: min(240, CGFloat(places.count) * 34))
            }
            if failed {
                Text(L10n.text("The entry could not be saved."))
                    .hisType(.micro, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
            }
            note(L10n.text("Trips that start or end inside a place show its name. A removed place also turns off the rules that watch it."))
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
            }
        }
        .padding(16)
        .frame(width: 400)
        .onAppear(perform: load)
        .confirmationDialog(
            L10n.text("Remove this place?"),
            isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }),
            presenting: removing
        ) { place in
            Button(L10n.text("Remove"), role: .destructive) {
                finish(history.deletePlace(place))
            }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: { place in
            Text(place.name)
        }
    }

    private func row(_ place: NamedPlace) -> some View {
        HStack(spacing: 8) {
            TextField(L10n.text("Name"), text: Binding(
                get: { names[place.id] ?? place.name },
                set: { names[place.id] = $0 }))
                .textFieldStyle(.roundedBorder)
                .onSubmit { rename(place) }
            Picker(L10n.text("Radius"), selection: Binding(
                get: { place.radiusMeters },
                set: { var changed = place; changed.radiusMeters = $0; save(changed) })) {
                ForEach(Self.radii, id: \.self) { Text(L10n.format("%d m", Int($0))).tag($0) }
            }
            .labelsHidden()
            .fixedSize()
            if let name = names[place.id], name != place.name {
                Button(L10n.text("Save")) { rename(place) }
            }
            Button(L10n.text("Remove…")) { removing = place }
        }
        .controlSize(.small)
    }

    private func rename(_ place: NamedPlace) {
        var changed = place
        changed.name = names[place.id] ?? place.name
        save(changed)
    }

    private func save(_ place: NamedPlace) {
        finish(history.savePlace(place))
    }

    private func finish(_ succeeded: Bool) {
        failed = !succeeded
        guard succeeded else { return }
        newName = ""
        load()
        onChange()
    }

    private func load() {
        places = history.namedPlaces()
        names = [:]
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
