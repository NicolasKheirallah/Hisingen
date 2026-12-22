# Technical debt

Known weaknesses in the current implementation, with the next step for each. Remove an item when it is fixed.

1. **Large files:** `HomeChargingModel.swift`, `PolestarAPI.swift` and `HisingenContentView.swift`
   each have more than 1,300 lines. Split out a complete workflow when it changes. Do not move
   lines into thin wrappers only to make the files shorter.

2. **Scripted Polestar sign-in:** `PolestarAPI.obtainAuthorizationCode` reads the login form with
   regular expressions. A redesign of the page breaks it with a generic error.
   It should move behind a protocol so the browser-based flow used for remote commands can
   replace it without touching the API core.

3. **Many Volvo requests:** one Volvo refresh sends about 15 parallel requests, plus capabilities
   and images. A budget in the refresh coordinator would protect against stricter rate limits.

4. **Internal declarations in Domain and Support:** the layers build as their own SwiftPM
   modules ([ADR 0014](../adr/0014-compiler-enforced-module-layers.md)), but the app and tests
   read them through `@testable import` with `-enable-testing` set in `Package.swift`, because
   promoting ~20,000 lines to `package` access means writing explicit initializers for every
   struct the app constructs. Next step: promote one subsystem at a time (start with
   `Domain/Export` and the history records, which have the fewest external constructors), then
   remove `-enable-testing` from a layer once no source file `@testable`-imports it.
   Services and UI are still one target, so UI can still reach provider DTOs; splitting them
   starts with a narrow protocol over the `PreferencesStore` reads the views make.

5. **Test gaps:** there are no tests for the private text of each notification, for a complete
   Sparkle update from a signed feed, or for App Intents dialogs.
