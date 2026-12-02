- **Windows publishes now inherit the current macOS release version.** Build, standalone, and MSIX
  publishing read `CFBundleShortVersionString` from `Resources/Info.plist`, use `X.Y.Z.0` for Windows
  identity, and reject stale overrides or mismatched tags before creating artifacts.
