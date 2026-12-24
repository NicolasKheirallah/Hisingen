# Vehicle support and readings

What Hisingen can show depends on the car's model, year, region and software, on your account, and on what the provider reports. Hisingen shows a missing reading as missing. It does not treat an unreported door as closed or an unreported lock as locked.

- [Polestar and Volvo compared](#polestar-and-volvo-compared)
- [Recognised models](#recognised-models)
- [Battery and range](#battery-and-range) · [Fuel and hybrids](#fuel-and-hybrids) · [Charging history](#charging-history)
- [Doors, windows and locks](#doors-windows-and-locks) · [Vehicle health](#vehicle-health) · [Climate](#climate)
- [Location](#location) · [Weather](#weather) · [Solar and grid carbon](#solar-forecast-and-grid-carbon)
- [Vehicle software](#vehicle-software) · [Car tab and capabilities](#car-tab-and-capabilities)

For commands, see [Remote controls](remote-controls.md).

## Polestar and Volvo compared

| | Polestar | Volvo |
|---|---|---|
| Sign-in | Polestar ID, or your own Developer Portal credentials | Volvo ID; your own developer application is optional |
| Interface | Undocumented services used by the Polestar app, or the documented Developer Portal | Volvo's documented developer API |
| Battery electric cars | Yes | Yes |
| Plug-in hybrids and combustion cars | Electric readings only | Electric and fuel readings, where reported |
| Location | Where reported | Where reported, with location permission on the account |
| Remote controls | Experimental | A smaller set of commands |
| Vehicle images | Several exterior views, where available | One set from Volvo, where available |

See [Install](install.md) to set up either brand.

## Recognised models

| Brand | Models |
|---|---|
| Polestar | 1, 2, 3, 4, 5, 6 |
| Volvo | EX30, EX40, EX90, EC40, ES90, C40, XC40, XC60, XC90, S60, S90, V60, V90 |

A recognised model has not necessarily been tested in every year and region. Other cars can appear when Volvo's API lists them. If you have tried one, [report what worked](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=vehicle_compatibility.md).

## Verified support and owner reports

The two are kept apart. A row moves to **Verified** only when a maintainer has checked it on that car. An owner report is what one person saw on one car, and it is never counted as verified.

To report, use **Copy owner report** under Settings, Features, Vehicle Capability Matrix and paste it into a [compatibility report](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=vehicle_compatibility.md). The copied text holds brand, model, year, connection type, app version and the capability assessment. It holds no VIN, registration number, name, position or account. Do not add them.

### Verified

| Model | Year | Connection | What was checked | Date |
|---|---|---|---|---|
| None recorded yet | | | | |

### Owner reports

| Model | Year | Connection | Reported working | Reported not working | Issue |
|---|---|---|---|---|---|
| None recorded yet | | | | | |

## Battery and range

For electric cars and plug-in hybrids, Hisingen can show the charge level, electric range, charging state and power, AC or DC, current and voltage, charge target, current limit, estimated completion and consumption.

Polestar can also report the charge-target mode (Daily, Long trip or Custom), saved charge locations with their own limits, the energy used by driving, climate and battery conditioning, and cold-battery status.

If a session at a familiar location peaks far below its usual power, Hisingen flags it. A failing cable or a derated charger can be the cause.

### Battery health estimate

Hisingen can calculate State of Health from the readings it has seen. It is an experimental estimate, labelled as such. It is not a measurement from the battery-management system and cannot support a warranty claim.

Two methods feed the estimate: the range shown at 100% charge, and the energy added in high-confidence charging sessions. When they agree, Hisingen shows one figure. When they disagree, it shows both. The displayed value stops at 100%, with the uncapped figure beside it.

- The range method needs a known WLTP reference for the model. You can enter your own capacity and WLTP figures under **Settings → Vehicles → Vehicle References**.
- The charging method applies to battery electric cars only.
- A plug-in hybrid is calculated only if it has its own electric WLTP figure. For the XC40 Twin Engine, Hisingen uses 45 km. The figure reads low for that car, because the reported range is the Hybrid mode value and not the Pure mode value that WLTP describes.

## Fuel and hybrids

On compatible Volvo cars, Hisingen shows the fuel level, remaining fuel, distance to empty and consumption. Plug-in hybrids show battery and fuel together. You see only the cards that apply to the car.

## Charging history

When **Store charging history** is on, each session records its start and end levels, duration, peak power, energy added, estimated cost and the method behind the figures.

Hisingen adds up energy from the observed charging power when it has enough readings. Otherwise it uses the change in battery percentage and the usable capacity. The session shows which method applied and how much confidence it has. The cost keeps the tariff and currency in force at the time. These are estimates from the car's readings. A [paired home charger](home-charging.md) supplies measured energy.

You can add a public charging session by hand, or correct the place, time, energy and price of an existing one. Sessions recorded automatically count as home charging until you change their place. When the car is within 150 m of a saved location, the card names that location.

Trips are detected from the readings. A gap of more than 45 minutes between readings can still be recovered as distance from the odometer, with the two reading times as the trip's bounds.

## Doors, windows and locks

Depending on the car: central locking, each door and window, the hood, tailgate, sunroof, charge flap, fuel filler and alarm.

## Vehicle health

The car can report tyre warnings or pressures, exterior light, fluid and 12 V battery warnings, service information, the odometer and trip meters.

Hisingen adds some history of its own:

- **Tyre pressure:** a chart for all four tyres, a comparison with the car's reference pressures, and a hint when one tyre may be leaking slowly.
- **Warnings:** when each one first appeared and when a later report cleared it.
- **Next service:** an estimated date from the distance to service and your driving over the last 30 days. It needs at least a week of readings.

Some cars, including the Polestar 2, infer tyre warnings from wheel speed and report no pressure figures.

## Climate

Hisingen can show the climate state, whether the car is heating or cooling, cabin temperature, time remaining, timers and heated seats or steering wheel. A Polestar 2 starts climate without a temperature setting, so Hisingen leaves that control out for it.

If a climate session fails, Hisingen shows the reason the car gave. Seat and wheel heating show what was requested, which can differ from what the car does in automatic mode.

### Advice before a departure

Hisingen compares the hourly forecast with your next departure, taken from the car's timers or from [calendar preconditioning](automation.md#calendar-preconditioning). It gives one line of advice for cold, wet, windy, snowy or hot weather, and a separate warning when roads may be icy.

After at least 15 recorded trips across a temperature range of 8 °C or more, it also estimates the range at departure. The estimate stays within the temperatures those trips covered.

## Location

Hisingen shows the last location the car reported as an address with coordinates, and can open it in Apple Maps. This is not live tracking. A parked car can report an old position.

To avoid sending coordinates to Apple for the address lookup, turn off **Vehicle Location**.

## Weather

**Vehicle Weather** uses [Open-Meteo](https://open-meteo.com/) for the forecast at the car. It is on by default, and sends the car's coordinates rounded to two decimals. It works with **Vehicle Location** off, in which case the coordinates are neither shown nor saved to history.

The readout covers temperature, wind, gusts and precipitation. It also gives an outdoor air quality index from the CAMS model for the area, which is not a measurement at the car.

With the rain alert on and a window or sunroof reported open, Hisingen notifies you when rain is expected within 45 minutes.

## Solar forecast and grid carbon

With Vehicle Weather on, the [Charging Planner](home-charging.md#electricity-prices-and-the-charging-planner) shows a solar forecast for today and tomorrow. It uses the car's position unless you choose a saved charge location.

By default the chart shows solar radiation. Enter your panels' size, tilt and direction to see estimated output in kW and kWh. The estimate assumes 80% system efficiency and does not subtract other household use, so treat it as an upper limit. It does not change which charging window the planner picks. Only the tilt and direction are sent to Open-Meteo.

A free Electricity Maps token adds the current carbon intensity of the grid, for the [zones listed here](home-charging.md#what-works-where). If the service does not answer, the line is left out.

## Vehicle software

Hisingen can show the installed version and available updates. Polestar reports more of this than Volvo's API does. If the car does not report its update status, the card says so.

## Car tab and capabilities

The **Car** tab lists the car's model, year, battery capacity, charge port and weight, where reported. **Export Factory Passport (CSV)** writes these to a file.

Below the specifications, the capabilities card lists what the provider says this car supports. It can include:

- **Backend Control Settings:** the number of charge locations and timers the car allows, and whether it supports departure times, current limits and optimised charging.
- **Backend Reporting:** what the car says about itself, such as trip reporting, parking assistance and bidirectional charging. These are not controls.
- **Unwired Backend Fields:** fields the provider sends that Hisingen does not use yet, shown as received. They help when you [report a compatibility result](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=vehicle_compatibility.md).

## Further readings

- **Climate timer settings.** With the Polestar Developer Portal, Plan lists the temperature, each seat, the steering wheel and the battery preset that the climate timers apply. A setting the car does not report reads **Not reported**. The battery preset describes timers only; Hisingen cannot start battery conditioning on demand.
- **Charge Now without a status.** Where the service cannot say whether the override is active, the charging card says what was sent and what the car has reported about charging since.
- **Pollen and outdoor air.** The weather popover shows the European air quality index and, in season, pollen from the CAMS forecast via Open-Meteo, with the hour the values are for. These describe the air around the car, not the cabin, and are available in Europe.
- **Last parked position.** With **Store precise location history** on, Car shows the last recorded position when the car reports none, marked as recorded. Turning the setting off or erasing locations removes it.
- **Plug & Charge.** Car shows whether the vehicle reports support and whether a contract certificate is present. The service does not report activation, and Hisingen never stores or shows the certificate ID.
- **Power taken from the battery.** While the car reports discharging (vehicle to load or home) and **Store charging history** is on, Log lists each stretch under Battery Level with the start and end charge. It is kept apart from charging and parked drain. The car reports no exported energy, so no kWh figure is given. The low battery alert also applies during export.
