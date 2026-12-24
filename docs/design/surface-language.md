# The surface language

How a group of content is drawn on the panel, and where each fact is allowed to live. Code comments
mean this document when they say "a section" or "one home per fact". `DESIGN.md` holds the palette,
the type and the description of each view; where the two disagree, `DESIGN.md` is right.

## The three levels

The panel is one flat, opaque canvas. Nothing nests: a surface is one of three things.

| Level | What it is | What draws it |
| --- | --- | --- |
| 0 | **Panel**: the theme's canvas, opaque in every setting | `PopoverSurface` |
| 1 | **Section**: a run of rows that draws no background of its own | `Card`, `CardHeader`, `PanelRule` |
| 2 | **Studio fill**: the ground of a control card on Now, or of a notice | `palette.studioFill`, `hisNotice` |

A section insets its content, gives it vertical rhythm and lets the canvas show through. It never
contains another section. Increase Contrast is the one case where a section gets an outline
(`HisingenTheme.cardBoundary`), because whitespace alone cannot promise 3:1.

The panel was translucent once. A dark window behind it pulled light-mode text down to 1.6:1, so the
material went, and with it the setting that chose between glass and flat. Every contrast figure the
gate checks is now the figure the reader sees.

A window is a surface of its own. The mini charging panel keeps a real fill and edge, and the command
palette may round and cast a shadow, since both float above other content.

## Rules

1. **A rule divides, space groups.** `KVRow` draws a hairline under itself, so a list reads as a
   specification. Between groups the gap is larger than the gap inside them.

2. **A row carries its own height.** `KVRow` owns its vertical padding, so a row is as tall on Car as
   on Plan. A caller does not add its own space around rows.

3. **One left edge.** Every card's content starts at `cardPadding`, whether the card is a `Card`, a
   disclosure or a plain stack, so headings line up down the tab.

4. **One mark per idea.** Selection is the 2pt underline. A warning is a symbol and a word. A notice is
   the studio fill with an edge in its colour. No state gets both a fill and a ring.

5. **An active control fills; a warned one keeps its line.** A running control card on Now takes
   `activeFill`. While a warning is shown above it, the same card stays on the studio fill and carries
   a 3pt line in the active colour along its top, so the warning is the loudest thing on the tab. The
   state is written on the card either way.

6. **Square corners inside the panel.** A radius belongs to something that floats, and to a level bar.

7. **Emphasis is ink, not elevation.** The primary button is filled, the secondary one is outlined, and
   nothing inside the panel casts a shadow. A row that leads somewhere is a `NavigationRow`, not a
   button.

8. **Headings step down in size.** A tab's group heading is larger than the card headings inside it,
   and a card heading is larger than the rows it covers.

## Motion

Two rules govern how a change *arrives*. The token names in `Motion.swift` carry them.

- **Acknowledgement is instant.** `Motion.interaction` is what a press or a focus ring animates with.
- **Overshoot is earned by momentum.** `selection`, `stateChange` and `cardChange` are critically
  damped. A tap carries no momentum, so an indicator that settles past its target and comes back
  argues with the reader.

## One home per fact

The dedicated section owns a fact, and other surfaces point to it.

| Tab | Owns |
| --- | --- |
| **Now** | Live, actionable state for the selected car: charge and range, warnings, locks, climate, charging. |
| **Plan** | When things happen: departure, timers, the cheapest hours, and the outcome of commands sent there. |
| **Log** | Anything over time: sessions, trips, trends, observed changes. |
| **Car** | The record: identity, specification, software, tyres, service, warranty, and the long tail the car reports. |
| **Settings** | Configuration, with a pointer to Car for read-only reference material. |

A reader can move cards between tabs in Settings → Tabs & Cards. The table is about where a fact lives
in the shipped layout.

## Reviewing a change to this layer

`PanelInspectionTests` draws every tab in both appearances at three panel sizes, at the larger text
sizes, and in the offline, active, warning and sign-in states. It checks that each one draws content.
CI runs it on every change and keeps the pictures with the run. To look at them yourself:

```
HISINGEN_PANEL_RENDERS=/tmp/hisingen-panel sh Scripts/test.sh --filter PanelInspectionTests --no-parallel
```

`DesignRenderTests` draws the reference composition in every theme.

Two things to know before trusting a picture:

- **`ImageRenderer` lays `ScrollView` content out empty.** Render through an `NSHostingView` in a
  window, as `PanelInspectionTests` does.
- **The theme is process-wide.** `HisingenTheme.theme` reads `PreferencesStore.shared`, which prefers a
  per-brand key and `vehicle_themes_v1` over `app_theme`. A helper that writes only `app_theme` renders
  every theme as the same picture.
