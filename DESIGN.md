# Hisingen design

Hisingen is an independent macOS menu bar instrument for connected-car owners. At a desk it answers two questions: what did the car last report, and what can I do about it? Its visual system is one typeface, white and black, square geometry, and specifications read as a figure over its label. This file is the single design reference. It holds the direction, the rules for each view, and how they are checked.

## Design read

- **Product:** a desktop instrument for checking and operating a connected car.
- **Use:** quick checks at a desk, with longer visits for schedules, charging records, and vehicle details. The pointer and keyboard are equal paths.
- **Character:** literal, flat, quiet.
- **Bright spot:** the car, and the battery and range figures under it. Black carries selection and the primary action. Live state (charging, an active control) takes the theme's active colour: its accent, or amber in Monochrome Precision, whose accent is ink.
- **Signature:** the spec grammar. A figure sits above its muted label, rows are divided by hairlines, and a chosen place is marked by a 2pt underline the width of its label.

**Energy 2 / Rhythm 3 / Motion 2.** Contrast comes from scale: one large figure pair per screen and regular type everywhere else. Now, Plan, Log, and Car keep different reading patterns. Motion clarifies selection, live telemetry, and gesture response.

Three principles hold the rest together. Strip away anything that delays reading. Keep the distinction between reported and estimated data. Keep control latency visible. An accent colour alone would produce a theme, and these three decisions are what make the instrument.

## Surfaces and palette

Monochrome Precision is the base palette: `#FFFFFF` and `#000000` canvases, a `#666666` secondary, a 12 % hairline, and a `#EFEFEF` studio fill (`#1A1A1A` in dark) for control cards and notices. Panel surfaces do not round, cast a shadow, or use a gradient, and the macOS window owns the corners. Three exceptions are deliberate and sit outside panel surfaces: floating overlays such as the command palette may round and cast a shadow; chart series and gauge fills may use area fills and glows to encode data; vehicle artwork may carry its render shadow and glow. Sections inside a tab are not surfaces: they sit directly on the canvas, divided by hairlines. The Now control cards are the deliberate exception, square cards on the studio fill. The panel draws no glass or material surface; translucency belongs to the system chrome around it.

| Palette | Light canvas | Dark canvas | Accent, light | Accent, dark |
|---|---|---|---|---|
| Monochrome Precision | `#FFFFFF` | `#000000` | `#000000` | `#FFFFFF` |
| Hisingen | `#F7F7F7` | `#151515` | `#A3390A` | `#FFAA7A` |

`Palette.activeFill` is the live colour: the charge line while charging, the timeline's charging bands, and every active control card. It is the theme's accent, with `activeOn` (the canvas) for text on it, so live state follows the reader's theme. Monochrome Precision's accent is ink, so it uses a warm amber (`#B5770F` light, `#E8A93A` dark) with black text instead: 3.7:1 and 10:1 as a graphic, 5.6:1 and 10:1 for the text. Other palettes keep their colours and take the same geometry, type, and states. Semantic colours identify safety, warning, and system status, always with a label.

The live colour and the Hisingen accent carry separate values in each appearance to meet contrast. Theme names describe a colour or a place.

### Reader-made themes

Settings, Appearance ends the theme grid with Create Theme. A theme is a name and three colours: accent, light background, and dark background. `CustomThemeColors` derives everything else and adjusts the picks until every text pair reads: a light background is lifted to at least 0.80 luminance and a dark one sunk to at most 0.03; muted text firms toward ink, and the accent darkens in light and lightens in dark, until each clears 4.7:1 on the canvas, the card, the chip and the accent's own 12 % wash. The editor previews both appearances in the resolved colours and says the colours are adjusted for readability. Themes live in the database's `custom_themes` table (schema v8), which sits in Application Support and outlives app updates, a reinstalled bundle and a reset preferences domain; `custom_themes_v1` in preferences is a mirror for fast palette reads and travels with a settings export. The first read of each launch reconciles the two, copying a theme missing from either side. Themes are picked with `AppTheme.custom(id)` (raw value `custom:<id>`), so they ride the same per-vehicle and per-brand storage as shipped themes. Deleting a theme clears every selection that named it. `CustomThemeTests` sweeps 200 hostile combinations.

## Type and copy

One face: Helvetica Neue, which ships with macOS. `HisingenTheme.font` maps the weight ladder onto two cuts. Roman carries displays, values, labels, and headings; Medium appears only for semibold and heavier, or medium below 11pt. Running text tracks at -0.019em, display sizes at -0.036em, and text below 11pt gets a little air back. Monospaced design keeps the system face for the plate and readouts. The shared ramp still scales with the reader's text size and the density preset. Scale, alignment and white space carry the hierarchy, so headings are not repeated in bold.

