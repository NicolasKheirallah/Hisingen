- **Five error logs wrote raw error text as public.** The database transfer, launch-at-login and
  CLI local-host failures now pass the text through `DiagnosticRedaction.redact` before it is logged
  with public visibility.
