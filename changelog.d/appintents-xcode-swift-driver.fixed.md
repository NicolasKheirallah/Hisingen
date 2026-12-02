- **`make app` could fail while generating App Intents metadata with Xcode 26.3.** SwiftPM now
  logs a `swiftc` driver command with a response file instead of a direct `swift-frontend`
  invocation. The metadata step now captures and expands that command safely, so local and CI
  package builds continue to produce `Metadata.appintents`.
