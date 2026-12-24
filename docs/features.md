# Feature guide

This guide explains every feature in the macOS app, where to find it and what it needs. Most screenshots use sample data. Those from a live installation have identifiers, account labels and precise locations masked. A switch that is on looks grey in some of them, with its knob to the right. What you see depends on the car, region, account and connected services.

[Vehicle status](#vehicle-status) · [Remote commands](#remote-commands) · [Planning a departure](#planning-a-departure) · [Charging and prices](#charging-and-prices) · [Home chargers](#home-chargers) · [Automations](#automations) · [History](#history) · [Trips and mileage](#trips-and-mileage) · [Reports](#reports) · [Notifications](#notifications) · [macOS integration](#macos-integration) · [Appearance](#appearance) · [Data and privacy](#data-and-privacy) · [Accounts and updates](#accounts-and-updates)

For a list of every single card, see the [card and settings reference](card-reference.md).

## Before you start

- **Remote commands are off** until you turn on each group under **Settings → Data & Controls**. Polestar also needs a separate authorization.
- **A missing reading shows as unknown.** Hisingen does not turn it into "closed", "locked" or zero.
- **The Mac has to be awake** for automations, alerts and automatic charging. Schedules stored in the car, in a charger or in Home Assistant run without it.

After you connect a car, a short setup lets you choose which features to start with.

<img src="../assets/screenshots/guide/first-setup.png" width="460" loading="lazy" alt="First setup after connecting a Polestar 2, with a choice of starting features">

## Vehicle status

### Battery, fuel and range

**Now** shows charge or fuel, estimated range, charging power and time remaining. Plug-in hybrids show combined range, and petrol cars show fuel and distance to empty.

<img src="../assets/screenshots/now.png" width="560" loading="lazy" alt="Now tab for a sample Polestar 2 at 72% battery with estimated range, weather, locks, climate and charging">

<details>
<summary>Charging in dark mode, plug-in hybrid and petrol</summary>

<img src="../assets/screenshots/now-charging-dark.png" width="560" loading="lazy" alt="Now tab in dark mode while the car charges and the cabin heats">

<img src="../assets/screenshots/tour/now-volvo-hybrid.png" width="560" loading="lazy" alt="Volvo plug-in hybrid with battery and combined estimated range">

<img src="../assets/screenshots/tour/now-volvo-combustion.png" width="560" loading="lazy" alt="Petrol Volvo with fuel level and distance to empty">

</details>

### Reading age and offline data

Each group of readings keeps its own report time. Select the time under the car's name to open **Reading Freshness**. When the provider cannot be reached, Hisingen shows the last readings and says how old they are.

<img src="../assets/screenshots/tour/now-offline.png" width="560" loading="lazy" alt="Now tab offline, showing the last saved readings and their age">

### Doors, windows, tyres and warnings

**Car** maps open doors, windows, the tailgate and the charge lid on a diagram. It lists tyre pressures or warnings, and fluid, lighting and service warnings. The **Service Schedule** card estimates the next service date from how far you drive.

<img src="../assets/screenshots/tour/car-openings-and-tyres.png" width="560" loading="lazy" alt="Diagram of doors and openings with tyre status">

### Parking location and weather

**Parking Location** shows the last position the car reported, with an address and a link to Apple Maps. It is not live tracking. **Vehicle Weather** adds the forecast at the car, outdoor air quality, and warnings before a departure when roads may be icy.

<img src="../assets/screenshots/tour/car-parking.png" width="560" loading="lazy" alt="Last reported parking location for a sample car">

<img src="../assets/screenshots/3.0.3/weather-icy-roads.png" width="342" loading="lazy" alt="Weather readout warning that roads may be icy before departure">

Both are on by default. Address lookup sends coordinates to Apple, and weather sends rounded coordinates to Open-Meteo.

### Battery health and diagnostics

**Battery Health** estimates remaining capacity from full-charge range and charging sessions. It is a calculation, not a measurement from the car, and shows its confidence. **Battery Diagnostics** lists what the car itself reports.

<img src="../assets/screenshots/tour/car-battery-diagnostics.png" width="560" loading="lazy" alt="Battery diagnostics for a sample car">

### Specifications, software and capabilities

**Car** also holds the car's identity, specifications, software status, service information and warranty. **Vehicle Capabilities** lists what the provider says this exact car supports.

<details>
<summary>Specifications, software and service, capabilities</summary>

<img src="../assets/screenshots/tour/car-specs.png" width="560" loading="lazy" alt="Powertrain and specifications">

<img src="../assets/screenshots/tour/car-software-and-service.png" width="560" loading="lazy" alt="Vehicle software and service status">

<img src="../assets/screenshots/tour/car-capabilities.png" width="560" loading="lazy" alt="Capabilities reported for the vehicle">

</details>

### Several cars

Keep Polestar and Volvo cars in one garage, each with its own history, nickname and theme. Switch from the header, with a shortcut or in **Settings → Vehicles**.

<img src="../assets/screenshots/tour/settings-garage.png" width="560" loading="lazy" alt="Garage and Fleet settings with sample cars">

**Settings → Automations** sends one command to all cars or a saved group. **Review** lists who gets it and why others are left out, and only the reviewed cars are sent to. Each car's result stays listed after you switch cars.

With the Polestar Developer Portal, **Settings → Accounts** shows today's calls by car and cause and previews what another refresh cadence would ask for.

[All readings by brand](vehicle-features.md)

## Remote commands

### Locks, climate, windows and lights

Lock or unlock, start or stop cabin climate, and honk or flash the lights. Compatible Polestars add windows, tailgate and air cleaning. Compatible Volvos add engine start and stop. Riskier commands such as unlock can ask for Touch ID or your Mac password.

<img src="../assets/screenshots/tour/car-controls.png" width="560" loading="lazy" alt="Remote controls for locks, windows and locating the car">

<img src="../assets/screenshots/tour/plan-comfort.png" width="560" loading="lazy" alt="Climate and air cleaning controls">

### Command status, Retry and Undo

History reports the service's answer time and the time until a reading showed the effect separately. Commands the car cannot prove are left out of the confirmation rate.

Hisingen says when a command is pending and when the car confirms it. **Retry** appears only when the command is known not to have run. **Undo** is offered for 30 seconds on commands that can be reversed.

<img src="../assets/screenshots/tour/plan-command-status.png" width="560" loading="lazy" alt="Status of a sent vehicle command">

### Routines

A routine runs several commands in order. It checks every step before it sends the first, and a step can wait for the car to confirm the one before it. Create one under **Plan → Routines**.

<img src="../assets/screenshots/tour/plan-routine-editor.png" width="380" loading="lazy" alt="Routine editor with an ordered list of commands">

### Turning commands on

Choose command groups under **Settings → Data & Controls**. For Polestar, also choose **Authorize Remote Commands** under **Settings → Connections**.

<img src="../assets/screenshots/tour/settings-remote-commands.png" width="560" loading="lazy" alt="Switches for each group of remote commands">

[Every command by brand and what it needs](remote-controls.md)

## Planning a departure

### Departure check

**Plan** compares the expected end of charging with your next departure on a 24-hour ruler. Select the time to try another one. The preview sends nothing to the car.

<img src="../assets/screenshots/plan.png" width="560" loading="lazy" alt="Plan tab with a departure timeline and schedules">

### Vehicle timers

Set charging windows and climate timers that are stored in the car, including repeating days. **Add to Calendar** puts a schedule in a calendar you choose.

<img src="../assets/screenshots/tour/schedule-editor.png" width="380" loading="lazy" alt="Editor for a vehicle schedule">

### Charge limit, current and saved locations

Set the battery target and charging current, charge now, or return to the schedule. Compatible Polestars can save places with their own current limit and minimum charge.

<img src="../assets/screenshots/tour/plan-charging.png" width="560" loading="lazy" alt="Charge limit and current limit controls">

<img src="../assets/screenshots/tour/car-charge-locations.png" width="560" loading="lazy" alt="Saved charge locations with their own limits">

### Calendar preconditioning

Start cabin climate a set number of minutes before events in the calendars you choose. Events are read on your Mac and sent nowhere.

<img src="../assets/screenshots/tour/settings-calendar.png" width="560" loading="lazy" alt="Calendar preconditioning settings">

## Charging and prices

### Charging Planner

The planner finds the cheapest window that reaches your target and shows it on the price curve. **Compare charging times** weighs lowest cost, most solar, charging now and the plan your household cap allows, with finish times and any missing prices. With **Auto-Start Charging in the Window** on, Hisingen starts and stops the charge while the Mac is awake.

<img src="../assets/screenshots/tour/plan-price-planner.png" width="560" loading="lazy" alt="Charging Planner with an hourly price curve and the cheapest window">

### Ready By, minimum charge and split windows

These rules are under **Settings → Electricity → Charging Planner**:

- **Ready By** finishes charging before a set time each day. If no cheap window ends in time, charging starts as late as it can.
- **Minimum Charge** charges at once, at any price, while the battery is below a level you set.
- **Split Charging** uses up to three separate cheap windows when that costs less than one long one.
- A household cap can come before Ready By, power-peak fees can be counted, and a warning can tell you the last start that still makes it. See [Prices, tariffs and planner in detail](home-charging.md#the-charging-planner).

<img src="../assets/screenshots/guide/planner-rules.png" width="560" loading="lazy" alt="Planner rules: Ready By at 07:00, a 30% minimum charge and split charging">

### Electricity prices

| Source | Where | What you need |
| --- | --- | --- |
| Swedish spot prices | SE1 to SE4 | Your price zone and contract markup |
| ENTSO-E spot prices | Supported European zones | Your own free token |
| Tibber | Any Tibber home | Your Tibber token |
| Fixed or night rate | Any country | The rate from your contract |

<img src="../assets/screenshots/tour/settings-electricity.png" width="560" loading="lazy" alt="Electricity settings with country, contract and rate">

<img src="../assets/screenshots/guide/european-prices.png" width="560" loading="lazy" alt="European spot price settings with a price zone and an ENTSO-E token field">

<img src="../assets/screenshots/tour/tibber-pricing.png" width="560" loading="lazy" alt="Tibber home connected as the price source">

For ENTSO-E zones, **Taxes and fees** under the saved key adds markup, energy tax, grid fee and VAT per kWh to the European planner card. Each part is listed, and a grid fee marked as including VAT gets none added. Price alerts and recorded session costs still use the bare market price.

### Grid tariffs and demand peaks

**Grid Tariff** adds your grid company's transfer fee to prices and session costs. Presets exist for some companies in Sweden, Norway, Denmark and the Netherlands, and you can enter your own.

**Monthly Demand Peaks** ranks the month's three busiest hours from a Tibber or Perific meter. The estimated household cap keeps planned charging out of hours that would push the house above it. It does not limit the charger itself.

**Import tariff file…** takes new grid rates without an app update. The rates apply from the file's start date, earlier days keep the old ones, and a file that fails any check changes nothing. The file is JSON, at most 64 KB, with rates in hundredths of the currency per kWh:

```json
{"formatVersion": 1, "region": "sweden", "validFrom": "2027-01-01",
 "peakOrePerKwh": 80, "offPeakOrePerKwh": 30, "peakMonths": [1, 2, 3, 11, 12],
 "peakStartHour": 6, "peakEndHour": 22, "peakWeekdaysOnly": true, "fixedKrPerYear": 6000}
```

`capacityPeak` and `extraPeriods` are optional. Hisingen downloads no tariff files itself.

A custom tariff can add rates for chosen months, hours, weekdays or weekends and holidays. They are read in the order listed and win over the high-load window.

A changed or removed power-peak fee applies from the day you choose; the earlier rule stays listed for the days before it.

<img src="../assets/screenshots/live/settings/grid-tariff.png" width="544" loading="lazy" alt="Grid tariff settings">

<img src="../assets/screenshots/guide/demand-peaks.png" width="560" loading="lazy" alt="Monthly demand peaks with the three busiest hours and an 8 kW household cap">

### Idle and overstay fees

Add the fee a charger or location bills after charging ends, with a grace period. Matching sessions show it on a separate line.

<img src="../assets/screenshots/guide/idle-fees.png" width="560" loading="lazy" alt="An overstay rule for a sample garage with a 30-minute grace period">

### Solar forecast

With Vehicle Weather on, the planner draws solar radiation for today and tomorrow. Enter your panel size, tilt and direction to also see estimated output.

<img src="../assets/screenshots/guide/solar-forecast.png" width="440" loading="lazy" alt="Solar forecast with hourly bars and estimated panel output">

<img src="../assets/screenshots/guide/solar-panels.png" width="560" loading="lazy" alt="Solar panel settings with size, tilt and direction">

[Prices, tariffs and planner in detail](home-charging.md#electricity-prices-and-the-charging-planner)

## Home chargers

### Pair a charger

Sign in to NexBlue, Easee or Zaptec under **Settings → Connections → Home Charging**, or connect through Home Assistant.

<img src="../assets/screenshots/tour/easee-pairing.png" width="560" loading="lazy" alt="Pairing an Easee charger">

<details>
<summary>Zaptec and Home Assistant</summary>

<img src="../assets/screenshots/tour/zaptec-pairing.png" width="560" loading="lazy" alt="Pairing a Zaptec charger">

<img src="../assets/screenshots/tour/home-assistant-setup.png" width="560" loading="lazy" alt="Connecting to Home Assistant">

</details>

### See and control the charger

The charger card shows wall power, delivered energy and an estimated finish. **Charge Now** and **Pause** go to the charger, and Hisingen waits for its reading to confirm them. Finished sessions are imported with the energy the charger measured.

<img src="../assets/screenshots/tour/easee-charging.png" width="560" loading="lazy" alt="Easee charger card while charging">

### Charge while the Mac sleeps

| Method | How it works |
| --- | --- |
| NexBlue timer | Saves a one-time overnight timer on the charger |
| Easee night hours | Stores a start, an end and a highest current on the charger, every night |
| Home Assistant plan | Runs a target and deadline in the Hisingen component |

<img src="../assets/screenshots/guide/easee-night-hours.png" width="420" loading="lazy" alt="Easee night schedule from 23:00 to 06:00 at 16 A">

<img src="../assets/screenshots/tour/home-assistant-plan.png" width="560" loading="lazy" alt="Charging plan run by Home Assistant">

Easee night hours have not been tried on a real charger yet.

### Charge from spare solar power

The Home Assistant component can raise and lower the charging current to follow what the house would export. You set it up in Home Assistant, and the Mac app has no control for it. It has not been tried on a real charger yet. [Set up solar charging](home-charging.md#charge-from-spare-solar-power)

### House meter

Connect a Perific meter to see what the whole house draws and how much of it is the car. It is read only.

<img src="../assets/screenshots/live/settings/house-meter.png" width="544" loading="lazy" alt="House meter settings with grid draw and per-phase current">

[Home charging guide](home-charging.md)

## Automations

**Settings → Automations** runs actions with nobody at the Mac. Everything is empty until you add it.

| Type | Runs when |
| --- | --- |
| Scheduled actions | A time is reached on the days you choose |
| Arrival and departure | The car reaches or leaves a saved charge location or a named place |
| Battery, cable and price triggers | The battery crosses a level, the cable goes in or out, or the price crosses a value |
| Send to every vehicle | You send one command to every car on the account |
| Recurring report | A week or month ends |

A battery, cable or price trigger can also require a place, a plugged cable, a battery level or cold weather. When a reading is missing or too old the rule does nothing and says why.

Triggers can also start when charging starts or stops, or when the car is unlocked. Instead of a command, a rule can notify you, run a Shortcut by name or send a webhook with only the rule, the kind of start and the time; each of these runs at most once in five minutes. Rules may set a charge target or charging current only after you allow it.

Schedules, places and triggers can run a saved routine instead of one command. Commands that need your approval, such as unlock, cannot be automated.

<img src="../assets/screenshots/guide/automations.png" width="560" loading="lazy" alt="Automation settings with a weekday climate schedule, a departure trigger and battery and cable triggers">

[Automation rules](automation.md)

## History

**Log** uses readings stored on this Mac. **Timeline** lists each day's drives, charges and events, **Trends** holds the charts, and **Reports** the reports, budget, lease and year in review. Pick a period, filter by category, or press **⌘F** to search.

<img src="../assets/screenshots/log.png" width="560" loading="lazy" alt="Log tab with an overview of the selected period">

<img src="../assets/screenshots/guide/log-search.png" width="520" loading="lazy" alt="Search results in the log for a charging session and a trip">

### Charging sessions and costs

Open a session to see its charging curve, energy, cost and where the figures come from. Add a public charge by hand with **Add Session**. Costs are grouped by month, place and home or public charging. Attach a receipt to a session, or export a home charging statement for an expense claim.

<img src="../assets/screenshots/tour/log-sessions.png" width="560" loading="lazy" alt="List of charging sessions">

<img src="../assets/screenshots/tour/log-costs.png" width="560" loading="lazy" alt="Charging costs by month and location">

### Trends

Follow consumption, distance, battery health, tyre pressure and cabin readings over time. Petrol and hybrid cars can log fuel fill-ups. Drives you repeat are listed as routes, and a map shows where the car stopped.

<img src="../assets/screenshots/tour/log-driving-trends.png" width="560" loading="lazy" alt="Driving and consumption trends">

<details>
<summary>Battery health, tyres, cabin and fuel</summary>

<img src="../assets/screenshots/tour/log-battery-health.png" width="560" loading="lazy" alt="Estimated battery health over time">

<img src="../assets/screenshots/tour/log-tyres.png" width="560" loading="lazy" alt="Tyre pressure history">

<img src="../assets/screenshots/tour/log-cabin.png" width="560" loading="lazy" alt="Cabin temperature and air quality history">

<img src="../assets/screenshots/tour/log-fuel.png" width="560" loading="lazy" alt="Fuel fill-ups and economy">

</details>

### Warnings and commands

The warning timeline shows when each warning appeared and cleared. The command log keeps every remote command and its result.

<img src="../assets/screenshots/tour/log-warning-timeline.png" width="560" loading="lazy" alt="Timeline of vehicle warnings">

<img src="../assets/screenshots/tour/log-commands.png" width="560" loading="lazy" alt="History of remote commands and their results">

## Trips and mileage

### Detected trips

Hisingen infers trips from the odometer and other readings. Mark each one **Business** or **Private** for the monthly mileage report, or let a trip rule do it by day, hour or place. Name a place once and every trip that starts or ends there shows it.

<img src="../assets/screenshots/tour/log-trips.png" width="560" loading="lazy" alt="Detected trips marked as business or private">

### Split or join trips

**Split or Join…** on a detected trip cuts it at one of its recorded readings, or joins it with the trip before or after it. A joined trip shows any stretch with no trip recorded; odometer movement there is shown and not added to the distance. Notes and classifications follow, and the same sheet undoes the correction.

### Undo a removal

After you remove a logged trip, fill-up, maintenance entry, named place or import, the Log offers **Undo** until you dismiss it, remove something else or quit. Erasing history or locations discards it.

### Repeated routes

Under the trip list, **Repeated routes** compares journeys that start and end within 300 m of each other, run the same way and differ by at most 15 % in length. Three trips make a route. Each shows the trip count, the usual distance and time, and how many trips had a temperature or energy figure.

### Named places

**Name Start Place…** and **Name End Place…** in a trip's menu give that spot a name. Trips and the mileage log read it wherever they start or end inside its radius, unless you typed an address for that trip. **Named Places…** in the Log export menu renames, resizes and removes places.

### Add or complete a trip

**Add Trip…** in the Log menu records a drive Hisingen missed. **Details** on a detected trip adds places, a reason, odometer readings, and tolls and parking. A trip can be split in two or joined with the one before.

<img src="../assets/screenshots/guide/trip-entry.png" width="420" loading="lazy" alt="Form for adding a business trip">

### Mileage log

**Mileage Log…** in the same menu exports one row per business trip with dates, places, reason, distance and the amount at your rate. Check what your tax authority requires before you file.

**Use an official rate** fills the rate field with a published tax-free rate for the month you export. Nothing changes your stored rate until you choose one, and CSV files you already saved keep their figures. Where a rate drops after a yearly distance, the log applies the first rate to every trip.

| Country | Period | Rate | Source, read 2026-12-23 |
|---|---|---|---|
| Sweden, own car | 2025 and 2026 | 2.50 SEK/km | [Skatteverket](https://www.skatteverket.se/privat/skatter/beloppochprocent/2026.4.1522bf3f19aea8075ba21.html) |
| Sweden, electric company car | 2025 and 2026 | 0.95 SEK/km | [Skatteverket](https://www.skatteverket.se/privat/skatter/beloppochprocent/2025.4.262c54c219391f2e96342eb.html) |
| Norway | 2026 | 3.50 NOK/km | [Skatteetaten](https://www.skatteetaten.no/en/rates/car-allowance-distance-based-allowance/) |
| Denmark | 2026 and 2027 | 3.94 and 4.13 DKK/km to 20,000 km, then 2.28 and 2.44 | [Skattestyrelsen](https://skat.dk/en-us/businesses/employees-and-pay/transport-allowance/taxable-and-tax-free-transport-allowance) |
| Finland | 2026 and 2027 | 0.55 and 0.58 EUR/km | [Vero 2026](https://www.vero.fi/en/About-us/newsroom/news/uutiset/2025/tax-exempt-allowances-in-2026-for-business-travel/), [Vero 2027](https://www.vero.fi/en/About-us/newsroom/news/uutiset/2026/tax-exempt-allowances-in-2027-for-business-travel/) |
| United Kingdom | 6 April 2025 to 5 April 2027 | 45p then 55p a mile to 10,000 miles, then 25p | [GOV.UK](https://www.gov.uk/government/publications/rates-and-allowances-travel-mileage-and-fuel-allowances/travel-mileage-and-fuel-rates-and-allowances) |

Before export it lists business trips without a reason, overlapping trips and places where the odometer does not carry on from the previous trip. **Open Trip** goes to the entry, **Accept as Is** records that the finding is expected, and exporting with findings left open asks first.

<img src="../assets/screenshots/guide/mileage-log.png" width="460" loading="lazy" alt="Mileage log export with a rate per distance">

### Polestar Journey Log

**Import Trips…** reads the CSV exported from the car, or one from another logbook app, and sets each row against the inferred trips before anything is stored. Leave out the rows you do not want; a file whose dates read both ways asks which comes first. **Imported Files…** removes the trips of one import. It has not been tried on a real export from the car yet, so check the rows before you accept.

## Combine history from two Macs

Export a database backup on the other Mac, then choose **Combine from Another Mac…** under Database Backup. The preview counts what would be added and lists differences. This Mac's entry stays when both edited the same thing, a cost typed on either Mac replaces an estimate, and differing trip notes are joined. A charge recorded by both Macs stays once. Monthly totals of months already aged out are not added together. Settings and accounts are not combined.

## Reports

### Period report

See distance, energy, trip costs, maintenance, insurance and depreciation for a week or month. Add your own maintenance entries and purchase figures.

<img src="../assets/screenshots/guide/period-report.png" width="560" loading="lazy" alt="Monthly period report for a sample car">

To have every finished report saved as a PDF, turn on **Recurring Report** in Settings and choose a folder.

### Budget, lease and petrol

**Budget and Lease** in Reports shows where you stand and where the pace leads. Its **Edit** menu sets a monthly charging budget, the distance your lease allows and public charging plans. The budget and the plans count all your cars. Open **Compare with a petrol car** on the same card to enter a petrol car's use and price.

### Ownership records

Under the period report you can keep a lease allowance, seasonal tyre sets with rotation reminders, warranty limits and dated mileage rates. A second claim for a month exports only corrections.

The same place offers business suggestions from your saved places (off until you turn it on), a service visit PDF without location or VIN, energy per trip from the car's counter or an imported Journey Log, and how far saved range estimates were off. Trip rules from **Log Setup…** run first, so a suggestion only covers trips no rule has classified.

### Compare periods or cars

Press **⌥⌘C** in the report to put two date ranges or two cars side by side.

<img src="../assets/screenshots/guide/report-comparison.png" width="560" loading="lazy" alt="Two periods compared side by side">

### Exports

| Export | Where |
| --- | --- |
| Charging, trips and a home charging statement as PDF, CSV or an XLSX workbook, GPX tracks, full JSON backup | **Log → Export…** |
| Vehicle report as text or PDF, handover pack for a sale | **Car**, report menu |
| Factory passport as CSV | **Car**, Factory Build & Identity |

[What each export contains](using-hisingen.md#your-data)

## Notifications

Choose alerts for charging, low battery, tyres, warnings, an unlocked car, rain with open windows, service and electricity prices. Pick a ready-made set, or decide for each alert whether it shows on the Mac, plays a sound, goes to your phone and arrives during quiet hours. Set quiet hours to the minute and for the days you want, pause everything for an hour, and mute a car. A condition alerts once until it recovers; repeats are combined into an open incident.

<img src="../assets/screenshots/tour/settings-notifications.png" width="560" loading="lazy" alt="Notification settings">

### Phone alerts

Send the same alerts to your phone through ntfy or the Home Assistant app. This is off by default, and the text passes through the service you choose. Each service can be set to receive only a generic lock screen message.

<img src="../assets/screenshots/guide/phone-alerts.png" width="560" loading="lazy" alt="Phone alerts set up with ntfy">

### Reminders

Service, tyre and low-battery cards offer **Add Reminder**, which writes to Apple Reminders.

## macOS integration

### Menu bar and floating panel

The menu bar can show charge, range, charging time, power or lock state. The optional floating panel stays above other windows while the car charges.

<img src="../assets/screenshots/tour/mini-panel.png" width="200" loading="lazy" alt="Floating charging panel">

### Widget and Control Center

The desktop widget shows charge, range, charging and the next departure for a car you pick. On macOS 26 or later you can add vehicle buttons to Control Center. Both open Hisingen to confirm before a command is sent.

<img src="../assets/screenshots/guide/widget.png" width="361" loading="lazy" alt="Desktop widget for a sample Polestar 2 at 72% while charging">

### Keyboard

**⌘K** opens the command palette. **⌘1** to **⌘9** switch tabs and **⌘R** refreshes. Global shortcuts work in other apps once macOS grants Accessibility permission, and you can change them.

<img src="../assets/screenshots/guide/command-palette.png" width="460" loading="lazy" alt="Command palette with tabs and vehicle commands">

<img src="../assets/screenshots/guide/hotkeys.png" width="560" loading="lazy" alt="Settings for global keyboard shortcuts">

### Shortcuts, links and command line

| Tool | Use it for |
| --- | --- |
| Apple Shortcuts | Actions for status, charging, climate, locks, the home charger and prices |
| Spotlight | Find a car by nickname and see its charge. Finding trips is optional and off by default |
| Focus filter | Change car or mute alerts with a Focus |
| `hisingen://` links | Open views or send commands from other tools, always with a confirmation |
| `hisingen cli` | List cars and send commands from a terminal |

[Shortcuts and links](automation.md) · [Command line](remote-controls.md#command-line)

### Permissions

**Settings → Privacy & Data** shows which macOS permissions Hisingen has and what each one is for.

<img src="../assets/screenshots/guide/permissions.png" width="560" loading="lazy" alt="Status of macOS permissions">

## Appearance

### Themes

Pick one of nine themes or create your own with light and dark backgrounds. Text contrast is corrected for you. Themes can differ per brand and car.

<img src="../assets/screenshots/create-theme.png" width="400" loading="lazy" alt="Theme editor with accent and background colours">

<img src="../assets/screenshots/tour/settings-appearance.png" width="560" loading="lazy" alt="Appearance settings with themes and panel size">

### Tabs, cards and saved layouts

Reorder or hide tabs and cards, or build your own tab. If you hide the last card that shows a reading that a report or alert uses, Hisingen asks whether to keep reading it. Save an arrangement as a layout and switch back to it later.

<img src="../assets/screenshots/tour/settings-tabs.png" width="560" loading="lazy" alt="Tabs and Cards settings">

### Quick controls, units and language

Choose which controls sit under the car on **Now**, the panel size and density, units, and one of 15 languages.

<img src="../assets/screenshots/tour/now-limits.png" width="560" loading="lazy" alt="Now tab with charge limit and current limit as quick controls">

<img src="../assets/screenshots/tour/settings-general.png" width="560" loading="lazy" alt="General settings with units, menu bar and language">

[Customisation in detail](using-hisingen.md)

## Data and privacy

### Privacy controls

History stays in a local database and credentials in the macOS Keychain. **Screenshot Privacy Mode** hides the VIN, registration and locations. You can erase one car's data or everything.

<img src="../assets/screenshots/tour/settings-privacy.png" width="560" loading="lazy" alt="Privacy settings">

<img src="../assets/screenshots/tour/settings-data.png" width="560" loading="lazy" alt="Local storage, retention and export settings">

### Automatic backup

Pick a folder under **Settings → Privacy & Data** and Hisingen saves a copy of the database there every week. It keeps the last four and one a month for a year. The copies include vehicle identifiers and saved places.

<img src="../assets/screenshots/guide/automatic-backup.png" width="560" loading="lazy" alt="Automatic weekly backup settings">

Restoring a backup first shows what it holds and what it would replace.

Right-click the menu bar icon and open **Exceptions** to see warnings, stalled charging plans and stale readings across your cars.

[Privacy policy](../PRIVACY.md) · [Data retention](data-retention.md)

## Accounts and updates

Sign in with a Polestar account, the read-only Polestar Developer Portal or Volvo ID. Updates come from a signed feed, and you choose how often to check.

<img src="../assets/screenshots/tour/sign-in-polestar.png" width="560" loading="lazy" alt="Polestar sign-in">

<img src="../assets/screenshots/tour/sign-in-volvo.png" width="560" loading="lazy" alt="Volvo ID sign-in">

<img src="../assets/screenshots/tour/settings-updates.png" width="560" loading="lazy" alt="Update settings">

[Installation and account setup](install.md) · [Help](help.md)
