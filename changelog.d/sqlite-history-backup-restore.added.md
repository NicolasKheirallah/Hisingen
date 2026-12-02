- **Privacy & Data can export and restore SQLite database backups.** The export is a complete,
  unencrypted copy of the local database, created owner-read/write only and carrying no
  signature. Restore checks the file's structure only, writes a `.pre-restore` snapshot of the
  current database first, and keeps custom themes, cached vehicle images, price data and
  provider backoff state. Saved locations and vehicle identifiers are in the file; accounts and
  Keychain credentials are not.
