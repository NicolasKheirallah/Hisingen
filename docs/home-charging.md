# Home charging

Hisingen can show your home charger beside your car, start and pause a charge, keep charging history with the energy the charger measured, and work out what each charge cost. You can connect a charger through its vendor account or through Home Assistant. Electricity prices, the grid tariff and a house meter are separate and optional.

- [What works where](#what-works-where)
- [Choose a connection](#choose-a-connection)
- Chargers: [NexBlue](#connect-nexblue-directly) · [Easee and Zaptec](#connect-easee-or-zaptec-directly) · [Home Assistant](#connect-through-home-assistant) · [A second or shared charger](#a-second-or-shared-charger)
- Daily use: [The charging card](#what-the-charging-card-shows) · [Commands](#charger-commands-and-what-done-means) · [Plans](#plans) · [Sessions and history](#sessions-and-history)
- Electricity: [Tibber](#connect-tibber) · [House meter](#connect-a-perific-house-meter) · [Prices and the Charging Planner](#electricity-prices-and-the-charging-planner) · [Grid tariff](#grid-tariff) · [Solar](#solar-charging-advice)
- Alerts and fees: [Idle and overstay fees](#idle-and-overstay-fees) · [Price alerts](#price-alerts)
- [Privacy and data](#privacy-and-data) · [Troubleshooting](#troubleshooting) · [Uninstall](#uninstall)

For pictures of each card, see the [product tour](product-tour.md#home-charging).

## What works where

Hisingen sets no country limit on chargers. Prices, the planner and the grid tariff depend on the market you pick.

| Part | Where it works | Where the data comes from |
|---|---|---|
| NexBlue, Easee and Zaptec, paired directly | Any country the vendor serves your account in | The vendor's cloud |
| Home Assistant | Any charger Home Assistant supports. NexBlue, Easee and Zaptec are found automatically; you map others by hand | Your Home Assistant |
| Tibber prices | Any Tibber home | Tibber |
| Swedish spot prices | Price zones SE1 to SE4 | [Elpriset just nu.se](https://www.elprisetjustnu.se/) |
| European spot prices | NO1 to NO5, DK1, DK2, FI, DE-LU, FR, NL, BE, AT, EE, LV, LT, PL, CZ, SK, HU, SI, HR, RO, BG, GR, CH, ES and PT | ENTSO-E Transparency Platform, with your own free token |
| Octopus Agile prices | The 14 Great Britain regions, A to P | Octopus Energy's public rates, no account |
| evcc status, read only | An evcc on your network, its first charging point | Your evcc |
| Charging Planner | Sweden, a European zone with an ENTSO-E token, or any country with Tibber connected and chosen as the supplier | One of the price sources above |
| Automatic rate and price alerts | Sweden, or any country with Tibber connected and chosen as the supplier | Swedish spot prices or Tibber |
| Grid tariff | Presets for Sweden, Norway, Denmark, Germany and the Netherlands, plus custom tariffs | The app's presets or your invoice |
| Live grid carbon | The Swedish and European zones above | Electricity Maps, with your own free token |
| Perific house meter | Any country the Perific app serves your account in | Perific's cloud |
| Idle and overstay fees | Any charger that records a car staying plugged in after the charge | The charger's session record |

Without Tibber or Swedish spot prices, type your rate and an optional night tariff in **Settings → Electricity**.

## Choose a connection

| | Direct (NexBlue, Easee, Zaptec) | Home Assistant |
|---|---|---|
| You need | The vendor account you use in its app | Home Assistant on your network and a long-lived access token |
| Status, **Charge now** and **Pause** | Yes | Yes |
| Session import | Yes | Yes |
| Plans that keep running while the Mac sleeps | No | Yes, with the Hisingen component installed |
| Other charger brands | No | Yes, mapped by hand |

Session import writes nothing until you turn on **Store charging history**, which is off by default. A direct charger's first import covers about 30 days.

## Connect NexBlue directly

1. Open **Settings → Connections → Home Charging** and choose **NexBlue** under **Charger connection**.
2. Enter your myNexBlue email and password and select **Sign in and find chargers**.
3. Select the charger and the vehicle. Choose a saved charge location if you use one, and mark the charger as shared if other cars charge there.
4. Select **Pair charger**.

Hisingen uses the password once and stores NexBlue's refresh token in the macOS Keychain.

### Start and end reasons

Open an imported NexBlue session in **Log** to see how it **Started** (at the charger, remotely, by schedule, on plug-in) and **Ended** (cable unplugged, charge complete, held by load balancing). A power loss or an emergency stop carries a warning. **Remotely** means the command came through the NexBlue cloud. Easee and Zaptec sessions have no such rows, because neither vendor documents a reason on its session records.

### Cheapest overnight charge

With the country set to Sweden, **Cheapest overnight charge** on the charger card finds the cheapest window of one to eight hours between 18:00 and 07:00 for your price zone. **Save timer** writes it to the charger as a one-time timer, and the charger runs it without the Mac.

You need the owner account, the charger's normal scheduling mode, a free schedule slot and no other active timer. The car's own charging schedule and charge limit still apply. To change or delete a timer, open **Plan → Charger Schedule**.

### Import earlier sessions

**Import earlier sessions** in the Home Charging settings covers up to one year at a time, both dates included. You get the sessions NexBlue still holds for your account. Importing the same dates twice does not create duplicates.

## Connect Easee or Zaptec directly

1. Open **Settings → Connections → Home Charging** and choose **Easee** or **Zaptec** under **Charger connection**.
2. Enter the email and password you use in the vendor's app and select **Sign in and find chargers**. Use the owner account; the vendor may refuse control to a guest or installer account.
3. Select the charger and the vehicle, and set the charge location and sharing if they apply.
4. Select **Pair charger**.

The two vendors behave differently in a few ways:

- **Stored login:** Easee issues a refresh token, so Hisingen keeps the token and not the password. Easee may end that session after a long period without use, and you then sign in again. Zaptec has no refresh token, so Hisingen stores the account and password in the macOS Keychain.
- **Charge now:** on Zaptec this resumes a pause or overrides a schedule. A charger that is not paused has nothing to resume, and the card shows Zaptec's refusal.
- **Pause:** on Easee this sets the charger's dynamic current to 0. The card shows the car as plugged in and held until you select **Charge now**.
- **Updates:** Easee sends live updates. Zaptec is read once a minute, and every ten seconds while a command waits.

**Sign out** deletes the stored login from this Mac. It does not end the session at the vendor.

### Easee night schedule

With Easee paired directly, open **Plan → Charger Schedule** to set a start, an end and the highest current. The charger stores the schedule and follows it on its own. Hisingen leaves a schedule made in the Easee app alone.

### Easee Equalizer

If you have an Equalizer, open **Settings → Connections → House Meter**, expand **Easee Equalizer**, select the meter and choose **Use this meter**. Hisingen reads grid import and export every 30 seconds. Easee keeps managing the load.

### Zaptec installation current

**Installation current** on the charger card changes the current limit for every charger at the site. You need owner access and manual mode. Review the site and the current, choose **Apply**, and confirm the shared limit per phase. Allow 15 minutes between changes.

## Connect through Home Assistant

You need:

- Home Assistant reachable from the Mac.
- A charger integration in Home Assistant. A charger you map by hand needs a charging-state sensor, a power sensor, a session-energy sensor and a charging switch.
- A long-lived access token, created in your Home Assistant profile under **Security**. A token from an administrator lets Hisingen find Easee and Zaptec chargers and read the serial number. A non-administrator token finds NexBlue only, by its entity names.
- For plans, the [Hisingen component](#install-the-home-assistant-component).
- Optionally, the Tibber integration for price-aware plans, and a battery sensor for plans that target a percentage.

Then pair the charger:

1. Open **Settings → Connections → Home Charging** and choose **Home Assistant**.
2. Enter the address, for example `http://homeassistant.local:8123`. Include any reverse-proxy path, such as `https://ha.example.org/hass`. Use HTTPS for remote access. For an `http` address you must turn on **Send the token without encryption**.
3. Paste the access token and choose **Connect and find chargers**. Allow local network access if macOS asks.
4. Pick the charger, or choose **Map by hand** and set the entities.
5. Pick the vehicle. Sessions and plans belong to that car.
6. Optionally choose the saved charge location, mark the charger as shared, and set the network fee per kWh.
7. Choose **Pair charger**.

If Hisingen lists a charger without a switch, it did not recognise the charger's status values and cannot confirm a command. Map the switch by hand.

### Check and repair the mapping

While you choose entities, and later under **Check entity mapping** in the Home Charging settings, Hisingen reports for each entity:

- a unit it cannot read (power needs W or kW, energy Wh or kWh, current A, the battery %);
- a charging status it does not recognise, or a value that is not a number;
- an entity that is unavailable, or has not reported for ten minutes (battery: thirty);
- an id Home Assistant no longer has.

When an id is gone, Hisingen compares the name, class and unit it saw while the entity was mapped. It offers the new id only when exactly one entity fits, and you choose **Save mapping** yourself.

The check only reads. It asks Home Assistant for states, its list of actions and a harmless template that only an administrator may run. An administrator may control every entity. For any other token Home Assistant cannot say whether it may control the charger without sending a command, and the check says so instead of testing it.

### Install the Home Assistant component

Plans run inside Home Assistant, so they continue while the Mac sleeps or Hisingen is closed. Status, commands and history work without the component.

1. Get the files:
   - **With [HACS](https://hacs.xyz):** open the HACS menu, choose **Custom repositories**, add `https://github.com/NicolasKheirallah/Hisingen` with the type **Integration**, and download **Hisingen Home Charging**. The versions listed are those of the Mac app, because both share a repository.
   - **By hand:** copy `custom_components/hisingen_home_charging` into `config/custom_components/` in Home Assistant.
2. Add this line to `configuration.yaml`:

   ```yaml
   hisingen_home_charging:
   ```

3. Restart Home Assistant.

The component adds actions under **Developer tools → Actions**, described there and in [`services.yaml`](../custom_components/hisingen_home_charging/services.yaml), and a plan sensor for each paired charger.

### Charge from spare solar power

The component can adjust the charger's current so the car takes power the house would otherwise export. It runs in Home Assistant, and you set it up there; Hisingen has no control for it. This has not been tried on a physical charger yet.

Pair the charger first, then run this action once under **Developer tools → Actions**:

```yaml
action: hisingen_home_charging.start_solar_charging
data:
  charger_id: EH123456            # the charger's id in Hisingen's plan sensor
  grid_power: sensor.house_power  # above zero is import, below zero is export
  limiter:
    type: easee
    target: EH123456              # the Easee charger id
  phases: 3
  maximum_current: 16
```

The setup survives a restart. Run `stop_solar_charging` with the same `charger_id` to end it.

| Setting | Default | What it does |
|---|---|---|
| `grid_export` | None | A separate export sensor, for a meter whose power sensor never goes below zero |
| `phases` | 3 | How many phases the car charges on. One phase needs about 1.4 kW to start, three need about 4.1 kW |
| `minimum_current`, `maximum_current` | 6 A, 16 A | The range the current moves in. Set the maximum to what your charger normally allows |
| `reserve_w` | 100 W | Power left for the house |
| `start_after_s` | 120 s | How long the surplus must last before charging starts |
| `stop_after_s` | 300 s | How long to hold the minimum current, partly on grid power, before pausing |

Before you turn it on:

- The car charges only from the surplus while this is active, apart from the few minutes at minimum current. A car plugged in at night is paused after `stop_after_s`.
- A plan takes priority. Solar charging restores the maximum current and waits until the plan ends.
- A meter that has not reported for five minutes counts as no surplus.
- If Home Assistant stops, the charger keeps the last limit it was given. Stop solar charging first, or reset the limit in the charger's app.
- Easee uses the temporary limit of the [Easee integration](https://github.com/nordicopen/easee_hass), which the charger drops when the cable comes out. Other chargers need a mapped charging switch and a `number` entity for a temporary current limit (`type: number`, `target: number.…`). Ask the maker whether that limit may be written often, because some chargers store it in memory that wears out.

`sensor.hisingen_home_charging_solar_<charger>` shows the current state, the surplus in watts and the current limit, and who has the charger, the last requested current and when the meter last reported.

Hisingen shows the same on the charger card and in the settings while solar charging is on. It reads only: there is no start, stop or current control for solar in the app. The values are marked as old when the sensor has not reported for five minutes, the connection is down or the sensor has disappeared, for example after Home Assistant restarted without the component. While the limit is below the maximum, the app explains how to lift it.

**Rehearse a failure** asks the component what a silent meter, a Home Assistant restart or an unavailable charger would leave behind overnight, and whether a lowered limit might remain. It is worked out on a copy of the controller's state and sends nothing to the charger. It is also available as the action `hisingen_home_charging.rehearse_solar_failure`.

## A second or shared charger

Faults the charger reports are listed in the settings, grouped by charger and by the phases that carried current in the last reading before the fault. Chargers that report no phases show **Phase unknown**. Only faults seen while Hisingen was running are listed, for up to a year, and forgetting a charger removes its faults.

Hisingen remembers the hours you save to an Easee night schedule or a NexBlue timer and compares them with what the charger holds. It reports other hours, a switched-off timer or a charger clock that differs from the home's, and writes nothing until you choose **Restore Saved Hours** and confirm. **Keep Charger Hours** accepts what the charger has. A timer that cannot be read is shown as unverified. A NexBlue charger's timezone is changed in myNexBlue.

When the Charging Planner's device is a Home Assistant charger with Auto-Start on, **Send Plan to Home Assistant** hands over the planner's current times. Home Assistant follows exactly those times and stops the charger after the last one, even if prices change. The minimum level is shown back but not enforced by the component, because the times already include it. The plan is cancelled again if Home Assistant does not report the same times, deadline and minimum. While it runs, the Mac sends no start or stop for that car. It needs component 1.3 or later.

Under **Inverter and home battery** you can choose one Home Assistant power sensor each for measured generation, grid export and battery discharge. The sensor must report W or kW and count that direction as positive. A negative value is shown as flowing the other way, and a reading older than five minutes is marked as old. The three are never derived from each other, and they are read only.

To pair another charger, choose **Add another charger** in the Home Charging settings. There is no fixed number. One charger holds the live connection and the others are read every five minutes, one after another. Each has its own vehicle, location and plan.

One charger at a time is marked **Live connection**. The other is read every few minutes and shows the age of its reading. The charging card follows the car: it shows the charger paired to that vehicle, and its commands go to that charger.

Turn on **Other cars also use this charger** for a shared charger. Hisingen then records a charger session for your car only when the car's own charging overlaps it.

## What the charging card shows

A paired charger adds a section to the car's charging card with the wall power, the energy delivered in this session, the estimated cost when a price is known, and the age of the reading. The actions are **Charge now** and **Pause**, plus **Resume** and **Edit plan** when you use plans.

The car's state and the charger's state stay separate. If the car reports charging while the charger reports that it is connected and delivering nothing, the card shows both.

A reading older than ten minutes is labelled as last known.

**Charger details** at the foot of the card lists what the charger reports about the supply. Charging uses the lowest of the current limit, the cable rating and the circuit fuse, and the car or load balancing can ask for less.

| Value | NexBlue | Easee | Zaptec |
|---|---|---|---|
| Voltage and current per phase | Yes | By terminal, as Easee names them | Yes |
| Cable rating | Yes | Yes | Yes |
| Circuit fuse | Yes | No | No |
| Phase mode | Yes | Yes | Phases in use |
| Connection to the cloud | Yes | Wi-Fi or mobile | Yes |

A charger connected through Home Assistant has no **Charger details**.

**Waiting for available power** means a load balancer is holding the charger back. Hisingen reports what the charger says and never changes a load balancer's settings.

## Charger commands and what "done" means

When the vendor or Home Assistant accepts a command, that means it was received. Hisingen keeps the action pending until the charger sends a reading, taken after the command, that shows the result.

- **Charge now** is confirmed when the charger is charging, waiting for the load balancer or waiting for the car. If it is enabled and draws no power, the card says the car is not taking power.
- **Pause** is confirmed when the charger reports that it has stopped, finished or is waiting on a delayed start.

If no such reading arrives within two and a half minutes, the card says the charger did not confirm. A rejected command shows the reason the service gave.

## Plans

Plans need Home Assistant and the [Hisingen component](#install-the-home-assistant-component). Open **Edit plan** on the charging card and set a deadline and one of two targets:

- **Add energy:** kWh measured at the charger, so charging losses are included.
- **Reach a percentage:** read from a battery sensor in Home Assistant. The sensor must have updated within the last 30 minutes.

The preview shows the chosen window, the average price, the estimated cost and the expected finish. It warns you when the target is unlikely at the charging rate measured in recent sessions.

| Action | Effect |
|---|---|
| **Pause** | Holds the plan until you resume or edit it, including across a Home Assistant restart |
| **Charge now** | Ignores the plan's windows until the target is reached |
| **Cancel** | Ends the plan and leaves the charger as it is |

Plans use Tibber prices from Home Assistant unless you choose another [price source](#other-price-sources). Without prices, charging starts at once so the deadline can still be met, and the plan carries a warning. If prices are missing for part of the period, those intervals are estimated at the average known price and the plan says so.

### Other price sources

Open **Price source for plans** in the Home Charging settings. This needs version 1.2 or later of the component; Hisingen refuses to plan with an older one, which would fall back to Tibber without saying so.

- **Price sensor:** a sensor with a unit such as `SEK/kWh`, `öre/kWh` or `EUR/MWh` and a timestamp with a time zone offset on every price, in a `raw_today`, `raw_tomorrow`, `prices_today`, `prices_tomorrow`, `prices` or `data` attribute. A list of bare numbers is not read.
- **Fixed time bands:** a start, an end and a price per kWh for parts of the day, on quarter hours, in the home's local time. A band may run past midnight. In the night the clocks move, the skipped hour is not priced and the repeated hour is priced twice.

Prices may be negative. The currency must be the one Home Assistant is set to; nothing is converted between currencies. The choice applies to the next plan you start.

The car's charge limit is the ceiling. If the car stops at its own limit before the target, the plan ends and says so. While a plan runs, the [Charging Planner](#electricity-prices-and-the-charging-planner) on the Mac sends no commands for that car.

The editor lists anything it can see that may compete with the plan: a charging schedule in the car, optimised charging, a NexBlue delayed start, and Home Assistant automations that use the charger's switch. It cannot see NexBlue EcoPilot directly.

### Plan status

The sensor `sensor.hisingen_home_charging_plan_<charger>` reports one of these states:

| State | Meaning |
|---|---|
| `idle` | No plan |
| `scheduled` | A window is chosen and has not started |
| `charging` | The plan is charging now |
| `waiting_for_power` | The charger is connected and not delivering |
| `delayed` | The charger is holding a start delay |
| `holding` | You paused the plan |
| `override` | **Charge now** is running |
| `complete` | The target was reached |
| `unlikely` | The target cannot be met by the deadline at the measured rate |
| `attention` | The charger reported a state the plan cannot act on |
| `cancelled`, `expired` | The plan ended without reaching the target |

## Sessions and history

With **Store charging history** on, finished charger sessions join the car's charging history in **Log**. The charger's energy appears as **Charger Energy**, and **Charger Cost** appears when it differs from the car's estimate. CSV exports and the handover pack include both.

Home Assistant keeps ten days of history by default. The Hisingen component records each session as it ends, so sessions that finish while the Mac is off are not lost to that limit. A session that Hisingen cannot tie to a vehicle is kept unassigned and reported.

An AC session that added at least 15 battery percentage points also shows **Estimated AC Efficiency**, which compares the charger's energy with the battery's gain. The difference can include battery heating and other vehicle systems.

While you charge, the card can estimate the cost so far and compare it with charging as soon as you plugged in. It marks the cost as partial if it missed readings or prices.

Costs in different currencies are never added together.

### Sessions without a car

On a shared charger, or when two cars charge at once, Hisingen may be unable to tell which car a session belongs to. **Settings → Connections → Home Charging** lists these sessions with the cars that reported charging at the same time. Choose the car, or **Guest** to keep the session out of every car's history.

If the chosen car already recorded the same charge, the charger's figures are added to that entry, so the energy is counted once. Importing again keeps your choice. **Undo** puts the session back in the list.

## Connect Tibber

Tibber supplies prices for charging sessions and the Charging Planner. It works with every charger connection, or with none.

1. Create a personal access token at [developer.tibber.com](https://developer.tibber.com).
2. Open **Settings → Connections → Electricity Supplier**, paste the token and select **Connect and find homes**.
3. Choose the home and select **Use this home**.

Tibber's price includes energy, taxes and Tibber's markup. It leaves out your grid company's fee, which you add through the [grid tariff](#grid-tariff) or the charger's **Network fee**. A session with detailed energy readings is priced per interval. A session with only a total is priced at the average over its duration. A missing price is shown as missing.

If Tibber cannot be reached, sessions still import at the rate in your electricity settings, and Settings says why.

Charging Trends in **Log** uses Tibber's hourly readings to show the car's share of the house load. A home with a production meter also gets a **House Production** row.

### Live house power

A Tibber Pulse or Watty adds the current house load to the charging card, and production while the home is producing. **House Meter** on the card lists current and voltage per phase, energy imported since midnight and, when Tibber knows the main fuse, how much capacity each phase has left. Without a reader, Settings says **No Pulse paired**.

### Grid prices from Tibber

Tibber's Data API reports what the grid company and the state bill per kWh. Connect it and Hisingen uses that figure instead of the [grid tariff](#grid-tariff), for planning and for session costs. A fee set on a paired charger still wins, and hours Tibber has no figure for use the tariff. It needs the personal access token above as well.

Create your own client:

1. Sign in with your Tibber account at [data-api.tibber.com/clients/manage](https://data-api.tibber.com/clients/manage/) and create a client.
2. **Name:** `Hisingen`.
3. **Redirect URI:** `http://localhost:8976/tibber/callback`, spelled exactly like that. Hisingen runs on your computer, so the sign-in comes back to it directly and no web page is involved.

4. **Scopes:** `openid profile email offline_access data-api-user-read data-api-homes-read data-api-prices-read`. Add `data-api-chargers-read`, `data-api-vehicles-read` or `data-api-meters-read` only for data you will read. Changing scopes means signing in again.
5. Copy the `clientId` and `clientSecret`. The secret is shown once. Store it in a password manager, and never commit it, paste it into an issue or chat, or build it into the app.
6. In Hisingen, open **Settings → Connections → Electricity Supplier**, enter the Client ID and secret under **Grid Prices From Tibber** and select **Sign in with Tibber**.

| Setting | Value |
| --- | --- |
| Flow | Authorization code with PKCE (`S256`). The token request also needs the client secret: without it Tibber answered `invalid_client` in a test on 2026-12-23. |
| Authorize | `https://thewall.tibber.com/connect/authorize` |
| Token | `https://thewall.tibber.com/connect/token` |
| Lifetimes | Access token about 1 hour. Refresh token about 30 days, and may work only once, so store the new one. |
| Requests | Send a `User-Agent` such as `Hisingen/3.1`. On `429`, wait as long as `Retry-After` says. |

Source: Tibber's [auth](https://data-api.tibber.com/docs/auth/), [client management](https://data-api.tibber.com/docs/managing-clients/) and [scopes](https://data-api.tibber.com/docs/scopes/) pages, read 2026-12-23. The client management page itself was not opened.

## Connect a Perific house meter

A Perific (formerly Enegic) monitor on the electricity meter shows what the whole house draws. Hisingen only reads it and never changes its load balancing. You do not need a paired charger.

Open **Settings → Connections → House Meter** and sign in with the account from the Perific app. If the account has several meters, pick one. Hisingen stores a token that lasts a year, and not the password.

The charging card then shows the house load and, while the car charges, how it divides between the car and the rest of the house. **House Meter** lists voltage and current per phase and the energy imported and exported today.

About the figures:

- Power is calculated from current and voltage, so it can read slightly above what your electricity bill records.
- A reading older than three minutes is shown as last known, and the car's share is left out.
- The meter sees the grid connection only, so it does not show solar production.
- History begins on the day the monitor was registered.
- With both Tibber and Perific connected, Perific supplies the live house figures. Tibber supplies the hourly history and, with a Pulse, production.

Perific has no public interface. Hisingen uses the service behind the Perific app, which Perific can change without notice. If it stops working, the meter is shown as unreachable and the rest of the app is unaffected.

## Solar charging advice

The Charging Planner can tell you when spare solar power is enough to charge. It gives advice and sends no commands. For automatic control, see [Charge from spare solar power](#charge-from-spare-solar-power).

1. Turn on Vehicle Weather and enter your solar array in the full Charging Planner.
2. Pair the charger with a saved charge location, and choose that location for the solar forecast.
3. Connect a Tibber Pulse or a Perific meter for the same home.

Advice appears when the car is at that location and Hisingen has a recent battery reading, the car's charge limit, live export and a current forecast. Perific's export figure is approximate. The forecast estimates panel output only, so household use can still take up a predicted surplus.

## Electricity prices and the Charging Planner

Set your country in **Settings → Electricity**.

**In Sweden**, the automatic rate is the spot price for your zone plus your supplier's markup, with optional tax, grid fee and VAT. Choose a 15-minute or an hourly contract. The supplier list only names your contract; enter the markup from your own agreement. Spot prices exclude taxes and grid fees.

**Elsewhere**, type a rate and an optional night tariff, or connect Tibber. If you have an ENTSO-E token, save it in the same settings and choose your price zone. The planner can then use day-ahead prices for that zone. They are market prices before taxes and grid fees, and your typed rate still applies to costs. [How to request an ENTSO-E token](https://transparencyplatform.zendesk.com/hc/en-us/articles/12845911031188-How-to-get-security-token)

**In Great Britain**, choose your Octopus Agile region in the same price zone list and press **Use Octopus Agile prices**. The letter ends the tariff code on your bill, such as `E-1R-AGILE-24-10-01-C`. The rates include VAT and leave out the standing charge.

**With evcc**, enter its local address in **Settings → Connections → House Meter** to see its first charging point. Hisingen only reads it. Keep either evcc or Hisingen's auto-start in control of charging, not both.

Changing the markup reprices earlier sessions that have a stored market price. Other sessions keep their saved cost or your fixed rate.

### The Charging Planner

The planner shows the price curve and the cheapest window to reach your charge target. These rules are optional:

- **Ready By:** charging finishes before this time each day, even if no cheap window ends in time.
- **Minimum charge:** below this level the car charges at once, at any price.
- **Split Charging:** up to three windows of at least an hour each, when that costs less than one long window.
- **When the Cap and Ready By Conflict:** shown once a household cap is set. Ready By comes first by default. With the cap first, the planner charges only inside the cap, also below the minimum charge, and shows the energy that will be missing and the earliest time the whole charge fits.
- **Last Start Warning:** one notification shortly before the last start that still reaches the charge limit by Ready By, using the power measured in recent home charging or else the charger power in Settings. It repeats only when the time or limit changes materially, and changes nothing on the car.

**Power-peak fees.** A custom [grid tariff](#grid-tariff) can name a monthly fee per kW and the number of highest days averaged. The planner adds what a window would raise that fee by to its energy cost, using this month's meter hours and your usual load. It needs at least three readings for every hour of the day, and applies only while the paired car is at home.

**Changing the device.** With Auto-Start on, a new choice under **Planner Controls** waits until no window is running and the new device has sent a current reading. If it has its own timer, or ten minutes pass, you choose to keep the old device or switch anyway. If this Mac sleeps past the end of a window, no new start is sent until the car reports that it stopped or you confirm that you checked.

Under **Ready By**, **Different times by weekday** lets a weekday use another time or have no departure. The day you leave decides, also when charging starts the evening before.

**Plan a trip** in the full planner card replaces Ready By for one departure within the day before it. A higher charge limit, if you choose one, is sent to the car then and your usual limit is put back after the departure or when you cancel. **Below-zero Prices** does the same while the total price is negative; it needs Tibber prices and your network fee, since other sources are not a total price. A limit you change yourself is left alone.

**Back-test the planner** replays the last 90 days of recorded sessions. Each one is compared with the cheapest window among the prices published when it started (tomorrow's from 13:00), with your Ready By time or 07:00 as the departure and your configured charger power. It uses spot prices without fees or VAT, counts the sessions it cannot compare, and writes nothing.

**Departure times from your trips** suggests a time for each weekday with at least three morning departures (04:00 to 12:00) in the last eight weeks, and lists them. Accepting one sets that weekday's Ready By. **Cold Mornings** prefers a window that ends within an hour of departure when the forecast air temperature at the car is at or below freezing; it says nothing about battery temperature, which is not measured. **Winter storage** lowers the car's charge limit until you end it and pauses your minimum charge; your usual limit is then put back unless you changed it. Mac automations that set a charge limit are separate rules, so turn those off yourself for the storage period.

**Save window in the car** (in the full planner card, for cars that take a charging timer) writes a single planned window to the car's charging timer so it applies while this Mac sleeps. The car repeats its timer every day. Hisingen counts it as saved only when a later reading shows the same hours, sends your previous timer back after the window when this Mac is awake, and leaves the timer alone if you changed it. Split plans cannot be saved. When tomorrow's prices arrive before the window has started, Hisingen sends the new hours once, unless you changed the timer. Check how your car's software treats the timer before relying on it.

**Plan Results** explains a shortfall with what was observed in time order, and lists possible causes apart from it.

**Auto-Start Charging in the Window** runs on this Mac. Hisingen asks the car to start charging when the window opens and resume its own schedule when the window closes. The car may continue charging. Check the charger’s power reading to confirm whether charging stopped. It is off by default. The commands go only to the car the plan was made for, or to its charger if you choose one. With ENTSO-E prices, you confirm auto-start again if you change the price zone.

> [!IMPORTANT]
> The planner runs on your Mac and cannot wake it. If the Mac is asleep when a window opens or closes, no command is sent. For charging that does not depend on the Mac, use a [plan](#plans) or a schedule stored on the charger.

**Planner Controls** decides which device gets the commands. **Car** is the default. If a direct NexBlue, Easee or Zaptec charger, or a charger in Home Assistant, is paired with this car alone, you can choose it instead. This also works for a car that Hisingen can only read. Hisingen sends each command to the device you chose and never tries the other one. A window that is already running ends on the device that started it.

If the charger does not confirm a start, Hisingen says so and sends nothing more for that window. Check the car or the charger before you start it by hand.

**Plan Results** lists recent plans with the target, the charge level the car reported afterwards, and what happened in each window. A window can be missed because the Mac was asleep, Hisingen was not running, the car was not plugged in, or prices or readings were missing. Missed windows are never run later. When the car sends no reading after the charge, the result is unknown.

A separate switch keeps the Mac awake from the time a window is known until it ends. It is off by default, needs auto-start, and can keep a MacBook awake for most of the day.

### Demand peaks

Some Swedish grid companies charge for your busiest hours of the month. Under the grid tariff, choose how your company ranks them: any hours, one hour per day, or with hours from 22:00 to 06:00 counted at half. Hisingen then lists the month's three highest hours from Tibber or Perific readings. Match the rule to your contract. [Energimarknadsinspektionen explains demand charges (in Swedish)](https://ei.se/konsument/anvand-el-smartare/elnatsavtal-med-effektavgift/fragor-och-svar-om-effektavgifter).

The optional household cap keeps the planner from suggesting hours in which the charger and your usual load would together exceed it. It needs readings from at least three of the past 14 days for an hour, and leaves out hours with less. The cap changes the planner's windows, including automatic ones. It does not change the charger's settings.

### Planning helpers in the planner card

The full planner card has these under the departure suggestions. None of them sends a command by itself.

- **Charging speed at your chargers:** the power measured in recent home sessions for 0-50%, 50-80% and 80-100%. With three or more sessions in a band the plan uses it, weighted over the levels still to charge; with fewer, or when the two latest sessions differ more than 30% from the earlier ones, it uses the configured power. Times are compared for your battery size.
- **Round trip:** enter the outward and return distances and a reserve. The figure comes from the middle of your recorded trips' consumption (at least ten), otherwise from the car's reported range and rounded up to 5%. Route, elevation and weather are not included. **Fill from my calendar** reads the next week's events and uses the first one that states exactly one distance, such as `120 km`; the return is assumed to be as long. Nothing changes until you press **Save trip**.
- **Two cars on one supply:** a simulation of a supply limit shared by two cars on separate plugs, or one plug where the cable is moved by hand. It is not fuse protection.
- **Solar and storage trial:** the next 24 hours with and without solar and a home battery, using your reserve, import limit and household load. It assumes 90% battery efficiency and is read only.
- **Price outlook:** an estimate for the day after the last published prices, from the same hours of up to seven earlier days, without taxes or fees. It needs five complete days and shows the average error of earlier estimates.

History → Charging shows **Charging losses**: charger energy against battery energy for sessions where both cover the same charge. Losses above 35%, shared charger sessions and missing intervals are left out, and figures based on battery level are listed as estimates.

## Grid tariff

The grid tariff is what your grid company charges per kWh on top of the electricity price. Hisingen adds it to charger sessions, the Charging Planner and house-load costs. The default is no grid fee.

Open **Settings → Electricity → Grid Tariff**, choose the country and pick a tariff. Enter rates as they appear on your invoice, with VAT: öre in Sweden, øre in Norway and Denmark, cent in Germany and the Netherlands. High-load hours follow the grid company's time zone, so travelling does not move them.

| Tariff | Country | Rate per kWh, VAT included |
|---|---|---|
| No grid fee | Any | Nothing is added |
| Flat fee | Any | One rate at all hours |
| Custom time-of-use | Any | Your high-load and other rates, with hours, months and a weekdays-only switch |
| Vattenfall single tariff (E4) | Sweden | 44.5 öre at all hours |
| Vattenfall time tariff (T4) | Sweden | 76.5 öre on weekdays 06:00 to 22:00 from November to March, otherwise 30.5 öre |
| Ellevio fuse tariff | Sweden | 26 öre at all hours in 2026, 27.2 öre from 1 January 2027 |
| Göteborg Energi, house | Sweden | 23 öre in 2026 and 24.5 öre in 2027, plus 49 and 53 kr per kW of the month's three highest hourly peaks on different days |
| Göteborg Energi, apartment | Sweden | 37.5 öre in 2026 and 41 öre in 2027 |
| Elvia day and night tariff | Norway | 46.40 øre on weekdays 06:00 to 22:00, otherwise 31.40 øre |
| Radius Elnet C-tariff | Denmark | 121 øre from 17:00 to 21:00, October to March, otherwise 24 øre |
| German Netzentgelte template | Germany | 10.5 cent at all hours, a reference figure to replace with your own |
| Liander capacity tariff | Netherlands | No fee per kWh; the cost is a fixed yearly fee |

Göteborg Energi's figures include VAT and leave out energy tax, and cover main fuses up to 63 A. Source: [Göteborg Energi's price page](https://www.goteborgenergi.se/privat/elnat/elnatspriser), read 2026-12-23. Its optional time-differentiated tariff is not a preset.

Presets are 2026 prices unless the table says otherwise. Grid companies change them each January, and the card tells you when a preset's year has passed. Check the figures against your invoice.

For the Swedish presets, pick your main fuse to set the fixed fee. Fixed fees are shown for reference and are not part of any per-kWh cost. Swedish public holidays do not count as high-load; other countries follow the weekday rule alone.

With Tibber connected, the card also:

- offers the country Tibber has on record for your home;
- warns you when your grid company differs from the preset's;
- compares the Vattenfall single and time tariffs using your own recent hourly readings. A tariff change is binding for at least a year, so look at a full year first.

Moving a tariff to another country clears its rates, because they are in the old currency.

## Idle and overstay fees

Some chargers and locations bill you when a car stays plugged in after charging. Add a rule for a charger or a location in **Settings → Electricity → Idle and Overstay Fees**: a grace period, a fee, a currency, and whether the fee is per hour or per minute. Take the figures from the location's price list.

A session shows **Idle and Overstay Fee** when the paired charger recorded it running past the end of the charge. The fee is a separate line and is not added to the energy cost.

## Price alerts

**Settings → Notifications → Price Threshold Alert** notifies you when the price you pay rises above a level you set. It appears when the electricity rate is **Automatic**, which needs Swedish spot prices or Tibber.

Enter the **Price level** per kWh and a **Quiet period**. The alert posts once when the current or next hour crosses the level, and then stays silent for the quiet period. If you change supplier or currency, check the level again.

## Privacy and data

Hisingen contacts a service only after you set it up, and connects to it directly. There is no Hisingen server.

| Service | Host | What is sent |
|---|---|---|
| Home Assistant | The address you entered | Your access token, charger reads, commands and plans |
| NexBlue | `api.nexblue.com` | Your account and password once, then the refresh token, reads and commands |
| Easee | `api.easee.com` | Your account and password once, then the refresh token, reads, commands and Equalizer reads |
| Easee live updates | `streams.easee.com` | An access token and the charger's serial number |
| Zaptec | `api.zaptec.com` | Your account and password at each sign-in, then reads and commands |
| Tibber | `api.tibber.com` | Your token, with price and consumption requests for your home |
| Perific | `api.enegic.com` | Your account and password once, then the token and meter reads |
| Swedish spot prices | `www.elprisetjustnu.se` | The zone and the date, without an account |
| European spot prices | `web-api.tp.entsoe.eu` | Your token, the zone and the dates |
| Live grid carbon | `api.electricitymap.org` | Your token and the zone |

Logins and tokens are stored in the macOS Keychain. They are not written to settings archives, exports, logs or error messages. Signing out, disconnecting or removing a service deletes its credentials from the Mac.

**Remove Connection and Token** deletes everything Home Charging holds: pairings, plans, charger logins, the Tibber connection, the grid tariff and the house meter. The Electricity Maps and ENTSO-E tokens have their own **Remove** buttons. Recorded charging history stays until you erase it under **Settings → Privacy & Data**. See [Data retention](data-retention.md#home-charging-and-electricity-services).

## Troubleshooting

| Symptom | What to check |
|---|---|
| Home Assistant rejects the token | It was deleted or has expired. Create a new one |
| Home Assistant is unreachable | The address, the local network permission in **System Settings → Privacy & Security**, and whether Home Assistant opens in a browser on the same Mac |
| No charger found in Home Assistant | The charger's integration is loaded and the token belongs to an administrator. Otherwise map the entities by hand |
| No serial number shown | The Home Assistant token does not belong to an administrator. The charger still works |
| The plan editor says the component is missing | Install the [component](#install-the-home-assistant-component), add its line to `configuration.yaml` and restart |
| A plan does not start | Read the [plan status](#plan-status) sensor |
| A percentage plan is refused | The battery sensor in Home Assistant has not updated in the last 30 minutes |
| Sessions are missing | **Store charging history** is on, the right vehicle is paired, and for a shared charger the car's own charging overlapped. Then choose **Import sessions now** |
| An Easee import stops early | Easee allows ten session requests an hour. Try again later |

## Uninstall

1. In the Home Charging settings, choose **Remove Connection and Token**. This also unpairs every charger.
2. If you installed the component, remove `hisingen_home_charging:` from `configuration.yaml` and delete `custom_components/hisingen_home_charging`.
3. Restart Home Assistant. To remove stored plans as well, delete `hisingen_home_charging` from its `.storage` folder.

## For developers

- [Home charging architecture](architecture/home-charging.md)
- [Chargers and prices API](api/chargers-and-prices.md)
- [Home charging hardware checks](testing/home-charging-checks.md)
