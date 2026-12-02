- **A newer development build could make the installed app show empty history.** Schema 12
  monthly rollups and schema 13 currency provenance came from a side branch that was not in
  `main`. Current builds now migrate and open schema 1 through 13, including the early schema 13
  variant whose charging currency column was added after its version bump.
