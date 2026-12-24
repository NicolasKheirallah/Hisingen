- **Combining another Mac's history now matches charging sessions on macOS 26.** SQLite 3.50
  rejected the session map's outer table alias inside its ordered
  subquery, so Combine failed with `no such column: o.id`. A window function now
  ranks the matching sessions inside the join.
