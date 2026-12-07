- **Saving a vehicle snapshot no longer takes database locks on the main thread.** `VehicleStateStore.save`
  queued only the history passes; the snapshot write still ran inline behind `historyBarrier` and
  the writer lock, so a history pass or the retention `VACUUM` could freeze the menu bar panel.
  The write, its activity rows and the history passes now run in order on the history writer,
  `snapshot(for:)` answers from an in-memory copy until the row lands, and snapshot and baseline
  reads use the WAL reader connection.
