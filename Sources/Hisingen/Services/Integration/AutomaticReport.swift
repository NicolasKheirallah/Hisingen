import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Writes each finished month's report as a PDF into a folder the reader chose. Off until then.
enum AutomaticReport {
    static let folderChanged = Notification.Name("HisingenAutomaticReportFolderChanged")

    private static let folderKey = "automatic_report_folder"
    private static let failureKey = "automatic_report_failed"
    /// The last month written per vehicle, by digest.
    private static let savedKey = "automatic_report_saved"

    static func folder(in defaults: UserDefaults) -> URL? {
        defaults.string(forKey: folderKey).map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    static func setFolder(_ folder: URL?, in defaults: UserDefaults) {
        if let folder { defaults.set(folder.path, forKey: folderKey) } else { defaults.removeObject(forKey: folderKey) }
        defaults.removeObject(forKey: failureKey)
        defaults.removeObject(forKey: savedKey)
    }

    static func lastFailed(in defaults: UserDefaults) -> Bool { defaults.bool(forKey: failureKey) }

    private static func vehicleKey(_ vin: String) -> String { VehicleOpaqueIdentifier.value(for: vin, byteCount: 16) }

    static func isSaved(_ period: String, vin: String, in defaults: UserDefaults) -> Bool {
        (defaults.dictionary(forKey: savedKey)?[vehicleKey(vin)] as? String) == period
    }

    /// False when the file could not be written. A missing folder is most often a disk that is not
    /// plugged in, so it is not created. A month with nothing in it counts as done.
    static func save(_ report: PeriodReportInput, vin: String, in defaults: UserDefaults) -> Bool {
        guard let folder = folder(in: defaults) else { return true }
        if !report.isEmpty {
            let document = LogDocument.periodReport(report)
            var name = document.fileName
            // Two cars share the folder, so each file says whose it is.
            let vehicle = report.vehicleName.filter { $0.isLetter || $0.isNumber || $0 == " " || $0 == "-" }.trimmingCharacters(in: .whitespaces)
            if !report.redacted, !vehicle.isEmpty { name += " \(vehicle)" } else { name += " \(vehicleKey(vin).prefix(6))" }
            do {
                var isDirectory: ObjCBool = false
                guard FileManager.default.fileExists(atPath: folder.path, isDirectory: &isDirectory), isDirectory.boolValue else {
                    throw CocoaError(.fileNoSuchFile)
                }
                try ExportFileWriter.write(document.pdfData(), to: folder.appendingPathComponent(name + ".pdf"))
            } catch {
                defaults.set(true, forKey: failureKey)
                return false
            }
        }
        var saved = defaults.dictionary(forKey: savedKey) ?? [:]
        saved[vehicleKey(vin)] = report.period.key
        defaults.set(saved, forKey: savedKey)
        defaults.removeObject(forKey: failureKey)
        return true
    }

    /// Forgets which months were written. The files stay where the reader put them.
    static func forget(vin: String?, in defaults: UserDefaults) {
        guard let vin else { return defaults.removeObject(forKey: savedKey) }
        var saved = defaults.dictionary(forKey: savedKey) ?? [:]
        saved[vehicleKey(vin)] = nil
        defaults.set(saved, forKey: savedKey)
    }
}
