# Motion system

Animation in Hisingen shows a change of state, acknowledges input or marks background activity. The design rules are in [DESIGN.md](../../DESIGN.md). The vehicle image has its own rules in [Vehicle motion](vehicle-motion.md).

## Tokens

All durations and springs are defined in `Sources/Hisingen/UI/Motion.swift`. Views use a token and do not define their own timing.

| Group | Used for | Tokens |
|---|---|---|
| Interaction | Press, hover, tab change, theme change, a value set by hand | `press`, `interaction`, `selection`, `tabChange`, `adjust`, `flick`, `theme` |
| State | The car or a card changed | `stateChange`, `cardChange`, `layout`, `resize` |
| Entrance | Content appears | `entrance`, `panelArrival` |
| Telemetry | A new reading replaces an old one | `telemetry`, `progress` |
| Ambient | A condition that continues, such as charging | `breath`, `livePulse`, `liveRing`, `chargeSweepCycle` |

| Duration | Seconds |
|---|---|
| `micro` | 0.11 |
| `fast` | 0.20 |
| `standard` | 0.32 |
| `large` | 0.50 |
| `deliberate` | 0.66 |

State springs are critically damped, so they do not overshoot. `flick(velocity:from:to:)` starts a settle at the speed the pointer had when it let go, and is the only spring that may overshoot. `resize` is a bezier because AppKit animates the window and SwiftUI animates its content, and both have to follow the same curve. Ambient tokens name a full cycle, there and back. They last from 2.4 seconds (`livePulseCycle`) to 3.4 seconds (`breathCycle`) in the panel.

A telemetry animation shows that a value was replaced. It must not suggest that Hisingen reads the car more often than it does.

## Reduce Motion

`Motion.prefersReducedMotion` is the single source for the setting.

- `Motion.resolve(_:)` returns `nil` under Reduce Motion, so the change is immediate.
- `Motion.resolveCrossfade(_:)` keeps a short fade.
- SwiftUI views pass `@Environment(\.accessibilityReduceMotion)` to the helpers below.

Every state must also be readable without animation. Charging, for example, is shown by a symbol and a value as well.

## View helpers

| Helper | Use |
|---|---|
| `hisTelemetryValue(_:reduceMotion:)` | Numbers that change with a new reading |
| `CountingFigure` | A battery or range figure that counts to its next reading |
| `hisAdjustedValue(_:reduceMotion:)` | A number the reader is changing with a control |
| `.transition(.hisDrop)`, `.transition(.hisPop)` | A row or banner, and a chip or badge, arriving and leaving |
| `LiveDot` | The dot beside something happening now |
| `hisAnimation(_:value:)` | An animation that becomes a short crossfade under Reduce Motion |
| `PressableButtonStyle` | Press and hover feedback for custom buttons |

## Menu bar icon

`UI/Shell/MenuBarPresentation.swift` chooses one state. When several apply, the first in this list wins: warning, command in progress, charging complete, charging, climate active, connected, normal.

`MenuBarIconState.resolve(_:)` is a pure function and has unit tests. Two states are animated: charging (18 frames over 3.6 seconds) and a command in progress (12 frames over 1.2 seconds). The frames are drawn once and reused, because charging can last for hours. The animation stops when the screens sleep and is replaced by a still icon under Reduce Motion.

"Charging complete" is shown for four seconds. `StatusItemController` schedules the change back, since no new reading triggers it.

## Charging

`CountingFigure` animates from the number on screen to the new reading and draws it with `OdometerText`, whose wheels turn as a car's do: the tens move only while the ones pass from 9 to 0. `EnergyLine` fills with the same `CountPace`, so the figure and the line arrive together. `SeenFigureLedger` keeps the last value shown for each vehicle in memory, and drops it when the vehicle is removed.

`ChargeSweep` runs the light along the charge line as a Core Animation layer, so the render server repeats it without redrawing the panel. Symbols use `breath`. The floating charging panel keeps its view between readings so that values can animate.

## Direction

A view that is leaving keeps the transition from the last time it was drawn. A direction stored in the transition therefore reaches the outgoing view one change late. `TabTravel` and `VehicleCrossover` hold the direction in a reference that both views read as they start to move.

## Trackpad

`DragGesture` reports a held mouse button only. `TrackpadSwipeReader` watches scroll events over the panel, and `TrackpadSwipeTracker` decides once per gesture whether it is a tab swipe, a pull to refresh or an ordinary scroll. Pull to refresh does not use the scroll view's own overscroll: macOS resists so strongly there that a 580 point pull moves the page 40 points.

## Adding an animation

1. Use an existing token. If none fits, add one to `Motion.swift`.
2. Choose the group by why the change happens.
3. Support Reduce Motion through the helpers.
4. For ambient motion, check that it stops when the view is not visible.
