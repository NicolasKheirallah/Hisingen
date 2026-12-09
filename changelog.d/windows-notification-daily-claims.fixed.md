- **A restart can no longer send the same once-per-day notification twice.** Daily claims are
  stored in a notification SQLite ledger keyed by the local day, kind and an opaque car reference,
  so the row contains no VIN, address or token.
