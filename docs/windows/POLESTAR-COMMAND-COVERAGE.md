# Windows Polestar command coverage

The table covers the command cases implemented by `PolestarCommandClient`. A surface can offer a command only when the selected car reports support and the command authority admits the request. Now also uses reported state to choose an action. Fake transport tests verify requests and outcomes without contacting a vehicle.

| Command | Windows entry point | Automated evidence |
| --- | --- | --- |
| Lock, unlock | Now and tray | `PolestarCommandClientTests` and `CommandAuthorityTests` |
| Unlock trunk, open or close tailgate | Now and tray | `PolestarCommandClientTests.EachInvocationUsesItsOwnMethodAndActionValue` |
| Open or close windows | Now and tray | Same invocation test |
| Start or stop climate | Now and tray | `PolestarCommandClientTests`, including the explicit heating and temperature payload test |
| Start or stop air cleaning | Now | Same invocation test |
| Flash, honk, honk and flash | Now and tray | Same invocation test |
| Set charge target or current limit | Now | `PolestarCommandClientTests` |
| Start or stop charging override | Now and tray | `PolestarCommandClientTests` |
| Set global charging timer | Plan edits an existing onboard timer | `PlanScheduleCommandTests` and `PolestarCommandClientTests` |
| Set or delete climate timer | Plan edits or deletes an existing onboard timer | `PlanScheduleCommandTests` and `PolestarCommandClientTests` |

Plan can add a local departure. Creating a new onboard timer needs evidence that the provider allocates a timer without replacing an existing one. The reported timer limit alone does not establish that behavior.

Plan saves the preferred temperature in half-degree steps for the next climate start from Now. For vehicles that report heating support, Plan also saves explicit driver-seat and steering-wheel choices for that start. Plan's charge controls still show reported values. The table records source and contract evidence. A keyboard and fake-provider check through each actual Windows surface remains open.
