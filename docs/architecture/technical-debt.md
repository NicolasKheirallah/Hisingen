# Technical Debt

Real findings from reading the implementation, not a wishlist. Severity is about impact if it goes wrong, not how hard it is to fix.

## Known remaining debt (post 2026-08 hardening pass)

The items below survived the August 2026 reliability/security pass on purpose: each needs
design work or visual verification rather than a mechanical fix. Everything else from that
audit (SQLITE_TRANSIENT binds, Keychain migration ordering, refresh credential recovery,
`PRAGMA user_version` migrations, transactional wipes/prunes, session epoch guards, hot-key
modifier gating, dead `Preferences` removal) landed in code.

1. **Large implementation files remain.** `HisingenContentView.swift`, `HomeChargingModel.swift`
   and `PolestarAPI.swift` are still large; `PolestarGRPCCapabilities.swift` was split into
   fetcher and parser files in Dec 2026. `CommandCoordinator`, `VehicleSessionController`,
   and `VehicleHistoryRecorder` now hide their end-to-end workflows behind smaller interfaces,
   so future work should deepen a concrete query/export workflow when it changes rather than
   mechanically splitting SQL into shallow repository wrappers.

2. **Scripted PingFederate sign-in** (`PolestarAPI.obtainAuthorizationCode`) scrapes the
   login form's HTML with regexes. Any PingFederate redesign breaks it with a generic error.
   It should move behind a protocol so the browser-based flow used for remote commands can
   replace it without touching the API core.

3. **Volvo telemetry fan-out.** A single Volvo refresh issues up to ~15 parallel GETs plus
   capabilities and images. Correct per endpoint, but a refresh coordinator-level budget or
   stagger would protect against future rate-limit tightening.

4. **The Domain and Support layers are still `internal`.** They build as their own SwiftPM
   modules ([ADR 0014](../adr/0014-compiler-enforced-module-layers.md)), but the app and tests
   read them through `@testable import` with `-enable-testing` set in `Package.swift`, because
   promoting ~20,000 lines to `package` access means writing explicit initializers for every
   struct the app constructs. Next step: promote one subsystem at a time (start with
   `Domain/Export` and the history records, which have the fewest external constructors), then
   remove `-enable-testing` from a layer once no source file `@testable`-imports it.
   Services and UI are still one target, so UI can still reach provider DTOs; splitting them
   starts with a narrow protocol over the `PreferencesStore` reads the views make.

5. **Test coverage gaps.** Auth/token-refresh and old-schema migration paths now have direct
   regression coverage. Still missing: Notifier privacy-body branches, Sparkle end-to-end
   signed-feed staging coverage, and AppIntents dialogs.

6. **Localization of Shortcuts dialogs.** MAINT-02 is resolved for in-code strings: intent
   titles, descriptions, parameter titles and dialogs, the Focus filter's display strings and
   the Shortcuts short titles now resolve through `L10n` like every other surface, with keys
   and translations in all 14 locales. What remains is `AppShortcuts.strings` — the Siri
   phrases are still "undefined" in 13 locales and stay parked on the SwiftPM
   `Metadata.appintents` blocker (docs/development/app-intents-metadata.md).
