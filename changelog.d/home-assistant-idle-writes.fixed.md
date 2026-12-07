- **The Home Assistant component rewrote its store every minute and could stall on a hung service call.** Idle ticks now write
  only when the saved payload changed. Each charger has its own lock, and the `tibber.get_prices`
  and `switch` calls time out after 30 seconds instead of holding that lock indefinitely. The
  component also unsubscribes its tick and state listeners and saves once more when Home Assistant
  stops.
