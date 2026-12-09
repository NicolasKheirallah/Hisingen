- **History now records the warning, tyre, battery, cabin and air-quality families it already reads.** A
  schema-v4 upgrade adds a scope-and-time index without touching existing rows, and a fresh
  snapshot writes the missing families through the same erase barrier as the rest of the ledger.
