import Foundation
@testable import HisingenSupport

extension VehicleDatabase {
    private static let clearLoggedTripPositions = """
        UPDATE logged_trips SET start_latitude = NULL, start_longitude = NULL,
                                end_latitude = NULL, end_longitude = NULL
        """
    private static let clearTripPlaces = "UPDATE trip_details SET start_place = '', end_place = ''"

    func clearStoredLocationsOrThrow(for vin: String) throws {
        try db.discardUndo()
        try db.withTransaction {
            try db.query(sql: "UPDATE telemetry_logs SET latitude = NULL, longitude = NULL WHERE vin = ?;") { stmt in
                try stmt.bindText(vin, at: 1)
                try stmt.executeUpdate()
            } process: { _ in }
            try db.query(sql: "UPDATE charging_sessions SET location_name = NULL WHERE vin = ?;") { stmt in
                try stmt.bindText(vin, at: 1)
                try stmt.executeUpdate()
            } process: { _ in }
            for sql in [Self.clearLoggedTripPositions, Self.clearTripPlaces] {
                try db.query(sql: sql + " WHERE vin = ?;") { stmt in
                    try stmt.bindText(vin.normalizedVIN, at: 1)
                    try stmt.executeUpdate()
                } process: { _ in }
            }
        }
        try vacuumOrThrow()
    }

    /// The fleet-wide counterpart of `clearStoredLocationsOrThrow(for:)`, named so that
    /// clearing every vehicle's coordinates is always a deliberate call.
    func clearAllStoredLocationsOrThrow() throws {
        try db.discardUndo()
        try db.withTransaction {
            try db.execute(sql: "UPDATE telemetry_logs SET latitude = NULL, longitude = NULL;")
            try db.execute(sql: "UPDATE charging_sessions SET location_name = NULL;")
            try db.execute(sql: Self.clearLoggedTripPositions + ";")
            try db.execute(sql: Self.clearTripPlaces + ";")
            try db.execute(sql: "DELETE FROM named_places;")
        }
        try vacuumOrThrow()
    }

    // MARK: - Wipe / Purge

    func wipeVehicleOrThrow(for vin: String) throws {
        try db.discardUndo()
        // One transaction: a crash mid-wipe previously left partially cleared history, which
        // matters most for the sign-out path where the user expects the data to be *gone*.
        let statements = [
            "DELETE FROM vehicle_snapshots WHERE vin = ?;",
            "DELETE FROM charging_baselines WHERE vin = ?;",
            "DELETE FROM command_receipts WHERE vin = ?;",
            "DELETE FROM provider_backoff WHERE vin = ?;",
            "DELETE FROM vehicle_activity WHERE vin = ?;",
            "DELETE FROM charging_sessions WHERE vin = ?;",
            "DELETE FROM charging_plan_records WHERE vin = ?;",
            "DELETE FROM charging_receipts WHERE vin = ?;",
            "DELETE FROM session_attachments WHERE vin = ?;",
            "DELETE FROM battery_health_history WHERE vin = ?;",
            "DELETE FROM telemetry_logs WHERE vin = ?;",
            "DELETE FROM trip_tags WHERE vin = ?;",
            "DELETE FROM logged_trips WHERE vin = ?;",
            "DELETE FROM trip_details WHERE vin = ?;",
            "DELETE FROM trip_corrections WHERE vin = ?;",
            "DELETE FROM trip_log_exceptions WHERE vin = ?;",
            "DELETE FROM trip_import_batches WHERE vin = ?;",
            "DELETE FROM charging_samples WHERE vin = ?;",
            "DELETE FROM remote_commands_log WHERE vin = ?;",
            "DELETE FROM connectivity_history WHERE vin = ?;",
            "DELETE FROM cabin_climate_history WHERE vin = ?;",
            "DELETE FROM air_quality_history WHERE vin = ?;",
            "DELETE FROM tyre_pressure_history WHERE vin = ?;",
            "DELETE FROM vehicle_warning_events WHERE vin = ?;",
            "DELETE FROM fuel_entries WHERE vin = ?;",
            "DELETE FROM maintenance_entries WHERE vin = ?;",
            "DELETE FROM vehicle_due_dates WHERE vin = ?;",
            "DELETE FROM trip_extras WHERE vin = ?;",
            "DELETE FROM ownership_records WHERE vin = ?;",
            "DELETE FROM vehicle_ownership WHERE vin = ?;",
            "DELETE FROM vehicle_metric_log WHERE vin = ?;",
            "DELETE FROM vehicle_images WHERE vin = ?;",
            "DELETE FROM monthly_vehicle_rollups WHERE vin = ?;",
            "DELETE FROM monthly_odometer_anchors WHERE vin = ?;"
        ]
        try db.withTransaction {
            for sql in statements {
                try db.query(sql: sql) { stmt in
                    try stmt.bindText(vin, at: 1)
                    try stmt.executeUpdate()
                } process: { _ in }
            }
        }
        try vacuumOrThrow()
    }

