# Automation

You can run Hisingen's readings and commands from schedules, Apple Shortcuts, links, AppleScript and the command line. Each route uses the same capability and permission checks as the controls in the app. See [Confirmation](remote-controls.md#confirmation) for when Hisingen asks you first.

- [Scheduled and triggered actions](#scheduled-and-triggered-actions)
- [Calendar preconditioning](#calendar-preconditioning)
- [Apple Shortcuts](#apple-shortcuts)
- [Links](#links)
- [AppleScript](#applescript)
- [Command line](#command-line)

## Scheduled and triggered actions

Set these up in **Settings → Automations**. Nothing runs until you add it. The Mac must be awake and Hisingen must be open.

| Type | What starts it |
|---|---|
| Scheduled action | A time, on the days you choose. If the Mac wakes more than 15 minutes late, Hisingen skips that occurrence |
| Arrival or departure | The car reaches or leaves a saved charge location, according to the position the car reports |
| Battery | The level falls below, or reaches, a value you set |
| Cable | The charging cable is plugged in or unplugged |
| Electricity price | The price crosses a value you set |
| Send to every vehicle | You start it. The command goes to each car on the connected account in turn, and Hisingen names the cars that did not answer |

Schedules, places and triggers can run a single command or a saved [routine](remote-controls.md#retry-undo-and-routines). Only commands that need no approval can run unattended. Unlocking the car or opening its windows cannot be automated, and neither can a routine that contains such a step.

In a garage with several cars, choose a vehicle for each scheduled action. An action without one stays paused. Hisingen does not send a command that is already on its way, and refuses a repeat during that command's cooldown.

Arrival and departure need no Location Services permission. The first reading after launch sets the car's starting position.

## Calendar preconditioning

Hisingen can start cabin climate a set number of minutes before timed events in calendars you select. If you have several cars, choose which one to precondition; the feature stays paused until you do.

This needs full calendar access, because macOS write-only access does not let an app read events. Events stay on your Mac. The climate command runs without a Touch ID prompt so it can start while you are away from the Mac.

## Apple Shortcuts

| Group | Actions |
|---|---|
| Status | Get Vehicle Battery, Get Vehicle Status, Get Garage Status, Get Charging Status, Get Recent Trip Summary, Get Energy Breakdown, Get Tire Pressures, Where Is My Car, Refresh Vehicle Data |
| Charging | Set Charge Limit, Set Charging Current, Charge Now, Resume Charging Schedule |
| Home charging | Get Electricity Price, Get Cheapest Charging Window, Get Home Charger Status, Start Home Charger, Pause Home Charger |
| Climate | Start Cabin Climate, Stop Cabin Climate, Start Air Cleaning, Stop Air Cleaning, Start Engine, Stop Engine |
| Security | Lock Vehicle, Unlock Vehicle, Flash Vehicle Lights, Honk and Flash Vehicle |

Each car action has a **Car** field that lists your cars, and a **Vehicle** text field that older shortcuts use. A picked car wins over the text. Cars that share a nickname are listed with the last four characters of their VIN.

Get Vehicle Battery, Get Vehicle Status and Get Charging Status also show a card with the figures they say and how old the reading is. Neither names a VIN, plate or place, and Privacy Mode leaves the car's name out.

A command action hands the request to Hisingen and does not claim that the car has changed. The app reports the provider's result.

The **Hisingen Focus filter** in System Settings applies a vehicle and notification choice while a Focus is on. It can also switch to a saved layout, which is replaced by your own arrangement again when the Focus ends. A car the Focus muted gets its alerts back then, and one you muted yourself stays muted.

## Links

Hisingen registers the `hisingen://` URL scheme. Because a link comes from outside the app, every command link asks for confirmation. Unlock, trunk, tailgate open, windows open, horn, engine start and software installation also need Touch ID or your Mac password.

| Link | Action | Brand |
|---|---|---|
| `hisingen://lock` | Lock | Volvo, Polestar |
| `hisingen://unlock` | Unlock | Volvo, Polestar |
| `hisingen://climate/start?temp=21` | Start climate. Temperature is optional, 16 to 30 °C | Volvo, Polestar |
| `hisingen://climate/stop` | Stop climate | Volvo, Polestar |
| `hisingen://flash` | Flash the lights | Volvo, Polestar |
| `hisingen://honk-flash` | Honk and flash | Volvo, Polestar |
| `hisingen://engine/start?minutes=15` | Start the engine for 5, 10 or 15 minutes | Volvo |
| `hisingen://engine/stop` | Stop the engine | Volvo |
| `hisingen://precleaning/start` | Start air cleaning | Polestar |
| `hisingen://precleaning/stop` | Stop air cleaning | Polestar |
| `hisingen://windows/open` | Open all windows | Polestar |
| `hisingen://windows/close` | Close all windows | Polestar |
| `hisingen://tailgate/open` | Open the tailgate | Polestar |
| `hisingen://tailgate/close` | Close the tailgate | Polestar |
| `hisingen://trunk/unlock` | Unlock the trunk | Polestar |
| `hisingen://charge-target?percent=80` | Set the charge limit, 40 to 100% | Polestar |
| `hisingen://charge-limit?amps=16` | Set the charging current, 6 to 32 A | Polestar |
| `hisingen://charging/override-start` | Charge now, overriding the schedule | Polestar |
| `hisingen://charging/override-stop` | Resume the charging schedule | Polestar |
| `hisingen://ota/schedule?delay=120` | Install software in 120, 480 or 720 minutes | Polestar |
| `hisingen://ota/install` | Install software now | Polestar |
| `hisingen://ota/cancel` | Cancel the software installation | Polestar |

`hisingen://settings` opens Settings, and `hisingen://settings/<page>` opens one page: `overview`, `accounts`, `vehicles`, `features`, `appearance`, `menuBarPanel`, `tabsAndCards`, `general`, `electricity`, `automations`, `notifications`, `privacyData` or `updates`. These links change nothing, so they do not ask.

Add `vin=` to a link to send it to a car other than the selected one. Temperature, charge limit and current are limited to the ranges shown. An engine time or a software delay that is not listed is refused. A command the brand or the car does not support shows a notice and is not sent.

Polestar commands need a Polestar ID or Augmented connection. The Developer Portal connection is read-only.

## AppleScript

The scripting dictionary has three commands: `vehicle status`, `refresh vehicle` and `send vehicle command`. The first and last take an optional vehicle by nickname, model name or VIN. A command sent this way asks for confirmation in the app.

```applescript
tell application "Hisingen" to vehicle status
```

## Command line

The app binary has a command-line mode:

```sh
"/Applications/Hisingen.app/Contents/MacOS/Hisingen" cli vehicles
```

From a source checkout, use `swift run Hisingen cli vehicles`.

```text
hisingen cli vehicles [--json] [--refresh]
hisingen cli send <command> [value] [--vin <vin or name>] [--confirm] [--json]
hisingen cli routines [--json]
hisingen cli chargers [--json]
hisingen cli export sessions [--vin <vin>] [--format csv|json]
hisingen cli snapshot [--vin <vin, name or reference>] [--days <1-366>] [--identify]
hisingen cli help
```

| Option | Meaning |
|---|---|
| `--vin` | A VIN, a saved nickname or a model name. The selected vehicle is used if you leave it out |
| `--refresh` | Ask the provider for a new reading instead of showing the last stored one |
| `--confirm` | Replaces the confirmation alert. Required for any command that is not routine, such as unlock, honk and flash, engine start or a software install |
| `--json` | Print one JSON object on standard output, whatever the result |

Touch ID or your Mac password is still required where the app requires it. The command line cannot change the selected vehicle or settings, sign in or out, or send a command or value the app itself would refuse.

While Hisingen is open, `send` and `vehicles --refresh` use its session through a private local socket for your macOS account. While it is closed, they use the saved session. The command line waits up to 45 seconds for the app.

> [!WARNING]
> If the connection drops after a command starts sending, the result is unknown and the exit code is 1. Check the vehicle before you retry.

| Exit code | Meaning |
|---|---|
| 0 | The provider accepted the command |
| 1 | The command line failed, or the result is unknown |
| 2 | An unknown command, option or vehicle, or a value outside the allowed range |
| 3 | Refused by the capability check or the provider. The message gives the reason |
| 4 | Not authorized: `--confirm` was missing, or Touch ID or the password check did not succeed |
| 5 | Not sent, and safe to retry. Another command was running, data was still loading, or the session could not be restored |

Without `--json`, results go to standard output and failures to standard error. The JSON object has `status`, `command`, `vin`, `vehicle`, `outcome` and `message`. `vehicles --json` also lists which vehicle is selected, the age of its reading, and whether each command is available, with the reason if it is not.

### Snapshot

`snapshot` prints one JSON object from what is stored on this Mac. It never contacts a provider and never sends a command. `--days` sets how far back it looks (default 30).

| Key | Contents |
|---|---|
| `schemaVersion` | 1. It changes when a key is renamed, removed or changes meaning. New keys do not change it |
| `cars[].car` | An opaque reference such as `car-1a2b3c4d5e6f`, stable on this Mac and different on another. `--vin` accepts it |
| `cars[].vin`, `cars[].name` | `null` unless you pass `--identify` |
| `cars[].serviceHealth` | When each provider service last answered, since when it has failed and why. `null` with no stored reading |
| `cars[].plans` | The planner's own plans, their windows and results. A running plan is listed however old it is |
| `cars[].outcomes` | Commands from the audit log: name, status, time and duration. Error text is left out |
| `cars[].trips` | Start, end, distance, consumption and temperature. No coordinates, places or notes |
| `cars[].periods` | Totals for the current week and month, with how many trips and charges have a cost |
| `cars[].truncated` | Lists cut off at 500 rows |
| `prices` | The stored market series for your zone (SEK per kWh, before fees and tax) and your fixed price |

A missing figure is `null`, never left out. Times are ISO 8601.

### Session export

`export sessions` writes every recorded charging session of one car (`--vin` takes a VIN; the selected car is used without it) as CSV, the default, or JSON with `--format json`. Unlike `snapshot`, it can include the VIN and charging places, so check a file before you share it.

### Read-only access for AI tools

`hisingen cli mcp` is a Model Context Protocol server on standard input and output. It answers only after you turn on **Allow AI tools to read history** under **Settings → Privacy**, and stops answering when you turn it off. Point a client at the app's executable:

```json
{ "command": "/Applications/Hisingen.app/Contents/MacOS/Hisingen", "args": ["cli", "mcp"] }
```

There is one tool, `vehicle_history`, taking an optional opaque `car` reference and `days` (1 to 366, default 30). It returns the snapshot above without VINs, names or private trips. Period totals still count private trips. There is no command tool, and the server holds no provider session.

The permission stops this server, not other software running as you: a program that can start the app's executable can also run the other `cli` subcommands. An AI tool may send what it reads to its own service.
