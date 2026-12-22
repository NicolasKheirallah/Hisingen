- **A silent home charging server could block its connection attempt forever.** Home Assistant and
  Tibber connections give up after a fixed time, but the wait for the server's first message
  ignored that limit. The connection is now closed when the time is up, so the app can retry.
