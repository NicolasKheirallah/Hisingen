# Remote controls

Hisingen can lock the car, start climate, change charging settings and more, depending on the brand, the car and your account. Every remote control is off until you turn it on in **Settings → Data & Controls → Remote Controls**.

> [!WARNING]
> A provider can accept a command before the car carries it out, or without the car carrying it out at all. Do not rely on Hisingen for anything where safety or timing matters.

## Supported commands

Availability always depends on the car, the account and the provider.

| Command | Polestar | Volvo |
|---|:---:|:---:|
| Climate start and stop | Yes | Yes |
| Lock and unlock | Yes | Yes |
| Lock with reduced guard | No | Yes |
| Horn and lights | Yes | Yes |
| Windows | Yes | No |
| Tailgate | Yes | No |
| Air cleaning | Yes | No |
| Charge limit | Yes | No |
| Charging current limit | Yes | No |
| Charge now and resume schedule | Yes | No |
| Charging schedules | Yes | No |
| Saved charge locations | Yes | No |
| Climate schedules | Yes | No |
| Software installation | Experimental | No |
| Engine start and stop | No | Yes |

All Polestar commands use interfaces that Polestar has not documented for third parties. Treat them as experimental: they can stop working without notice.

## Authorize commands

### Authorizing remote commands (Polestar)

Commands need a second authorization in addition to your Polestar ID sign-in. Choose **Authorize Remote Commands** under **Settings → Connections → Remote Command Permissions**, or use the banner that appears when a command needs it. If authorization fails, the alert names the step that failed.

A Developer Portal connection is read-only. To send commands, use Polestar ID or Augmented mode. See [Polestar setup](install.md#polestar-setup).

### Volvo permissions

Lock, honk and engine commands need permissions that Volvo grants to the developer application in use. If you use your own application, request them in the Volvo Developer Portal.

## What the car reports decides what you see

On Polestar, Hisingen reads the car's own capability record:

- Locking and unlocking follow the lock types the car reports. A car that can only unlock its trunk keeps the tailgate control, and the disabled **Unlock** says why.
- Climate follows the reported climate type. Charging timers and saved charge locations follow the reported charging capabilities.
- A car that reports no horn or light mode has no honk or flash control.

On Volvo, controls follow the command list that Volvo returns for the car. Volvo's public API has no climate temperature, window, trunk or charging commands, so Hisingen does not offer them.

## Confirmation

Routine commands, such as locking and climate, carry less risk than commands such as unlock, honk and engine start. Those sensitive commands show an alert and need Touch ID, Apple Watch or your Mac password, depending on what macOS offers.

| Where the command starts | Routine command | Sensitive command |
|---|---|---|
| Controls in the app | Sent when you select it | Alert and device-owner check |
| Apple Shortcuts | Sent | Alert and device-owner check |
| Widgets, Control Center, links and AppleScript | Alert | Alert and device-owner check |
| Command line | Sent | Needs `--confirm` and the device-owner check |
| Schedules and triggers | Sent | Refused |

To require the check for routine commands too, turn on **Require device-owner authentication** in **Settings → Privacy & Data**. Widgets and Control Center controls open Hisingen, which sends the command after you confirm.

## Results

Hisingen separates a command the provider accepted from one the car has confirmed. Where the car reports the setting, the command stays pending until a new reading shows the change.

A Polestar command waits up to 15 seconds for a reply. If none arrives, Hisingen reports that the command may have reached the vehicle, because it cannot tell whether it ran. Check the car before you send it again.

### Retry, Undo and routines

- **Retry** appears only when the failure proves the command did not run.
- **Undo** appears for 30 seconds after a reversible command.
- **Routines**, on the Plan tab, run a saved sequence of commands. Every step is checked before the first one is sent. If one of them cannot run, nothing is sent and the routine says why. Each step is checked again on its turn, and the routine stops at the first failure.
- **Wait for the car to confirm**, in the routine editor, holds the next step until a new reading from the same car shows the effect. The run stops if the car does not confirm in five minutes, if you stop it, or if the car or account changes. The choice is missing for steps the car never reports, such as climate on a Volvo.
- After a run, each step shows **Confirmed by the car**, **Sent**, **Uncertain**, **Not sent** or **Skipped**. You can pick steps that were not sent or were skipped and run them again. Sent and uncertain steps are never offered, because the car may already have acted.

## Home charger commands

**Charge now** and **Pause** on a paired home charger go to the charger, not the car, so they do not depend on what the car supports. See [Charger commands](home-charging.md#charger-commands-and-what-done-means).

## Automations and Shortcuts

To run commands on a schedule, from a trigger, or from Shortcuts, links or AppleScript, see [Automation](automation.md).

## Command line

`hisingen cli` lists vehicles and sends commands from a terminal. See [Command line](automation.md#command-line) for the options and exit codes.

## Related

- [Polestar command mappings](api/field-mappings.md#polestar-which-call-carries-each-command), for developers
- [Terms of use](../TERMS.md)
