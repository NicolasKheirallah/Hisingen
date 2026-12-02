- **Windows skipped history for the first reading after launch or a car switch.** The recorder
  waited for an earlier fresh reading before it would record, so readings after a stale cache were
  skipped too. Every usable reading now reaches the trip and history stores, and an opt-out or erase
  during the fetch still rejects it.
