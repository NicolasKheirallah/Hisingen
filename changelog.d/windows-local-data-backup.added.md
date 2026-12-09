- **Windows can back up and restore its local databases and import a macOS history backup.** A
  backup is a ZIP of consistent SQLite snapshots with a manifest; restore validates every snapshot
  and keeps a pre-restore copy of each file. The macOS import reads only sessions, telemetry and
  charging samples.
