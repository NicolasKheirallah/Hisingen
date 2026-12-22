# Desktop widget and Control Center controls

The `HisingenWidget` SwiftPM target is the widget extension. SwiftPM produces only its
binary; the `.appex` bundle is hand-assembled by the Makefile the same way the app
bundle is, into `Hisingen.app/Contents/PlugIns/HisingenWidget.appex`.

## What ships

- **Vehicle status widget**, `systemSmall`, `systemMedium` and `systemLarge`, on macOS 15 or later:
  battery, estimated range, charging state and the next reported departure, in the
  same visual style as the panel. The 2pt charge line is
  ink at rest and amber while the car charges.
- **Per-car configuration**: the widget's Edit sheet lists every car the app has readings
  for, backed by `VehicleSelectionIntent` (an `AppIntentConfiguration` widget intent). A
  chosen car is WidgetKit-persisted per widget instance and keeps rendering even when the
  app's active car changes. An unconfigured widget follows the active car.
- **Control Center controls**, macOS 26 or later: thirteen buttons, each a separate control
  (WidgetKit's template builder takes one template per control). Lock and Start Climate are
  URL launchers on the existing `hisingen://` routes. Unlock, Honk and Flash, Charge Now,
  Start Cabin Pre-Cleaning, Stop Climate, Open/Close Tailgate, Open/Close Windows and
  Start/Stop Engine are App Intents from the shared `HisingenIntents` module. Every control
  opens the app and asks for confirmation before anything is sent.

The widget body is display-only apart from navigation: tapping it opens the app on the
existing `hisingen://` routes (`select-car?vin=…` for the car it renders, `status` when
nothing is on file), and its action row carries Lock, Unlock, Climate and Refresh buttons
backed by the shared intents. Those intents set `openAppWhenRun`, so the app performs them
through its registered handler and its normal capability, confirmation and audit path. The
Lock and Start Climate controls open `lock?vin=…` and `climate/start?vin=…`, which the app
treats as any other deep link and asks for confirmation before sending. Nothing in the
extension talks to a vehicle backend.

## How data reaches the widget

`RefreshCoordinator.apply` publishes each completed refresh to
`WidgetSnapshotWriter` (`Sources/Hisingen/Services/Widget/`), which writes one small JSON
file into the App Group container `group.io.kheirallah.hisingen` and asks
`WidgetCenter` to reload all timelines. Signing out removes the file, so the widget does
not outlive the session it drew from. The publication hook disables itself outside the
real app bundle (the same gate the Notifier uses), so test runs and `swift run` builds
never touch the container.

| Field | Meaning |
| --- | --- |
| `schemaVersion` | Bump to force older readers to refuse the file. |
| `vin`, `name` | The active car and its resolved title (label format, nickname, redaction). |
| `batteryText`, `rangeText` | Display strings, formatted by the app's own formatters, converted to the reader's distance unit. Nil means not reported, never zero. |
| `chargingKind`, `chargingText` | Stable state token plus the state's own localized words. |
| `departureText` | The next reported departure, a clock time today or "date · time" later. Nil when none is on file. |
| `fetchedAt`, `writtenAt` | Reading time (the age line is measured from it) and file write time. |
| `languageCode` | The app's selected interface language, so the widget's own strings follow it. Nil means system. |

Beside the single-car file the writer publishes the **garage** snapshot
(`vehicle-widget-garage.json`, schema 1): one entry per car the app can render, with
the active car first and then every other known car that has a stored reading. It is written on
every completed refresh, so a car the reader detached, disconnected or signed out drops
out on the next refresh; the garage is the enumeration the Edit sheet lists and the
per-car widget renders from, never an independent source of fresh readings.

The widget resolves its configured VIN against the two files: a garage match renders that
car; when the garage predates the configuration but the active file still names the car,
the active file renders it; when the configured car is gone the active car stands in with
a muted note naming the car it is showing instead; with no data at all the widget draws
its placeholder ("No vehicle data yet").

Every display string is resolved app side, because the app is the only side that knows the
label format, the distance unit, the clock format and the language. The widget re-derives
exactly one value itself: the "Checked …" age line, which keeps moving after the file is
written. A missing, corrupt or future-schema file draws the placeholder ("No vehicle data
yet") and links to the panel toggle instead of a car.

The extension reloads on its own every 15 minutes so the age line stays correct, and again
on every completed refresh.

The wire shape has one definition, `Sources/HisingenIntents/VehicleWidgetSnapshot.swift`,
compiled into both binaries: the app writes the single-car and garage files through
`WidgetSnapshotWriter`, the extension reads them through `WidgetSnapshotStore` (which also
holds the age line, the one value it derives itself), and the selection resolver lives in
`Sources/HisingenWidget/VehicleConfiguration.swift`. A field or JSON key cannot be changed
on one side only. `WidgetSnapshotRoundTripTests` (Tests/HisingenWidgetTests) still writes
with the app's writer and decodes with the widget's reader, pinning the exchange end to end;
`WidgetSnapshotWriterTests` (Tests/HisingenTests/Unit) pins the app-side mapping, and
`VehicleWidgetGarageTests` (Tests/HisingenTests/Unit) pins garage enumeration, selection and
fallback; staleness thresholds are pinned widget side.

## Localization

The Makefile copies the app's `.lproj` folders into the `.appex`, so the widget resolves
the same English-key tables, and every key the widget uses (Battery, Estimated Range,
Charging, Departure, Checked %@, the age strings, No vehicle data yet, and the texts for
choosing a car) is in all shipped language tables.

## Packaging and signing

`make build` compiles the extension alongside the app. `make app` additionally lints the
extension's plist, assembles `HisingenWidget.appex` (binary, plist with version strings
synced from the app's, `.lproj` copies), and signs the extension first with
`Resources/HisingenWidget.entitlements`, then the app with
`Resources/Hisingen.entitlements`, without `--deep`: codesign's man page warns that
`--deep` applies every signing option to all nested content, which would stamp the app's
entitlements over the extension's and re-sign Sparkle. [Building and validating](../operations/build.md#widget-extension)
describes the signing order. `make universal` lipo's the widget
binary beside the app's. `make app` also generates the extension's `Metadata.appintents`
through `Scripts/generate-widget-appintents-metadata.sh` (see
[app-intents-metadata.md](app-intents-metadata.md)), and release validation fails a bundle
without populated metadata in either the app or the extension.

## Widget configuration and App Intents metadata

`app-intents-metadata.md` describes the build step that produces `Metadata.appintents` for
both bundles, because a SwiftPM build cannot emit the const values
`appintentsmetadataprocessor` needs on its own. A widget's Edit sheet differs from system
discovery in one respect: WidgetKit resolves the configuration intent **inside the
extension's own process**, so the intent needs only to exist in the extension binary. The
generation step additionally ships extension metadata, which is what lets the interactive
widget buttons and the App Intent controls be discovered and run.

`VehicleSelectionIntent` is a widget configuration intent, not a user shortcut: it resolves
in the Edit sheet and is not listed among the app's `AppShortcut` phrases. The
widget gallery has not been checked on a signed installation. See [Open live checks](#open-live-checks).

## Limits

- **Interactive buttons need the metadata build step.** `make app` generates both
  `Metadata.appintents` bundles; `SKIP_APPINTENTS=1` leaves them out, and Shortcuts, Siri,
  the Focus filter and interactive widget buttons then cannot discover the intents (the app
  still runs).
- **The live colour is amber, not the reader's theme accent.** Reader-made themes live in
  the app's database, which the App Group container does not carry.
- **The car picker is gallery-only.** `VehicleSelectionIntent` resolves inside the widget's
  Edit sheet and is not offered in Shortcuts or Siri.
- **Control Center is macOS 26+.** The controls are gated with `#available(macOS 26.0, *)`
  and do not exist on earlier systems.

## Open live checks

These have been compiled and linked but not confirmed on a signed installation:

1. **Widget gallery:** install a signed build, add the widget and choose a car in its Edit sheet.
   On the development Mac, `pluginkit -m` listed neither this build's extension nor that of an
   installed release, so check the gallery itself.
2. **Control Center:** on macOS 26, confirm that each of the thirteen controls is listed, opens
   Hisingen and asks for confirmation before it sends anything.
3. **App Group container:** confirm that the widget shows the readings the app has written.
