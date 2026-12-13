# Provider and authentication validation matrix

Updated: 2026-12-09

This record covers PROV-04, PROV-05, PROV-07, PROV-08, PROV-09, PROV-18, PROV-19 and
PROV-21/22. It separates deterministic provider/auth evidence from live-account evidence, and it
names what could not be exercised in this environment.

## Polestar live transport decision (PROV-05)

Windows uses **polling everywhere**. It does not open a consumer gRPC or WebSocket telemetry
stream:

- Consumer telemetry is GraphQL (`mystar-v2`); the former invented `grpc/telematics` JSON path
  was removed and is not a fallback.
- The `gRPC` HTTP/2 client policy remains for the command/PCCS surface, not vehicle telemetry.
  The command transport returns an explicit stage (`Accepted`, `Delivered`, `Completed`) so a
  queued invocation is not shown as finished.
- A refresh is scheduled at 30 seconds only when the reader enabled `RealTimeUpdates`
  (`App.Refresh.cs` -> `RefreshCadence.LiveInterval`); otherwise the normal 2/10-minute cadence
  applies, with the vehicle-asleep stretch.
- `VehicleRefreshCoordinator.Select`, `Suspend`, `Resume`, privacy changes and `InvalidateAll`
  cancel in-flight reads and advance the generation, so a switch or suspend drops the answer
  instead of writing it under the new scope.
- Polestar quota is reserved before each portal domain read, persisted per UTC day, and a
  `Retry-After` blocks the provider. The 30-second polling path therefore cannot fan out portal
  calls beyond the daily budget.

This is an explicit polling decision, not a claim of consumer live-stream parity.

## Polestar connection modes (PROV-04)

- `Consumer`: Polestar ID grant for discovery, telemetry and commands.
- `DataPortal`: client-credentials M2M grant for read telemetry; commands are refused because the
  portal is read-only.
- `Augmented`: portal M2M token is minted on its own lifecycle for discovery/telemetry, while the
  consumer grant supplies identity overlays and remote commands. A missing consumer session still
  lists portal cars and adds `consumer-session-required`; portal values remain observed and
  consumer overlays are marked cached.
- The global connection-mode preference accepts `augmented`, and production composition maps it to
  `PolestarMode.Augmented`. The Settings option names it “Augmented (sign-in + Data Portal keys)”,
  and the connection note explains that it uses both grants.

Evidence: `PolestarAugmentedPortalTests` (separate portal/consumer bearers and portal-only
discovery), `PolestarProviderTests` augmented provenance cases, and the full Persistence suite.

## Matrix

| Provider / surface | Deterministic evidence | Live evidence | Result | Limitation or blocker |
| --- | --- | --- | --- | --- |
| Polestar consumer (Polestar ID) | Provider, fixture and command suites | Password login, discovery and Data Portal telemetry passed on the recorded account (2026-12-09) | **PASS** | Consumer live stream is not implemented; polling decision above. |
| Polestar Data Portal | Portal golden snapshot, optional-domain and quota tests | M2M telemetry read passed on the recorded account | **PASS** | Command surface is intentionally absent. |
| Polestar Augmented | `PolestarAugmentedPortalTests`, augmented provenance tests | Not re-run interactively in this pass | **PASS (provider/composition)** | UI copy and an interactive augmented account run remain follow-ups. |
| Volvo read/auth | `VolvoP1ParityTests`, provider/sign-in/transport suites | Interactive OAuth code flow not completed headlessly | **PASS (deterministic)** | Live Volvo needs the browser code flow; only fixture/read-probe evidence exists. |
| Volvo transport | Command-list TTL/stale cache, subscription TTL, 422 detail, stage mapping, partial status merge | Not sent live (read-only probes only) | **PASS (deterministic)** | Per-endpoint transport TTLs are represented by the provider’s optional cache; the aggregate status read itself remains a live read. |
| Volvo fields/images | Detail fixture with upholstery, gross weight, seats, doors, steering and both HTTPS images | Not re-run interactively | **PASS (provider/adapter)** | No new Car UI was added in this wave; existing hero consumers receive the provider URIs. |
| Tibber | Price/live/backfill tests | Token, homes and price slots passed on the recorded account | **PASS** | Live socket was not held open in this pass. |
| NexBlue | Provider fixture suite | Password login, charger list and telemetry passed | **PASS** | — |
| Perific | Restore/latest/register tests | Login, meter list and latest register passed | **PASS** | — |
| Home Assistant | Client/transport/plan/session tests | No base URL/token in `.env.secrets` | **BLOCKED (live)** | Supply an HA endpoint and long-lived token, then repeat the saved-pairing read. |
| Chargers (Easee/Zaptec/direct) | Provider and direct-charger suites | No live charger account in this environment | **PASS (deterministic)** | Signed/live charger matrix remains environment-dependent. |

## Command parameters and undo (PROV-19, PROV-21)

- The global charging timer advertises daily start/stop and no weekday mask; the provider rejects
  weekdays for that service. The climate timer advertises a ready time and an optional weekday
  mask and has no stop time. The CLI table, authority schema and provider client agree.
- A saved-place current limit accepts `0..64` A; `0` means “no limit for this place”. Creating a
  saved place omits the field at zero, while updating an existing limit sends zero explicitly.
  `SetAmpLimit` still uses the vehicle’s advertised charging bounds.
- A charge-target undo targets the value captured before dispatch (`PreviousChargeTarget`). No
  previous value means no undo offer. Other reversible cases keep their original inverse command.
- `ProviderCommandSink.Create` returns no sink when neither provider exists and never installs an
  empty default sink. App composition passes the live Volvo/Polestar sinks; the App test asserts
  the composite routes only the provider it was given and that a null pair produces null.

## Live probes not run

The probes are opt-in (`HISINGEN_LIVE_PROBES=1`) and read-only. This pass did not print or store
credentials. Polestar, Tibber, NexBlue and Perific were re-run after the provider changes:
**4/4 passed**. Volvo interactive OAuth and Home Assistant remain the two named live blockers.
