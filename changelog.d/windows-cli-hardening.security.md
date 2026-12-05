- **The Windows CLI pipe clients and URI launcher were less strict than their servers.** Both pipe
  clients now set `PipeOptions.CurrentUserOnly`, matching the listener, and `SystemUriLauncher` opens
  only `https` URIs.
