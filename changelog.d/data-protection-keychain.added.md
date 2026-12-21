- **Release builds can use the data protection keychain.** Set `PROVISIONING_PROFILE` locally or the
  `MACOS_PROVISIONING_PROFILE` secret in the release workflow. Existing items move on first use.
  Without a profile the app keeps using the login keychain, and a diagnostic export says so.
