- **Command links can replay an already-offered vehicle command.** `hisingen://command/<verb>`
  supports the lock, climate, pre-cleaning, charging, windows and honk/flash intents, but only by
  selecting an intent the current projection already offered; scope, consent, owner confirmation
  and capability checks still decide whether anything is sent. Unknown or stale links show the
  normal refusal notice.
