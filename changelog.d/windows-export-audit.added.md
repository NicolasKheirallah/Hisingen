- **Added a static export audit for Windows.** A pure check inspects named documents for raw VINs,
  unconsented coordinate fields or pairs, tokens and keyed secrets, and JSON properties outside the
  caller's allowlist, with tests over documents from the real exporters and injected negative controls.
