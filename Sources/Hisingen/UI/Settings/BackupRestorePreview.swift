import SwiftUI
@testable import HisingenSupport

/// What a backup holds beside what this Mac holds now, shown before anything is replaced.
struct BackupRestorePreview: View {
    let preview: VehicleDatabase.BackupPreview
    let fileName: String
    let onCancel: () -> Void
    let onRestore: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Restore this database backup?")).hisType(.body, weight: .semibold)
            Text(fileName).hisType(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
            Text(preview.needsUpgrade
                 ? L10n.format("Schema %d is older than this version's %d. It is upgraded during the restore.",
                               preview.backupSchemaVersion, preview.currentSchemaVersion)
                 : L10n.format("Schema %d matches this version.", preview.backupSchemaVersion))
                .hisType(.caption)
                .fixedSize(horizontal: false, vertical: true)
            section(L10n.text("In the backup"), preview.backup)
            section(L10n.text("On this Mac now, to be replaced"), preview.current)
            Text(L10n.text("This replaces local vehicle history, including saved locations. Accounts and credentials stay on this Mac."))
                .hisType(.micro).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel, action: onCancel)
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("Restore"), role: .destructive, action: onRestore)
            }
            .buttonStyle(.hisSecondary)
        }
        .padding(16)
        .frame(width: 340)
    }

    private func section(_ title: String, _ summary: VehicleDatabase.BackupPreview.Summary) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(title).hisType(.label, weight: .semibold)
            line(L10n.text("Cars"), "\(summary.carCount)")
            line(L10n.text("Charging sessions"), "\(summary.chargingSessions)")
            line(L10n.text("Readings"), "\(summary.readings)")
            line(L10n.text("Date range"), range(summary))
        }
        .accessibilityElement(children: .combine)
    }

    private func line(_ label: String, _ value: String) -> some View {
        HStack {
            Text(label).foregroundStyle(.secondary)
            Spacer()
            Text(value).monospacedDigit()
        }
        .hisType(.caption)
    }

    private func range(_ summary: VehicleDatabase.BackupPreview.Summary) -> String {
        guard let earliest = summary.earliest, let latest = summary.latest else { return L10n.text("No history") }
        let format = Date.FormatStyle(date: .abbreviated, time: .omitted).locale(L10n.displayLocale)
        return L10n.format("%@ to %@", earliest.formatted(format), latest.formatted(format))
    }
}
