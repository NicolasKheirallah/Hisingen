# Motion system

Animation in Hisingen shows a change of state, acknowledges input or marks background activity. The design rules are in [DESIGN.md](../../DESIGN.md). The vehicle image has its own rules in [Vehicle motion](vehicle-motion.md).

## Tokens

All durations and springs are defined in `Sources/Hisingen/UI/Motion.swift`. Views use a token and do not define their own timing.

| Group | Used for | Tokens |
|---|---|---|
| Interaction | Press, hover, tab change, theme change | `interaction`, `selection`, `flick`, `theme` |
| State | The car or a card changed | `stateChange`, `cardChange`, `layout`, `refreshSweep` |
| Entrance | Content appears | `entrance`, `materialize` |
| Telemetry | A new reading replaces an old one | `telemetry`, `progress` |
| Ambient | A condition that continues, such as charging | `breath`, `livePulse`, `chargeGlow`, `spin` |

| Duration | Seconds |
|---|---|
| `micro` | 0.11 |
| `fast` | 0.20 |
| `standard` | 0.32 |
| `large` | 0.50 |
| `deliberate` | 0.66 |

State springs are critically damped, so they do not overshoot. Ambient cycles last from 1.4 seconds (`spinCycle`) to 3.4 seconds (`breathCycle`) in the panel.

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
| `hisAnimation(_:value:reduceMotion:)` | An animation that stops under Reduce Motion |
| `PressableButtonStyle` | Press and hover feedback for custom buttons |

## Menu bar icon

`UI/Shell/MenuBarPresentation.swift` chooses one state. When several apply, the first in this list wins: warning, command in progress, charging complete, charging, climate active, connected, normal.

`MenuBarIconState.resolve(_:)` is a pure function and has unit tests. Two states are animated: charging (18 frames over 3.6 seconds) and a command in progress (12 frames over 1.2 seconds). The frames are drawn once and reused, because charging can last for hours. The animation stops when the screens sleep and is replaced by a still icon under Reduce Motion.

"Charging complete" is shown for four seconds. `StatusItemController` schedules the change back, since no new reading triggers it.

## Charging

`ChargingParticleFlow` draws the moving energy in the gauge with a `CAEmitterLayer`. The fill moves with `progress`, and symbols use `breath`. The floating charging panel keeps its view between readings so that values can animate.

## Adding an animation

1. Use an existing token. If none fits, add one to `Motion.swift`.
2. Choose the group by why the change happens.
3. Support Reduce Motion through the helpers.
4. For ambient motion, check that it stops when the view is not visible.
