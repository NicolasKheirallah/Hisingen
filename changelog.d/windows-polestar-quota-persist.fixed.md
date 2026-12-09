- **The Polestar Data Portal call budget now survives a restart.** The daily counter is stored
  as a non-transferable preference, restored when the provider is built, and saved whenever a
  portal read reserves a call or the service returns Retry-After. A settings archive never
  carries the counter.
