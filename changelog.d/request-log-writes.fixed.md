- **The request log rewrote its whole file every few seconds.** New requests are now appended to
  `api-diagnostics.journal`, and the full file is rewritten at most about once an hour or when the
  journal reaches 8 MB. Erasing the log removes both files.
