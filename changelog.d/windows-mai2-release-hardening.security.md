- **Hardened the Windows release transaction.** Windows releases now require exact-commit Windows CI
  proof, validate allowlisted x64 package contents and signatures, checkpoint an SPDX dependency
  inventory, and make signed MSIX/App Installer output conditional on complete production inputs
  while keeping signing keys in a separate post-build job, requiring combined macOS/Windows CI proof
  only before tagging or publication, verifying the notarized manifest before extension and enforcing
  exact default-port, architecture-scoped update-channel bytes; ARM64 publication stays blocked
  until hardware evidence exists.
