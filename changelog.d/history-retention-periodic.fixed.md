- **History pruning ran only at launch and always rewrote the whole database file.** A menu-bar app
  that stays open for weeks never pruned again. The weekly prune is now re-checked every six hours,
  skips overlapping runs, drops `trip_tags` rows whose trips have aged out, and runs `VACUUM` only
  when a quarter of the file or 16 MB is free space, so the writer lock is held far less often.
