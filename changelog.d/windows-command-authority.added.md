- **Added a Windows command authority.** All 33 vehicle commands pass opt-in, capability, scope, parameter
  and owner-confirmation gates before a fake write, with an atomic duplicate guard, per-command cooldowns
  and independently authorized undo.
