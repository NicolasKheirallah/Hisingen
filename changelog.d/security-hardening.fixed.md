- **Diagnostics exports no longer carry precise coordinates, and server-named endpoints are
  host-checked before tokens reach them.** Volvo location payloads are redacted at capture,
  the diagnostics archive is written with restrictive permissions, VIN path segments are
  percent-encoded, and cleartext Home Assistant addresses on the local network now warn.
