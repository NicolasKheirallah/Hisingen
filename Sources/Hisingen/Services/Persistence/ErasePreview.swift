import Foundation
@testable import HisingenSupport

/// What an erase reaches and what it leaves behind, read before the reader confirms it.
struct ErasePreview: Equatable {
    var vins: [String]
    var chargingSessions = 0
    var readings = 0
    /// Copies of the whole database made before an upgrade or a restore.
    var recoveryCopies = 0
    var backupFolder: URL?
    var backupCopies = 0

    /// Reads only. `knownVINs` names the cars that have no stored history yet.
    init(scope: VehicleScope, knownVINs: [String], database: VehicleDatabase, defaults: UserDefaults) {
        let stored = database.storedHistory(scope)
        var seen = Set<String>()
        vins = (knownVINs + stored.vins).map(\.normalizedVIN)
            .filter { !$0.isEmpty && scope.covers($0) && seen.insert($0).inserted }
        chargingSessions = stored.chargingSessions
        readings = stored.readings
        recoveryCopies = (try? database.recoveryCopies().count) ?? 0
        backupFolder = AutomaticBackup.folder(in: defaults)
        backupCopies = backupFolder.map { AutomaticBackup.copies(in: $0).count } ?? 0
    }

    /// `wholeFleet` erases the recovery copies too; a single car's erase leaves them.
    func text(carNames: [String], wholeFleet: Bool) -> String {
        var lines = [
            L10n.format("Affected cars: %@", carNames.isEmpty ? L10n.text("None stored") : carNames.joined(separator: ", ")),
            L10n.format("Stored history: %d charging sessions, %d readings", chargingSessions, readings),
            L10n.text("Cached views of these cars are cleared too, including the widget and car images.")
        ]
        if recoveryCopies > 0 {
            lines.append(wholeFleet
                ? L10n.format("Recovery copies beside the database that are removed: %d", recoveryCopies)
                : L10n.format("Recovery copies beside the database that are kept and still hold this car: %d",
                              recoveryCopies))
        }
        if let backupFolder {
            lines.append(L10n.format("Kept: %d weekly backup copies in %@", backupCopies,
                                     (backupFolder.path as NSString).abbreviatingWithTildeInPath))
        }
        lines.append(L10n.text("Outside Hisingen's control and kept: files you exported or saved, and Time Machine or disk snapshots."))
        return lines.joined(separator: "\n")
    }
}