    /// The fleet-wide counterpart of `wipeVehicleOrThrow(for:)`. Spelled out as its own member
    /// because "every vehicle" must never be what a missing argument means.
    func wipeFleetOrThrow() throws {
        try db.discardUndo()
        try db.withTransaction {
            try db.execute(sql: """
            DELETE FROM vehicle_snapshots;
            DELETE FROM charging_baselines;
            DELETE FROM command_receipts;
            DELETE FROM provider_backoff;
            DELETE FROM vehicle_activity;
            DELETE FROM charging_sessions;
            DELETE FROM charging_plan_records;
            DELETE FROM charging_receipts;
            DELETE FROM session_attachments;
            DELETE FROM electricity_contracts;
            DELETE FROM cost_import_batches;
            DELETE FROM bill_lines;
            DELETE FROM charging_samples;
            DELETE FROM battery_health_history;
            DELETE FROM telemetry_logs;
            DELETE FROM trip_tags;
            DELETE FROM logged_trips;
            DELETE FROM trip_details;
            DELETE FROM named_places;
            DELETE FROM trip_corrections;
            DELETE FROM trip_log_exceptions;
            DELETE FROM trip_import_batches;
            DELETE FROM remote_commands_log;
            DELETE FROM air_quality_history;
            DELETE FROM tyre_pressure_history;
            DELETE FROM vehicle_warning_events;
            DELETE FROM connectivity_history;
            DELETE FROM cabin_climate_history;
            DELETE FROM fuel_entries;
            DELETE FROM maintenance_entries;
            DELETE FROM vehicle_due_dates;
            DELETE FROM trip_extras;
            DELETE FROM ownership_records;
            DELETE FROM vehicle_ownership;
            DELETE FROM vehicle_metric_log;
            DELETE FROM vehicle_images;
            DELETE FROM monthly_vehicle_rollups;
            DELETE FROM monthly_odometer_anchors;
            """)
            try removeRecoveryCopies()
        }
        try vacuumOrThrow()
    }

    /// Upgrade and pre-restore copies that Hisingen itself wrote beside the database.
    func recoveryCopies() throws -> [URL] {
        guard !db.path.isEmpty, db.path != ":memory:", db.path != ":unavailable:" else { return [] }
        let file = URL(fileURLWithPath: db.path)
        let directory = file.deletingLastPathComponent()
        let prefixes = [".pre-v", ".pre-restore-"].map { file.lastPathComponent + $0 }
        let manager = FileManager.default
        var copies: [URL] = []
        for name in try manager.contentsOfDirectory(atPath: directory.path) {
            guard let prefix = prefixes.first(where: { name.hasPrefix($0) }) else { continue }
            let suffix = prefix.hasSuffix(".pre-restore-") && name.hasSuffix(".bak.tmp") ? ".bak.tmp" : ".bak"
            guard name.hasSuffix(suffix) else { continue }
            let version = name.dropFirst(prefix.count).dropLast(suffix.count)
            guard let number = Int(version), number > 0, String(number) == version else { continue }
            copies.append(directory.appendingPathComponent(name))
        }
        return copies
    }

    private func removeRecoveryCopies() throws {
        let manager = FileManager.default
        for url in try recoveryCopies() {
            let path = url.path
            guard try manager.attributesOfItem(atPath: path)[.type] as? FileAttributeType == .typeRegular else {
                throw CocoaError(.fileWriteUnknown)
            }
            if unlink(path) != 0 { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        }
    }
}
