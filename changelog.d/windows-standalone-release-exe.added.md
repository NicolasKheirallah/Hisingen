- **Tagged releases now attach a standalone Windows executable.** `Hisingen-win-x64.exe` sits
  beside the macOS downloads, bundles the .NET and Windows App SDK runtimes into one file and
  launches without an installer. Its hash is included in `SHA256SUMS` and its build provenance is
  attested alongside the other downloads. It is unsigned and has no updater or registered protocol
  handler, so automatic updates and sign-in callbacks still need the signed MSIX distribution.
