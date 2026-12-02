- **Added Windows protected credential storage and token lifecycle.** Secrets are scoped by provider, account and
  grant under DPAPI, and refresh is single-flight with rotate-on-use persistence and stale-session rejection.
