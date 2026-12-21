- **Credentials stay with the service they belong to.** A redirect to another host no longer receives
  a request that carries a token, key or sign-in form. Connecting to Home Assistant over plain HTTP
  asks for your consent first, diagnostic logs hide bare tokens, and turning off authentication for
  remote commands now asks for Touch ID or your Mac password. Erasing all vehicles also asks
  Polestar and Volvo to end the saved sessions.