Hisingen's copy is literal: name the subject and its state, then say what to do. Battery, Estimated Range, Locked, Last known readings. Commands start with the verb and preserve established translations. Unsupported or missing readings stay distinguishable from zero. A labelled estimate remains an estimate.

The voice shifts by view:

- In Now, “Estimated Range” qualifies the number and “Last known readings” qualifies the whole display. “Unlock” is an instruction, while “Locked” is a report.
- In Plan, a time gets the largest type because it answers the question first.
- In Log, dates, units, and an estimate label carry the evidence.
- Car treats identity as specifications with labels and values. The title is the model itself, so the surrounding page needs very little prose.

Clock times default to 24-hour time. The Time Format picker in Settings → General switches clocks,
charts and time fields to 12-hour time. Times retain their original time zone and schedule values.

## Main views

- **Shell:** the Hisingen wordmark in regular display type, text tabs, and a 2pt ink underline under the active tab resting on the header rule. Long tab sets fall back to a scrolling icon strip with full accessibility labels.
- **Now:** model name, then freshness: "Checked" plus one shared reading age when every reading agrees; a reading that differs keeps its own line. The car sits straight on the canvas, grounded by its own render shadow; battery and range read as figures over labels, and the 2pt charge line is ink at rest, gold while charging, muted when historical. The control cards under the car are the reader's choice (Settings → Tabs & Cards → Controls on Now): Locks, Climate, and Charging by default, plus Charge Limit, Current Limit, Air Cleaning, Windows, Honk & Flash, and Tailgate. A chosen card draws only when its remote feature is on and the car reports the capability; locks, climate, and charging always show their state. They sit in a grid: three across, four as two by two, one column at accessibility sizes. Each is a square card on the studio fill; each card is the control, with the verb and an arrow at the foot (the arrow appears on these cards only). An active card (climate or air cleaning running, the car charging) fills with the theme's `activeFill` and writes in `activeOn`: the accent with canvas-coloured text, the pairing the primary button already passes, or amber with black text in Monochrome Precision. A car already charging on its schedule offers no action, since there is no plain stop command, and an unplugged car offers no Charge Now. The state is always written on the card too. A running climate card also counts down the time the car reported: “18 min remaining”, redrawn once a minute from the moment of the report, rounded up, never in seconds, and gone at zero until the next reading. Charge Limit and Current Limit are steppers: each press raises the limit one step and the verb names the result (“Raise to 85%”). A step is 5% or 10% (Settings → Tabs & Cards → Controls on Now → Limit step) of the highest value the car allows, so 5 or 10 points of charge target and about 2 or 3 A of a 32 A cap, never under 1 A. A press builds on a queued value when the car has not applied one yet, and the card says “queued” until it does. At the ceiling the card says “Maximum” and the next press restarts the limit at 40% of the highest value the car allows (13 A of a 32 A cap, 40% for a charge target), with the verb “Lower to 13 A”, so the card climbs again instead of dead-ending. A small pencil at the foot of each limit card, a separate control beside the card's own button, opens a number field with the allowed range written under it; Save stays off until the number is inside it. Plan gives the same pencil to its Current Limit, and each saved charge location's amp limit gets the pencil and a step button with the same restart.
- **Home charger:** a card of its own, placed, ordered and hidden like any other (Now and Plan carry it by default, right after Charging; Car and a tab of the reader's own can take it from Add Cards). It draws only while the reader is signed in to the charger's service and the charger is paired to this car: with no saved login it does not draw, Add Cards does not offer it, and a placed copy reads "Sign in required" in Settings. A login the service later rejects keeps the card, which then says so and where to sign in again. The card opens with a section headed by the place and the charger ("Home · NexBlue"). The car's line is muted context, the session line is the figure (wall power, energy delivered, expected finish), then the plan, one notice when something needs attention, and the actions. The charger's state is never merged into the car's: a connector the charger confirmed reads "Plugged in", one only the car reported reads "per the car". A command stays pending in words until the charger's own reading confirms it, and stale readings keep their last values labelled "Last known". Under the session figure a muted line gives the current in each phase against the limit that applies, only while charging and only from readings still current. A "Charger details" disclosure at the foot of the section lists voltage, current, the limit, cable rating, circuit fuse, phase mode and network as spec rows; the limit row takes the warning mark when the cable or the circuit fuse binds below the set limit. Chargers that report none of it show neither. Amber appears only as the pulsing mark while energy moves.
- **Plan:** the "when" page. It opens with the departure: the car's next reported departure, or a time the reader picks to check (kept in the panel, never sent to the car), in large type with the readiness message under it. A 24-hour hairline ruler follows: charging windows as amber bands (solid while charging), climate timers as ink marks, departure as a tick. Then every timer as a row with Edit or Details, and Add Schedule at the end. Charging follows (one target slider; the current limit with its note in an info button, its presets as underlined choices with the reported limit marked, and a slider; Charge Now and Resume Schedule), then the planner (the cheapest window as the largest time, the planned average and the price now as figures over labels, then an hourly price chart: bars in one grey, the planned hours in the live colour on a faint band of it, gridlines from zero in the price series currency, a hairline and weekday at each midnight, and an ink tick for now; height is the only price encoding), then climate settings: temperature and seats, which Now's climate card uses when it starts climate. Start Climate lives on Now. Lock, window and locate, and software install controls live on Car; Plan keeps one only when the reader placed it there or their Car layout does not draw it. The remote-commands footnote closes the tab.
- **Log:** two underlined rows: the period (with Custom… opening the range editor) and the section group (All, Charging, Driving, Climate, Status). The full-history note lives in an info button. One large period figure, the ruled session chart, and month comparisons as figures over labels. A selected charging session leads with its total price over its average price per kWh, read from the charger when it measured the session and labelled Estimated Cost when it did not; the price per kWh runs under the power chart as one ink stepped line with a dashed average weighted by energy, and the cheapest slots are a faint band behind it. Price is encoded by height only, so Tibber's rating appears in the scrub readout as words, not colour.
- **Car:** the category filter shares a row with the jump and report menus. Freshness is named only for an offline copy, a stale check, or an old reading; the footer covers the rest. Model and year, the car straight on the canvas as on Now, the VIN and specifications as values over labels. Software install sits after the software section; lock controls and windows, honk and flash after parking location. Reading timestamps come last, with their explanation in an info button.
- **Rows and headings:** `KVRow` is a spec row: label, value, hairline beneath; a symbol only for a warning. Section headings are words at display size, with a symbol only where it carries state.
- **Navigation rows:** `NavigationRow` is how a card sends the reader somewhere else, on every tab (Open in Plan, Open in Log, Battery Diagnostics, Latest Charging Session, the departure check, Edit plan, Details, Open in Maps, and the links from Car and Settings into other places). It matches a disclosure row: medium body label, an optional muted second line, a muted chevron at the trailing edge, no box. The outlined button is for a button that acts (Charge Now, Pause, Save), so shape tells a command from a place to go. A link names its destination as the reader sees it: Plan, not Controls.
- **Car chips:** with more than one car, Now opens with the car names as text, the chosen one in ink with the 2pt underline, all in one weight so choosing a car moves nothing. The footer's vehicle menu steps aside on Now while the chips list every car. It stays on the other tabs, and wherever the garage holds a car or a signed-in brand the chips do not list.
- **Messages:** a command receipt shows the green filled check only once a reading matches; an acknowledged command gets a plain outline. Every message closes with the same `DismissButton`.
- **Notices:** `hisNotice` draws the studio fill with a 2pt edge in the notice colour (4pt under Increase Contrast); text stays ink.
- **Settings and sign-in:** a text-only sidebar marked by a 2pt ink bar, a search field with a rule beneath, and the brand choice as an underlined row. Sign-in options are outlined tiles; the chosen one takes a 2pt ink edge.
- **Mini panel:** flat canvas with a hairline edge, battery as a figure, power and time muted, and the gold charge line.
- **Charts:** in the Monochrome Precision palette, ink for the primary series, greys for supporting ones, a deep gold for attention.
- **Icons:** outline SF Symbols throughout; filled glyphs remain only for warning, success, and error marks.

Now and Plan share the charging planner and command receipts. Each card that has a summary and a full form draws the form the reader chose for that placement in Settings → Tabs & Cards: Now defaults to the summary, whose link opens the full card, and every other tab defaults to the full card. Choosing **Full** on Now draws the planner, home charger, departure check, doors and location in place, with the information their full form carries. A card on the tab its summary would open keeps the full form only. The latest saved charging session opens in Log. Car carries the tyre schematic by default. A reader can still place it on Now.

The shipped Now layout places a warning notice between the header and the car profile. A tyre warning names the affected wheels and opens Tyres in Car when that section is visible. Live charging power and the estimated finish sit on the Charging control. The detailed Charging card leads with reported state, power and time-to-target figures, follows with a 2pt battery-to-target meter, and keeps the remaining readings in a responsive specification grid. Its live rail uses the active colour and becomes muted for an offline copy. The departure link follows the controls. Vehicle details folds the supporting cards below the quick view. An explicit card arrangement keeps its own order.

Log places charging sessions and recent activity after the period summary and before monthly and longer-term charts. Car places parking and access, tyres, service, battery and software between the overview and specifications. Reading freshness stays last.

Now puts the current weather symbol at the top right, with the outside temperature beside it. The symbol and temperature open the weather readings and observation time. When the vehicle overview is hidden, the weather item can still draw on its own.

Settings keeps account permissions and vehicle-specific references in Accounts, card layout and the per-placement card view in Tabs & Cards, and retention, redaction, authentication and backups in Privacy & Data. Notifications owns alert preferences, including charging planner alerts. Electricity owns charging prices, zone and connected services. Appearance sets a brand theme default, and Garage can override it for each car.

## Motion and input

`Motion.swift` defines selection, press, refresh, command feedback, and gesture timing. The panel appears with opacity. A swipe or reorder can settle from a position carried by the pointer; telemetry stays anchored while its figures roll. Reduce Motion keeps a crossfade or resolves without movement. The stage, the rules, and the underline add no decorative motion.

Every control card on Now moves for a reason. The cards arrive in reading order with a short opacity stagger, capped so a long selection does not keep the last one waiting. A value that changes rolls instead of swapping, and a symbol that changes (lock to unlock) is replaced. While a command waits for the car the card's symbol pulses, which keeps control latency visible. Two states earn a continuous motion, and only while they last: the fan turns while climate runs, and the symbol breathes slowly while the car charges or the air is being cleaned. Continuous motion stops under Reduce Motion and while the panel is hidden.

The keyboard reaches the whole panel. ⌘1 to ⌘9 select the first nine tabs, ⌘R refreshes telemetry, and ⌘, opens Settings. ⌘K opens the command palette (navigation, vehicle switching, and remote commands through the same gates as the cards). ⌃⌥P toggles the panel, ⌃⌥[ and ⌃⌥] or ⌃⌥1 to ⌃⌥9 change car, and ⌃⌥D opens the detached dashboard window. The ⌃⌥ keys also work while another app is active once macOS has granted the permission; the global bindings are editable in Settings, which shows whether Accessibility trust is granted.

The reader chooses which of the nine control cards show on Now, and can hide and reorder tabs and the items inside them. Settings → Features controls which data Hisingen requests. Moving or hiding a card does not change that permission. The Now cards draw in the order the reader chose: Locks, Climate, Charging, Charge Limit, Current Limit, Air Cleaning, Windows, Honk & Flash, Tailgate by default.

### Open candidates

One open candidate remains. Do not implement it without a decision from the owner.

- **Shortcuts for the three frequent actions.** Lock, climate, and charging are what readers do most, and none has a shortcut. A shortcut would send a command to the car from a keystroke. It needs the same capability gate the cards use today, and a decision on whether a keystroke should ask before it sends, since remote commands show no confirmation dialog now.
Reorderable Now cards shipped: the reader's pick order in Tabs & Cards is the draw order on Now.

## Brand boundary

Hisingen is an independent product with no affiliation to any vehicle maker. It ships no manufacturer wordmark or badge, no licensed typeface files, and no campaign imagery, and it keeps its own vehicle artwork path and outlines.

Theme names describe a colour or a place. None is named after a vehicle maker, a paint finish, or a racing team, and no theme name or subtitle contains a maker's name. `MeasurementUnitsAndThemeTests` checks every theme's title and subtitle against a list of names that must not appear. The two themes that used to carry such names are now Charcoal Gold and Circuit Blue. A saved choice made under an old identifier is rewritten at launch and when a settings archive is imported, so no one loses their theme.

## Verification

Contrast is checked by `Scripts/verify-app-contrast.py`. `Scripts/verify-surface-discipline.mjs` and `Scripts/verify-ui-discipline.mjs` check shared surface, focus, type, and copy rules. For local snapshots of the production views with isolated sample vehicle data:

```sh
HISINGEN_PANEL_RENDERS=/tmp/hisingen-panel sh Scripts/test.sh --filter PanelInspectionTests --no-parallel
```

The Unslopovich visit in `.unslopovich/visits/` records what ran, what was inspected, and the limits of that evidence.
