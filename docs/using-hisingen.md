# Using Hisingen

Use the garage to switch vehicles, then set up notifications, shortcuts and the panel for how you use each car. The [product tour](product-tour.md) shows these settings with sample data.

[Garage](#multiple-vehicles) · [Notifications](#notifications) · [macOS integration](#macos-integration) · [Customisation](#make-it-yours) · [Local data](#your-data) · [Privacy](#privacy)

## First sign-in

For Polestar ID, choose **Sign In with Polestar ID (Web)** to complete verification
in the browser. Expand the email and password option for manual sign-in. If you also
select Developer Portal, the form shows both sets of fields together.

After signing in, use **Open** in Quick setup to choose where **Done** takes you.
Keep **Dashboard** to start with the car, or pick Garage & Fleet, Language & Units,
Menu Bar, Notifications or Home Charging. You can finish without enabling remote controls.

## Finding a setting

On a narrow panel, select **More** beside the current section to switch sections.
Use the menu beside **Search settings** to jump to a matching section. Search for
a unit, keyboard shortcuts, saved layouts or a Now control by its label to mark the
matching row. Clear the query to see **Recently changed**. The clock menu remembers
up to five sections edited through preference controls on this Mac. **Clear** removes
the list. It stores only section identifiers.

In **General → Units**, **Reset** returns all six measurement units to their defaults.
Temperature, tyre pressure and electric consumption then follow the selected distance
unit until you override them. Language, shortcuts and login settings stay unchanged.

Open **Accounts → Connected Services** to review the charger and meter connections,
their last contact times, your supplier setup and the selected electricity provider.
Choose a row to troubleshoot it. **Refresh** reconnects the configured charger and
meter. A saved supplier account alone does not confirm that current prices are available.

In **Privacy & Data → System permissions**, select a row to open the corresponding
settings. For notifications and calendars, start in the app if access has never been
requested. Calendar preconditioning needs permission to read events. Write-only access
lets you add events but does not let Hisingen read them. Remote command permissions
come from your vehicle account.

## Finding vehicle details

In **Car**, choose **Vehicle Health** for tyre, fluid and battery readings, or
**Parking & Access** for doors, locks and saved charging locations. **Diagnostics**
groups reported capabilities, recent activity and data freshness. **All** keeps your
card order. Filters appear only when the car has a visible card in that group.

## Reading times and departure checks

In **Now**, select the time below the vehicle name to open **Reading Freshness**. The check
time tells you when Hisingen fetched data. Each row shows when the vehicle reported that
reading, if known. An offline copy can include different report times.

Expand **Since last visit** in Now to compare battery level, range, charging and warnings.
Changes appear only when both visits have comparable vehicle reports. The comparison
stays in memory until you quit or erase the vehicle. Privacy redaction hides it.

In **Plan**, select the departure time to preview a different date and time. **Done** keeps
the preview in the panel. **Reset** returns to the next scheduled departure or, if there
is none, an hour from now. The preview sends no commands. Use **Refresh** when the panel
identifies missing readings. Plan shows why a refresh is unavailable and when any
provider pause ends. The vehicle may still have no estimate after a refresh.

Open **Compare charging times** in the Plan price card to change the preview target.
The comparison uses constant power and adds 10% for charging losses. The lowest-cost
option needs continuous price coverage until departure. Estimated range scales with
the reported battery level. Each priced window shows its total and average rate per kWh.

To compare solar production, enable **Vehicle Weather** and enter your panel size,
tilt and direction in **Charging Planner** settings. Press Return or leave the size
field to save it. Invalid input keeps your previous value. Clear the field to show
radiation alone. **Most solar** shows the window
with the highest estimated panel contribution when the forecast covers the entire
period and includes usable sunlight. Equal contributions favor the cheaper window.
The kWh and percentage estimates are upper bounds before other household loads.
Prices assume grid power throughout. The preview leaves the charging schedule unchanged.

When EcoPilot controls a NexBlue charger, Hisingen leaves its schedule in place.
You can still compare charging times without writing a timer.

The thin line below vehicle timers shows planned windows
for the paired home charger while its matching Home Assistant plan is live.

In **Log**, use **More** beside the current period or category when the full list does not fit.

In **Log → Charging Sessions**, expand **Home and public charging** to compare
completed sessions in the current selection. Charger readings, manual entries and
vehicle estimates stay separate. Average price uses only the energy with a known
cost and currency. Mixed currencies have no total. Screenshot privacy hides the comparison.

Use the slider below a charging curve to inspect recorded samples with the arrow
keys. Charge level, power, price, current and voltage share one cursor. **Clear**
removes the cursor. Missing readings stay out of the selected sample.

In Charging Trends, production totals use Tibber production and consumption readings
for matching hours. A second figure covers only hours overlapping home charging.
A meter can report generation during a session without measuring how much powered the car.

## Multiple vehicles

Hisingen supports accounts with more than one vehicle.

Each vehicle keeps its own:

* current cached state
* charging history
* charging baselines
* capability observations
* local nickname
* vehicle-specific settings

Polestar and Volvo authentication are also kept separate.

Switching cars doesn't mean mixing their histories or cached information together.

### Volvo sign-in

Volvo has moved to a new sign-in system. After you update, sign in to Volvo once more in Hisingen Settings, because a session from the old system does not work on the new one. On the new system, tick *Remember me* on Volvo's login page, otherwise the session ends with the browser login. A client ID that starts with `vid-` uses the new system. One that starts with `dc-` still uses the original system, which Volvo has said stops working after 31 January 2027.

## Notifications

Hisingen can let you know about useful vehicle events without requiring the app to stay open in front of you.

Depending on the vehicle and the features you've enabled, notifications can include:

* charging started
* charging completed
* charging interrupted
* low battery
* tyre warnings
* service or vehicle-health warnings
* software-update information
* authentication issues
* an unlocked parked vehicle
* weather-related warnings when openings are detected
* unusually slow charging vs a location's own history
* service due soon, when the car shows a service warning or reports 30 days or 1,000 km or less
  to the next service
* a car left in convenience mode for 30 minutes (opt-in), since convenience mode keeps systems on
  and can drain the 12 V battery
* a daily summary (opt-in) at the hour you choose, delayed during quiet hours. It
  excludes muted vehicles and checks battery and range report times separately.
  Missing warning coverage is shown as unreported.
* a weekly or monthly report (opt-in): one banner when the window ends, with distance, energy and
  cost. The full report, including the maintenance log and depreciation, is on History
* a climate session whose run time is nearly used up, or whose battery is too low
* interactive banners: Lock and Mute This Vehicle on vehicle alerts, Resume Schedule
  from an interrupted-charging alert

Charging anomaly alerts are deduplicated per vehicle and respect the mute setting, notification
permission and quiet hours. Sustained alerts keep their elapsed warning time across an app restart. A dead session is shown as
signed out and asks you to sign in again even when notifications are off.

Notification behaviour can be configured in Settings.

**Alerts on your phone** are optional. Under **Settings → Notifications**, choose one:

* **ntfy.** Pick a topic name that is hard to guess, because anyone who knows it can read the
  alerts, and subscribe to it in the ntfy app. You can use your own server and an access token.
* **Home Assistant.** Uses the connection from Home Charging and the companion app's action, such
  as `notify.mobile_app_my_phone`.

Hisingen sends the same text as the banner, so Private Notification Banners applies to both. The
Mac has to be awake to send it.

## Reports

In **Log**, press **⌘F** or select the magnifying glass to search the current period.
Search across trips, charging sessions, commands and observed changes. Select a charging
result to inspect its curve when that card is enabled. When a single charging session
is the only match, press **Return** in the search field to open it. Hidden trips stay
out of results.

**Save** stores the query and category for this vehicle on this Mac. Choose one from
**Saved filters** to use it with another period. Select the saved filter and choose
**Delete** to remove it. Screenshot privacy hides saved searches, session notes and
charging locations in the results. Turning privacy on clears the current search.
Erasing a vehicle removes its filters.

Session notes save on Return or when the field loses focus. If a save fails, use
**Retry** before closing Log.

History ends with **Period Report**. Pick a week or a month and step back through past windows to
see distance driven, energy delivered during charging and ownership costs. Copy puts the
report on the clipboard. Export writes it as a text file. If the period has no recorded
trips, distance appears as **Not reported**.

With **Period Report** visible, press **⌥⌘C** or choose **Compare periods** to compare
two date ranges. Press **Escape** to close the comparison. Both end dates include the
whole local day. **Earlier period** selects the preceding span with the same number
of calendar days. To compare cars, choose the second vehicle and select **Same dates**.
The comparison uses local records. Screenshot privacy replaces names with numbers
even while the comparison is open. Private period reports mask the VIN and leave
out vehicle names and maintenance titles when copied or saved. The app checks
privacy again when you confirm the file location.

* **Ownership costs** adds recorded charging costs, maintenance, insurance payments and the
  estimated loss in value. Trip costs are a separate estimate of the same energy. The subtotal
  excludes them. **Entries with costs** counts priced sessions and log entries against all
  sessions and entries in the period. When each has a price and there is charging and trip
  history, the report and comparison also show this subtotal per 100 km or 100 mi.
  Reports use charger energy when available and leave missing or incompatible session
  costs unpriced. The current electricity rate cannot fill gaps in past receipts.
* **Insurance** is a payment you enter in the maintenance log. Choose Insurance as the kind
  and use the payment date. It counts in that period. Buyer handover files omit these payments,
  including their titles and notes.

* **Trip costs** are distance × the consumption the car reported × your rate. A trip with no
  consumption reading shows no cost rather than a zero. In automatic rate mode the price is the
  average market price over the window, converted with your markup, charges and VAT; when no market
  series covers the window the report says it used the fixed rate.
* **Maintenance** is your own log: date, kind, what was done, odometer and cost. It stays on this
  Mac and is never read from the car. Screenshot privacy hides entry titles. Choose the
  trash icon and confirm the entry’s kind, date and cost before deleting it. If deletion
  fails, the entry stays visible and the app shows an error.
* **Depreciation** is arithmetic on figures you enter under **Ownership figures** — what you paid,
  when, and the annual decline you assume. Hisingen does not estimate a market value, and the
  report prints the assumption it applied so the number can be checked.
* **Recurring reports** (Settings → Automations) post one banner when a week or month ends, once
  per window, with the same figures the report shows.

## macOS integration

Hisingen is built as a native Mac application rather than a wrapped web app.

### Menu bar

The menu bar can show useful information without even opening the Hisingen window.

Depending on your preferences this can include:

* battery level
* range
* charging time
* charging power
* lock state
* compact status
* icon-only status

**Quick Controls** in the menu bar panel include windows, Charge Now / Resume Schedule and
pre-cleaning, where the car supports them. The status item's menu also carries **Timers**,
**Software Updates** and **Charge Locations**: pause or resume a charging window or cabin timer
the car reports, install or schedule an update it has already downloaded, save the car's current
position as a charge location, and switch optimised charging at a saved location. A row that
cannot run is dimmed with the same reason the Controls tab shows, and every row is reachable with
the keyboard and through the VoiceOver Actions rotor. Anything that needs a typed value, such as
a new schedule or a charge target, stays in the Controls tab. The menu bar item has VoiceOver
actions, custom tab icons have descriptive labels in every language, and the price curve reads out
the hour and price.

### Launch at Login

Hisingen can start automatically using the normal macOS Login Items system.

### Keyboard shortcuts

In the panel: ⌘1 to ⌘9 select the first nine tabs, ⌘R refreshes telemetry, ⌘, opens
Settings, and ⌘K opens the command palette for quick navigation, vehicle switching and
remote commands (through the same capability and confirmation gates as the cards).
Globally: ⌃⌥P toggles the panel, ⌃⌥[ and ⌃⌥] (or ⌃⌥1 to ⌃⌥9) switch vehicles, and ⌃⌥D
opens the detached dashboard window. The global keys are rebindable in Settings → Hotkeys
and work while another app is active once macOS has granted Accessibility permission;
without that trust they stay inert, and Settings shows the state.

### VoiceOver and keyboard

Every chart exposes a value summary and the VoiceOver chart rotor, so its points can be read
without seeing the plot. Controls that step a limit answer the standard increment and decrement
gestures: the charge and current limit cards move one step up or down, and the heating steppers
work the same way. Focus sections follow the screen, the tab bar then the tab's cards then the
footer in the panel, and the header, section list and destination column in Settings. Reduce
Motion keeps a quiet cross-fade where a transition would otherwise move.

### System Spotlight

Search your car's nickname and see battery, range and charging state right in Spotlight
results. Entirely local, and the VIN is kept out of the index.

### Focus filter

The Hisingen Focus filter appears in Focus configuration: when a Focus carrying it turns
on, Hisingen applies the vehicle and notification muting choice saved for that Focus.

### Screenshot Privacy Mode

One toggle blurs VIN, registration plate, coordinates and addresses across the app so shared
screenshots stay safe.

### Floating charging panel

Optional tiny always-on-top panel with SoC→target, power and ETA while charging. It never
steals focus; drag it anywhere and the position is remembered.

### Calendar preconditioning

Hisingen can start cabin climate a set number of minutes before timed events in the calendars
you choose. Open Automation on the Plan tab or from Settings → Automations. If your garage
has multiple vehicles, choose which one to precondition. Hisingen pauses calendar preconditioning
while a multi-vehicle garage has no target selected.

Events stay on your Mac. Hisingen reads them through macOS Calendar (EventKit), sets a timer
for the next event, and checks again after sleep or a calendar change. The climate command passes
the same capability and feature checks as the manual control. It runs without the device-owner
prompt so it can start while you are away from the Mac.

### Battery, cable and price triggers

Settings → Automations can run a command when the battery falls below or reaches a level, the
cable is plugged in or out, or the electricity price crosses a value. Each runs once when the
reading changes to what you chose, and Hisingen checks only while it is running and the Mac is awake.
Schedules, places and these triggers can also run a saved routine. A routine with a step that
needs your approval is refused.

### Reminders

The cards that report a service inspection warning, tyre-pressure warnings, or a battery at
or below the plug-in threshold each offer an Add Reminder action. The reminder is written
through macOS Reminders (EventKit) to your default list; it stays on your Mac and is never
sent anywhere. Its due date is a default you can change in Reminders: the plug-in reminder
is due half an hour out, the service reminder at 09:00 on the day the vehicle says service
is due, the tyre reminder at 09:00 tomorrow. Tapping again on the same day adds nothing,
because the note carries a Hisingen key that says the reminder already exists.

The Plug-In Reminder alert can also write the reminder for you. Switch on "Also Add to
Reminders" under Notifications; Hisingen asks for Reminders access when you enable it, and
the automated reminder is created only while that access is granted. It never raises the
Reminders permission prompt on its own. The battery figure in its note follows the Private
Notification Banners setting.

### Calendar write-back

A schedule on the Plan tab can be placed on a calendar: open its details, or right-click
the row, and choose Add to Calendar. Hisingen asks for the same full calendar access the
preconditioning feature uses, offers only calendars you can write to, and creates one
event on the schedule's next start. A charging window keeps its reported end, also past
midnight; a schedule without one becomes a 30-minute event. Each event's note carries a
Hisingen schedule key, so adding the same schedule to the same calendar again does nothing.
Hisingen never deletes events it created: a schedule can also be removed on the vehicle's
side with no signal reaching the app, so removing the event is left to you, and the key
line makes it easy to find.

### Apple Shortcuts

Hisingen exposes cached vehicle information and command handoffs to Apple Shortcuts using
App Intents. The actions are:

| Group | Actions |
| --- | --- |
| Status | Get Vehicle Battery, Get Vehicle Status, Get Garage Status, Get Charging Status, Get Recent Trip Summary, Get Energy Breakdown, Get Tire Pressures, Where Is My Car, Refresh Vehicle Data |
| Charging | Set Charge Target, Set Charging Current, Charge Now, Resume Charging Schedule |
| Home charging | Get Electricity Price, Get Cheapest Charging Window, Get Home Charger Status, Start Home Charger, Pause Home Charger |
| Climate | Start Cabin Climate, Stop Cabin Climate, Start Cabin Pre-Cleaning, Stop Cabin Pre-Cleaning, Start Engine, Stop Engine |
| Security | Lock Vehicle, Unlock Vehicle (authenticated), Flash Vehicle Lights, Honk and Flash Vehicle |

That makes it possible to use this information and these commands inside your own macOS
automations.

Command intents never announce that the car changed state merely because the shortcut ran.
They hand the request to Hisingen, apply the same capability and authentication gates as the
normal controls, and let the app report the provider result. Volvo lock/location permissions
must first be approved for the developer application and enabled in Hisingen Settings.

### URL scheme

Hisingen also registers:

```text
hisingen://
```

for local application navigation and automation. Recognized routes:

| Route | Action | Brand |
| --- | --- | --- |
| `hisingen://lock` | Lock vehicle | Volvo, Polestar |
| `hisingen://unlock` | Unlock vehicle | Volvo, Polestar |
| `hisingen://climate/start?temp=21` | Start climate (temp optional, clamped to 16–30 °C) | Volvo, Polestar |
| `hisingen://climate/stop` | Stop climate | Volvo, Polestar |
| `hisingen://flash` | Flash lights | Volvo, Polestar |
| `hisingen://honk-flash` | Honk + flash | Volvo, Polestar |
| `hisingen://engine/start?minutes=15` | Start engine (`5`, `10` or `15` minutes) | Volvo |
| `hisingen://engine/stop` | Stop engine | Volvo |
| `hisingen://precleaning/start` | Start cabin pre-cleaning | Polestar |
| `hisingen://precleaning/stop` | Stop cabin pre-cleaning | Polestar |
| `hisingen://windows/open` | Open all windows | Polestar |
| `hisingen://windows/close` | Close all windows | Polestar |
| `hisingen://tailgate/open` | Open tailgate | Polestar |
| `hisingen://tailgate/close` | Close tailgate | Polestar |
| `hisingen://trunk/unlock` | Unlock trunk | Polestar |
| `hisingen://charge-target?percent=80` | Set charge target (clamped to 40–100%) | Polestar |
| `hisingen://charge-limit?amps=16` | Set charging current (clamped to 6–32 A) | Polestar |
| `hisingen://charging/override-start` | Charge now, overriding the schedule | Polestar |
| `hisingen://charging/override-stop` | Resume the charging schedule | Polestar |
| `hisingen://ota/schedule?delay=120` | Schedule software installation (`120`, `480` or `720` minutes) | Polestar |
| `hisingen://ota/install` | Install vehicle software now | Polestar |
| `hisingen://ota/cancel` | Cancel software installation | Polestar |

Links accept an optional `vin=` query to target a vehicle other than the selected one.

Every link asks you to confirm before it sends a command. A link comes from outside the app, so
nothing shows that you asked for it. The commands that are riskier in the app (unlock, trunk,
tailgate open, windows open, horn, engine start and software install) also ask for your Mac
password or Touch ID, as the in-app controls do. A link follows the same capability gates as the
in-app controls and never sends a command the active brand or the vehicle does not offer: it gets
a local notice instead. Polestar commands also need a Polestar ID or Augmented connection; the Developer Portal
connection is read-only. Engine runtime and schedule delay must be one of the listed options,
or the link is refused with a notice. Temperature, charge target and charging current are
clamped to their ranges instead.

## Make it yours

Hisingen doesn't need to look identical on every Mac.

Settings has a **Search settings** field that finds sections by what you type, for example
"authorize" or "remote command" finds the Polestar authorization step. **Export Settings** and
**Import Settings** move your presentation, feature, update and notification preferences to
another Mac as one archive of up to 1 MB. Accounts, sessions, vehicles and history are not part of
it. **Reset Preferences** returns those preferences to defaults and keeps accounts, sessions,
vehicles and history.

### Themes

Nine themes are currently included:

* Hisingen
* Monochrome Precision
* Heritage Blue
* Nordic Night
* Aurora Borealis
* Charcoal Gold
* Circuit Blue
* Gothenburg Forest
* Sand Dune

Monochrome Precision and Heritage Blue are independent themes based on publicly documented
design principles from Polestar and Volvo Cars. They don't imply affiliation or endorsement.

**Your own theme.** *Create Theme* beside the theme grid asks for a name, an accent colour,
and a light and a dark background. Hisingen keeps the backgrounds as backgrounds and moves the
picked colours only as far as they need to go for text to clear a 4.5:1 contrast floor, then
previews the result in both appearances before you save. The theme joins the grid and can be
chosen per brand and per vehicle like any shipped one. *Delete* on an existing theme returns
anything that pointed at it to the default palette.

### Controls on Now

Turn on **Compact summary** to hide the artwork and show just the first applicable
control beside the usual readings and warnings. **Show All** expands the view for
this visit. Saved layouts include the compact setting.

Use **First control** to move a selected card to the front. By default, changes apply
to all vehicles using the shared layout. Turn on **Customize controls for this vehicle**
to start with a copy. Turning it off deletes that copy and restores the shared layout.

The cards under the car on Now are yours to choose. **Settings → Appearance → Controls on
Now** switches each one on or off: Locks, Climate, Charging, Air Cleaning, Windows, Honk &
Flash, and Tailgate. Locks, Climate and Charging are on by default. A chosen card draws only
when its remote feature is switched on and the car reports the capability, except that Locks
and Climate keep showing their state with remote commands off, and Charging shows its state on
any car with electric range. The grid closes up around whatever draws: three cards sit across,
four arrange as two by two, and accessibility text sizes stack them in one column.


### Tabs & Cards

Open **Saved layouts** and enter a unique name to save the current tab order, cards,
column layout and shared Now controls. Select **Include units, menu bar and quiet hours**
to save a settings profile with that layout. Expand a name to preview the arrangement
and check the quiet hours before applying it.
**Apply** replaces those settings, so save your current arrangement first if you want
to keep it. Vehicle-specific controls and permissions stay unchanged. Deleting a saved
layout leaves the active arrangement in place.

**Settings → Tabs & Cards** lists the cards each tab can draw. A card can be switched
off, moved up or down, dragged into a new position, or removed; the pane and the tab
read the same list, so a card you switch off does not reappear and one you remove
leaves the tab. A shipped tab takes its own cards back and any card that stands on its
own from another tab, which draws below that tab's own cards. Cards that own a tab's
own state, such as the Log charts and the Car section bars, stay where that state is.

A card drawn inside another keeps its own row here: the weather line and the departure
check inside the Now hero switch off with their rows. Plan's departure timeline is part
of the tab rather than a card, so it stays put.

Some rows say the car has not supplied what the card needs yet (**Not reported**) or
that this vehicle does not have the capability (**Not supported**). A card whose reading
is switched off shows **Data off**. The row stays so you can switch it off in advance.

Hiding a card also stops Hisingen asking the vehicle for the data behind it: the
provider request is gated on the same setting. Switching the card back on resumes the
fetch. An install that predates this pane reads its existing feature toggles once as a
starting layout, so a card that was already off does not reappear.

**Tabs of your own.** *New tab* in the same pane creates a tab, names it and gives it an
icon; *Add Cards…* places any card that stands on its own on it, from any of the shipped
tabs. Cards are drawn by the same views the shipped tabs use, so the charging card
behaves the same whether it is on Now or on a tab you built. Switching a card off on one
of your tabs hides it there only; its own tab keeps it, and a card switched off on its own
tab can still be placed on one of yours. Cards that own a tab's own state
(the Log charts and the Car section bars) stay on the tab that gives them that state. If
one is already on a tab of your own, that tab names it and says where it lives rather
than dropping it silently.

The pane returns to the tab you were arranging, and a hidden tab carries an eye-slash
mark in the strip. Any of Now, Plan, Log and Car can be hidden from the tab bar.
Settings is always there: it is where the list is managed.

**Tab order.** The tab bar draws your tabs in your order, not the order they were
built in. Drag a tab along the strip in **Settings → Tabs & Cards**, or use Move to
First, Move Left and Move Right from its context menu or from the arrows beside the
selected tab's name, so a tab you just created can sit first. Hidden tabs keep their
place, so showing one again puts it back where it was, and *Restore Tab Order* returns
the shipped order without touching the cards on each tab.

### Panel size & content density

The menu bar dropdown adapts to how you use it. In
**Settings → General → Panel Size** you can pick one of five presets:
Compact, Standard, Large (tall), Wide, and Grand (wide & tall). **Custom Size**
enables independent width and height sliders. On Wide and Grand panels, mid-size
cards flow two per row and the vehicle render grows to use the extra room.

**Content Density** changes type size and spacing independently of the window size:
Compact tightens both so more content fits before scrolling, and Relaxed enlarges
both. It is a layout setting, not a zoom, so a text size chosen in System Settings
still applies on top of it. The right-click menu on the status icon offers both
settings for quick switching, every change applies live to an open panel, and
the panel never grows taller than the screen it opens on. The floating charging
panel follows the same density choice.

### Units

Units are selectable in **Settings → General**. Choosing miles as the distance
unit pre-selects the matching North American defaults for the other units, and
each can still be overridden individually.

Hisingen supports:

* kilometers / miles
* Celsius (°C) / Fahrenheit (°F)
* kilopascals (kPa) / PSI
* liters / US gallons / Imperial gallons
* L/100 km / US MPG / Imperial MPG / km/L
* kWh/100 km / kWh/100 mi / mi/kWh

### Languages

Hisingen currently includes:

* English
* Swedish
* German
* Norwegian (Bokmål)
* Danish
* Dutch
* French
* Spanish
* Italian
* Finnish
* Portuguese
* Polish
* Simplified Chinese
* Korean

You can also let Hisingen follow the system language automatically.

## Your data

Everything Hisingen keeps lives on your Mac, in a local SQLite database plus the macOS Keychain
for credentials.

* **Exports.** Charging sessions, detected trips and the Monthly Mileage Report export to CSV.
  The Log tab's export menu also offers an **XLSX Workbook** beside the CSV entries, with real
  numeric cells and a summary sheet, and **GPX Tracks** for trips. A trip with no recorded
  position produces no track, and a trip with one recorded end keeps that single point. The menu
  also offers a **Full Backup (JSON)**, and Settings can export your settings (see
  [Make it yours](#make-it-yours)).
* **Mileage log.** The Log tab's export menu makes a CSV with one row per business trip: dates,
  places, reason, distance, odometer readings and the amount at your rate. **Add Trip** records a
  drive Hisingen missed, and **Details** adds places and a reason to one it found. Addresses are
  looked up with Apple only when you ask. Check what your tax authority requires before you file.
* **Polestar Journey Log.** **Import Journey Log…** reads the CSV the in-car app exports. Imported
  trips replace the parts of detected trips they cover. The importer has not been tried on a real
  export yet, so check the totals before you accept.
* **Automatic backup.** Choose a folder under **Settings → Backup** and Hisingen copies the
  database there every week. It keeps the last four copies and one a month for a year. The copies
  include vehicle identifiers and saved places, and erasing history does not remove them.
* **Vehicle report.** The report menu on the Car tab offers **Copy Vehicle Report**, which
  puts the whole report on the clipboard, and **Share Vehicle Report…**, which shares it as a
  PDF through the share sheet. Both follow Screenshot Privacy: with privacy on, the VIN is
  masked and the registration and parking location are left out, and the shared file's name
  never carries the VIN either way. **Export Vehicle Report…** saves the same report as
  plain text.
* **Handover pack.** **Car → Export Handover Pack…** writes a folder for a sale or trade: a
  summary, charging and trip CSVs without locations, and a checklist of steps in the
  manufacturer app or car. Identifiers are off by default. Select **Include VIN and
  registration** in the save panel to include them. Screenshot privacy overrides this choice.
* **Erase.** **Settings → Privacy & Data → Erase This Vehicle’s Local Data** and **Erase All Local Vehicle Data**
  remove history, snapshots, activity and cached car artwork from memory, disk and SQLite.
  Recording stays paused for the affected vehicles until the cleanup finishes, so queued writes
  cannot bring erased data back. Erasing one vehicle keeps account credentials. Erasing all
  vehicles also removes saved vehicle and home charging credentials. If Keychain blocks a
  deletion, the vehicle data is already gone. Allow Keychain access and repeat **Erase All
  Local Vehicle Data** before reconnecting. This also erases any data added since the first attempt.
* **Sign out keeps you on another registered car.** Signing out an account with more than one
  car signs out only the active car. The car leaves Garage & Fleet, keeps the same local-history
  rules, and the next car becomes active while the account stays signed in. Settings → Accounts →
  Garage & Fleet lists the car under Signed Out Vehicles with Bring Back; its nickname and theme
  survive, while its snapshot, command receipts and charging baseline are cleared. The same
  confirmation offers Sign Out Entire Account… if you want to remove the whole account. A charger
  paired to the signed-out car is unpaired, so Home Charging does not report a hidden vehicle.
  Links, old notifications and Shortcuts naming the car do not bring it back on their own.
* **Signing out the last car** removes that account's credentials; if another brand is connected,
  Hisingen resumes its stored car instead of showing the login screen. With no other car
  registered, it returns to the login screen and closes Settings.
* **Sign out stays signed out.** Signing out an account clears its email, portal IDs, Volvo
  custom app, VIN and Keychain items, and the memory cache. An explicit per-brand flag stops
  Hisingen from signing back in on relaunch from built-in developer credentials plus a lingering
  server-side grant. Saving credentials or signing in again lifts it. A cancelled or failed
  sign-in keeps your previous session.
* **Damaged or old data.** If a database migration fails, Hisingen keeps the legacy snapshots,
  charging baselines and command receipts and rolls back the partial write before retrying.

## Privacy

Hisingen doesn't operate a vehicle-data backend.

Your Mac communicates directly with the services needed for the features you use.

In practical terms:

|                                  |                                                           |
| -------------------------------- | --------------------------------------------------------- |
| **Hisingen account required**    | No                                                        |
| **Hisingen vehicle-data server** | No                                                        |
| **Analytics**                    | No                                                        |
| **Advertising**                  | No                                                        |
| **Credentials**                  | Stored using macOS Keychain where persistence is required |
| **Vehicle cache**                | Stored locally                                            |
| **Current vehicle coordinates**  | Not stored in the normal persistent vehicle-state cache   |
| **Vehicle weather**              | Rounded coordinates are sent to Open-Meteo. On by default |
| **Charger and price services**   | Your charger's vendor, Tibber, Perific, Elpriset just nu.se and Electricity Maps are contacted only after you set each one up. [The hosts and what each receives](home-charging.md#privacy-and-data) |
| **Calendar events**              | Read locally from calendars you select; events you ask for are written back; never sent anywhere |
| **Reminders**                    | Written locally through macOS Reminders when you ask Hisingen to; never sent anywhere |
| **Map integration**              | Uses Apple services where applicable                      |
| **Update checks**                | Uses Hisingen's signed Sparkle update feed                |

Your vehicle account, VIN, location and remote-control access are sensitive information, so Hisingen treats them accordingly.

For the full breakdown, see [Privacy](security/privacy.md), [Data retention](data-retention.md) and [Security](security/overview.md).
