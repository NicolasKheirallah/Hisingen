# Vehicle support and readings

[Supported models](#vehicle-support) · [Vehicle readings](#vehicle-readings) · [Remote controls](remote-controls.md) · [Documentation](README.md)

## Polestar and Volvo

|                         | Polestar                                | Volvo                                                                |
| ----------------------- | --------------------------------------- | -------------------------------------------------------------------- |
| **Setup**               | Sign in with your Polestar account      | Sign in with your Volvo ID, ready out of the box (own developer application optional) |
| **Battery EVs**         | Yes                                     | Yes                                                                  |
| **Fuel readings on plug-in hybrids and combustion cars** | Electric readings only | Where the API reports fuel data |
| **Multiple vehicles**   | Yes                                     | Yes                                                                  |
| **Vehicle location**    | Where available                         | Where available                                                      |
| **Remote controls**     | Experimental and vehicle-dependent      | API and vehicle-dependent                                            |
| **Vehicle images**      | Multiple exterior views where available | Volvo-provided imagery where available                               |

### Polestar

Polestar ID connects through the same vehicle services as the Polestar app. The separate
Developer Portal connection provides read-only telemetry. [Polestar setup](install.md#polestar-setup)

### Volvo

Volvo provides official developer APIs. Sign in with Volvo ID using the credentials Hisingen
supplies, or connect your own Volvo Cars Developer application. [Volvo setup](install.md#volvo-setup)

## Vehicle support

Hisingen recognises the vehicle families below. Feature availability still depends on the
model year, region, software and what the provider reports.

### Recognized Polestar models

* Polestar 1
* Polestar 2
* Polestar 3
* Polestar 4
* Polestar 5
* Polestar 6

Hisingen can identify the Polestar 1 and uses reported capabilities for available telemetry
and controls. The Polestar integration's powertrain readings cover its electric side.

### Recognized Volvo models

* XC40
* EX40
* C40
* EC40
* XC60
* XC90
* S60
* S90
* V60
* V90
* EX30
* EX90
* ES90

Other cars can appear when Volvo's API discovers them. If you've tested a model, year or region
that isn't listed, [report what worked](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=vehicle_compatibility.md).

## Vehicle readings

The readings depend on what the provider reports for your car.

### Battery & range

For electric and plug-in hybrid vehicles, Hisingen can show information such as:

* state of charge
* electric range
* charging state
* charger connection
* AC or DC charging
* charging power
* current and voltage
* charge target
* charge-target mode (Polestar): Daily, Long trip or Custom, shown beside the target on the
  charging card when the car names one
* "Last changed" date beside the charge target and current limit when the car last set them
  over 30 days ago, on the charging card, the limit steppers and the vehicle report
* charging-current limit
* estimated charging completion
* energy consumption
* energy used by driving, climate, battery conditioning and other loads, for manual trips,
  automatic trips and since the last charge (Polestar)
* battery discharge power limit and available energy, manual preconditioning and cold-battery
  status, when the car reports them (Polestar)
* one-tap amp presets (6/8/10/13/16 A) beside the current-limit slider
* saved charge location settings (Polestar): rename, per-location current limit,
  minimum charge level, optimised-charging mode, delete

The interface only shows values that make sense for the selected vehicle.

If a completed session at a known location peaks far below its usual level,
Hisingen flags it, often the first sign of a failing cable or derated charger.

Hisingen can also calculate an experimental battery State of Health estimate
from the telemetry it has observed. This is always labelled as a calculated
estimate, includes its input signals and confidence, and must not be confused
with a battery-management-system measurement or a warranty diagnosis. Exact
usable capacity and WLTP references can be entered per VIN in Settings.

The estimate uses two methods: the range shown at 100% charge, and high-confidence charging
sessions. When both agree within tolerance Hisingen shows a fused value, and when they disagree
it shows the conflict instead of hiding it behind one number. The uncapped range-based figure is
kept next to the displayed value, which is capped at 100%, so an understated WLTP reference stays
visible. The trend is fitted with a median-based slope that ignores a single bad range reading.
The range-based method applies to battery-electric cars with a known model reference, and to a
plug-in hybrid that has its own electric WLTP figure. An XC40 Twin Engine uses 45 km, the top of
its published 41–45 km electric range, never the battery-electric XC40's 570 km. That car starts
in Hybrid mode, and the uploaded full-charge figure is the lower Hybrid start value rather than
the Pure-mode figure this rating describes. The percentage therefore runs low, and Hisingen does
not correct it with a guessed offset. A reference you set for that VIN replaces the table. A
plug-in hybrid with no electric figure stays uncalculated. The charging-session method still
applies only to battery-electric cars.

### Fuel & hybrid information

Volvo support isn't limited to electric cars.

On compatible hybrid and combustion vehicles, Hisingen can also show:

* fuel level
* remaining fuel
* distance to empty
* fuel consumption
* combined battery and fuel information on plug-in hybrids

A combustion Volvo won't be shown a meaningless EV battery interface, and an EV won't be shown fuel information it doesn't have.

### Charging history

Hisingen can keep a local record of charging sessions.

Depending on the telemetry available, a session can include:

* starting battery level
* ending battery level
* estimated energy added
* charging duration
* peak charging power
* the calculation source and confidence
* the electricity tariff saved when charging began
* estimated charging cost

Charging data can also be exported for your own analysis.

The history dashboard shows detected trips five at a time with navigation to older pages. Charge
curves preserve the real observation timeline: rounded SoC is drawn as steps, missing intervals
are visibly broken, and the source/confidence badge explains how the energy total was derived.

**Log → Battery Health → Full-charge range estimates** compares the car's reported range at 100%
charge in one 5 °C band of outside temperature. With charging history enabled, Hisingen keeps
one reading per recorded charge when the range and temperature were both current. The chart
starts with three charges in the same band spanning at least 30 days and uses the band with the
most readings. Range appears in your distance units, separately from the state-of-health
estimate. Older entries without both readings are skipped.

Energy is integrated from observed charging power when coverage is sufficiently complete;
otherwise Hisingen falls back to the change in battery percentage and configured usable
capacity. The session shows which method was used. Costs retain the session's day/night tariff
and currency instead of being recalculated when today's settings change. These remain estimates
based on vehicle telemetry rather than utility-grade metering.

Detected trips can be tagged **Business** or **Private**, and a Monthly Mileage Report totals
the business/private distance split per month with CSV export. Tags are stored locally per
vehicle.

Public charging can be logged by hand from the **Charging Sessions** card: **Add Session**
records the charging place (home or public), a location, the start and end time, the energy, and
the price as a total, a price per kWh, or both. A stored session can be edited from its context
menu or the pencil in its detail card, so a public charge the car recorded without a price can be
corrected. The **Charging Trends** card separates **Home Charging** and **Public Charging** cost;
the two lines add up to the total. Sessions recorded automatically count as home until their
place is changed. Everything is stored locally and no provider is asked for a price.

A few more things that follow from the same history:

* scheduled charging says whether it will finish, including "cannot complete" and "smart
  charging will not finish", instead of collapsing every plan to "Scheduled"
* when the car is within 150 m of a saved charge location, the card reads "At <location> since
  <time>"
* History has a per-location charging cost table, grouped by currency
* the trip computer shows distance and average speed since the last charge, taken from the C3
  odometer reading

### Home charging and electricity

Pair NexBlue, Easee or Zaptec directly, or connect through Home Assistant. You can also price charging from a fixed tariff, Swedish spot prices or a connected Tibber home. [Home charging and electricity guide](home-charging.md)

Home Assistant discovery reads NexBlue's entity names without any special token; with an
administrator token it also groups Easee and Zaptec entities by device and maps their status,
power and energy readings. A charging switch is only mapped automatically when the status sensor
can confirm a command, so discovery never offers a write it cannot check; a charger with
unrecognised states is still listed for its readings and can be mapped by hand.

When Vehicle Weather is on and Open-Meteo answers, the **Charging Planner** draws a **solar
forecast**: hourly bars of global shortwave radiation for the rest of today and tomorrow, on the
same clock as the price chart and through the end of tomorrow, with the planned charging window shaded and
Now marked. Point at the chart (hover, or drag) to read an hour's range and W/m². Open-Meteo reports
the mean of the hour that ended at each timestamp, so each bar is labelled with the hour it
covers. Today's and tomorrow's total radiation sit under the chart in kWh/m²; a day with a missing
hour shows no total. The forecast is for the car's position unless you pick one of the saved charge
locations from the menu on the line, which suits a car parked away from the place it charges. The
request carries the position rounded to two decimals, and the answer is kept in memory for 30
minutes, or for up to six hours while Open-Meteo is failing. With Vehicle Weather off, no position
reaches Open-Meteo and the line says which setting would bring it back. By default it is radiation,
not panel output: Hisingen has no array or inverter figures, so it does not turn the forecast into
kWh of production. If you type your own array under **Settings, Charging Planner, Solar panels**
(size in kWp, tilt, and direction with 0° south), the request also asks for the radiation on a plane
at that tilt and direction, and the chart reads an estimated kW for the hour you point at, with an
estimated kWh for today and tomorrow under it. The estimate is size × tilted radiation × 80% system
efficiency, an assumption and not a measurement of your system, so every figure is labelled as an
estimate. With an array entered, the line also says what share of the planned charge the panels could
cover during the planned window. Each hour counts at most the charger's power and the rest of the
house is not subtracted, so it is an upper bound ("before other loads"); it does not change the
window, which is still the cheapest by price, because the value of unused solar energy is not
known. Only the tilt and direction are sent to Open-Meteo; the size stays on this Mac. A saved **Electricity Maps** token adds a **live grid carbon** line under the plan, with the
provider named beneath it. The line and its setting exist for Swedish price zones only, because
the provider's zone names are mapped for Sweden. Without a token, or whenever the provider fails, the line stays absent
rather than showing a guessed figure. The typed grid intensity in Settings remains the input for
the History emissions estimate.

### Doors, windows & locks

Hisingen can show the state reported for things such as:

* central locking
* individual doors
* windows
* hood
* tailgate
* charge flap
* fuel filler
* sunroof
* alarm

If the car doesn't report something, Hisingen doesn't quietly turn that missing information into “closed” or “locked”.

### Vehicle health

Depending on the car, Hisingen can surface:

* tyre warnings
* individual tyre-pressure information
* exterior-light warnings
* fluid warnings
* 12 V battery warnings
* service information
* service countdown
* odometer
* trip meters
* average speed
* consumption data
* battery and powertrain health information

Different vehicle platforms expose different levels of detail.

On top of the live readings Hisingen keeps some local context:

* **Tyres.** A local pressure history with a four-tyre chart and a possible-slow-leak hint.
  Measured pressures are compared with the car's own reported reference pressures.
* **Warnings.** A timeline records when each warning first appeared and when a report that
  covers it cleared it. Failed exterior lamps are named individually under the lighting row.
* **Service.** The next service date is estimated from the last 30 days of driving.
* **Usage mode.** The reported vehicle usage mode shows in the connectivity details, including on
  vehicles without separate network diagnostics.
* **Weight.** The reported gross vehicle weight shows on the Car specs card (Polestar).
* **Reminders.** The service, tyre and low-battery warning surfaces each offer an Add Reminder
  action that writes a reminder through macOS Reminders with a default due date, and the
  plug-in alert can create it automatically once you opt in. See
  [Using Hisingen](using-hisingen.md#reminders).

### Climate

Hisingen can show climate information and, where supported, control climatization remotely.

Depending on the vehicle this can include:

* current climate state
* heating or cooling activity
* cabin-temperature information
* remaining runtime
* climate timers
* seat-heating capabilities
* steering-wheel heating
* cabin cleaning

Climate is a good example of why Hisingen adapts to the individual car.

A Polestar 2, for example, may allow climatization to be started without exposing the same temperature controls available on newer platforms.

Instead of presenting controls that won't work, Hisingen adjusts the interface to what's actually available.

On Polestar the climate card shows the climatization type and the maximum preconditioning
runtime the car reports, instead of one claim that fits every model. When a session starts or
fails, Hisingen explains why, including the reported error reasons. Seat and steering-wheel
heating are shown as requests, and an unspecified request is kept apart from an explicit off,
because automatic heating may differ from what was asked for.

Climate timers show whether they repeat weekly. Hisingen reads that flag back for the timers it
writes itself, instead of guessing from the weekday list. The climate card also names the heater
type the car reports and whether the car heats the seats and steering wheel on its own in cold
weather.

Before a scheduled departure, Hisingen can hint at frost or a cold battery using an hourly
forecast on the climate card. The weather readout adds one line of climate advice when the
forecast before the departure is cold, wet, windy or hot, and it warns separately when the roads
may be icy: wet roads at or below 1 °C, or a freezing rain or drizzle forecast, which a climate
timer cannot fix. Snow in the hour is named as snow, with the centimetres expected. Heat starts at
28 °C. The next departure comes from the car's own
departure timers, or from the calendar preconditioning schedule when it is enabled and its next
event is sooner; with no departure time or no forecast hour at the departure, nothing is shown.
With a reported range and at least 15 recorded trips driven across 8 °C or more, the readout also
estimates the range at that departure: the line fitted through the trips' outside temperature and
energy per km, applied to the forecast hour against the current temperature, scales the range the
car reports. The estimate stays within the temperatures the trips covered, is hidden for a
difference under 5% or a line that does not rise in the cold, and never uses last-known weather.
A notice appears once per climate session when the run time is nearly used up or the battery is
too low.

### Location

When enabled and available from the vehicle provider, Hisingen can show the car's latest reported location as a street **address** (with precise coordinates below), open it in Apple Maps, and chart cabin temperature trends where the vehicle reports them.

Vehicle location should be treated as the **latest location reported by the car**, not as guaranteed real-time tracking.

A parked or sleeping vehicle may report an older position.

### Weather at the car

Vehicle Weather is available for Polestar and Volvo when the car reports its location. Volvo
also requires the connected account to grant location access. With Vehicle Location off, Hisingen
can still display the forecast without showing or saving the car's coordinates in history.

Weather data comes from [Open-Meteo](https://open-meteo.com/).

Hisingen sends the vehicle's latitude and longitude rounded to two decimal places while
Vehicle Weather is enabled.

The hourly forecast that drives the pre-departure hints is fetched in the same request as the
current weather. Both carry wind speed, gusts and precipitation, which the weather readout shows
beside the temperature; wind speeds follow the reader's distance unit, and precipitation is
millimetres of water regardless of whether it falls as rain or snow. The hourly block also asks for
snowfall in centimetres and the WMO weather code, which the departure hints read for snow and
freezing rain; both stay out of the weather readout itself.

The same request asks for the next hour and a half of precipitation in 15-minute steps. With
"Alert if rain starts while windows or sunroof are open" on and a window reported open, a
notification says rain is expected within the next 45 minutes, once per spell, when the forecast
shows at least 0.1 mm in a quarter hour. Rain already falling is left to the existing alert, and a
forecast that has run out by the time it is read raises nothing.

The readout also shows the outdoor air quality as a European Air Quality Index figure and its
band, asked of Open-Meteo's air-quality service for the same rounded position and kept in memory
for 30 minutes. It is the CAMS model's value for the car's grid cell, not a measurement at the car,
and the readout names CAMS and Open-Meteo under it. It stays separate from the cabin sensors and
from the car's own outdoor particulate reading.

Live check: the request shape was verified against Open-Meteo without a key, but the readout's
calendar-based advice line has not been exercised against a real calendar and a live refresh.

### Vehicle software

Where the provider exposes it, Hisingen can show vehicle software and update-related information.

Polestar currently exposes more software information to Hisingen than Volvo's developer APIs do, so this section can look different between the two brands.

When a car does not report update status at all, the card says "Not reported by this vehicle"
instead of claiming that no update is available.

### Car tab and the capabilities inspector

The Car tab is the car's technical passport: identity and specifications on top, then the
capabilities the backend reports for this exact vehicle.

* **Specifications.** Model, year, battery capacity, charge port, reported gross vehicle weight
  and, on Polestar, the readable groups of the `visual_id` string (vehicle type, front grille
  variant, model year). Groups whose code table is not verified stay positional.
* **Service date.** "Due around <day> at your current driving rate" appears when the car reports
  a distance to service and the local store holds at least a week of odometer samples from the last
  30 days. It is a planning hint, shown as day and month only.
* **Export Factory Passport (CSV)** writes the specifications to a file.
* **Export Handover Pack…** is described under [Your data](using-hisingen.md#your-data).

The capabilities card lists what the provider says the car supports. Three disclosure groups sit
under it, and each row appears only when the backend actually sent the field:

* **Backend Control Settings:** charging locations, timers per location, departure times per
  location and climate timers the car allows, plus whether it supports per-location departure
  times, current limits and optimised charging.
* **Backend Reporting:** statements the car makes about itself, such as reporting flags,
  notification settings, end-of-ownership actions, account linking, parking-assistance type, trip
  reporting, device pairing, bidirectional charging and the preconditioning duration. These are
  not controls.
* **Unwired Backend Fields:** wire fields the backend sends that no control uses yet, shown raw so
  new backend data stays visible. Most `GetMyCars` tags now have a name, so this list is short.
  Unknown fields on the air-quality, charge-target and charging-current reads are kept the same
  way.

Plug and charge is claimed only when the backend also sends the plug-and-charge identifier,
because the wire flag and the REST value disagree on the car this was tested on.

[Remote controls](remote-controls.md) · [Product tour](product-tour.md)
