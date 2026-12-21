- **A failed Keychain save could sign you out at the next launch.** When a renewed sign-in token
  could not be stored, for example on a full disk, the write was not tried again. It is now retried
  until it succeeds, and never replaces a newer token or one removed by signing out.
