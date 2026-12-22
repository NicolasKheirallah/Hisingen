# Vehicle motion

How the vehicle image on the Now tab enters and changes. Shared timing is in [Motion system](motion-system.md).

| File | Role |
|---|---|
| `UI/Vehicle/VehicleMotion.swift` | Decides which motion to use. Pure functions without views. |
| `UI/Vehicle/VehiclePresentationView.swift` | Runs the motion with SwiftUI keyframes and sizes the image |
| `Services/Persistence/VehicleArtworkStore.swift` | Decodes images off the main thread and keeps the last eight |

## When the car moves

Opening the panel often should not repeat a long animation, so the entrance depends on the time since the last one.

| Situation | Motion |
|---|---|
| First time, or more than 10 minutes since the last entrance | Full: 0.66 s over 124 pt |
| 2.5 seconds to 10 minutes | Short: 0.40 s over 44 pt |
| Less than 2.5 seconds | None |
| Interior image | Fade in 0.30 s without movement |
| Another car or angle | Transition in 0.34 s with a 26 pt offset |
| Reduce Motion | Fade in 0.16 s, or 0.14 s for a transition |

A new reading for the same car and image does not start any motion.

## Direction

The car drives in the way it faces. Side, front three-quarter and overhead images face right, so they enter from the left. Rear three-quarter images enter from the right, as do straight front and rear images.

## Layout

`VehicleRenderLayout` sizes the image. The container is 220 pt high with 205 pt for the car and an 8 pt inset. In a wide panel it can grow by up to 35%.

## Tests

`VehiclePresentationAnimationTests` covers the choice of motion, direction and layout. `VehicleArtworkStoreTests` covers decoding and the cache.
