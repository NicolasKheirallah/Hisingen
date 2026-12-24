# Privacy policy

_Last updated: 2026-12-22_

Hisingen is a native macOS app for viewing, and where supported controlling, compatible Polestar and Volvo vehicles. It is an independent open-source project maintained by Nicolas Kheirallah. It is not affiliated with or endorsed by Polestar or Volvo Cars.

**There is no Hisingen server. The app runs on your Mac and connects directly to your vehicle manufacturer and to the services the features you use depend on. The maintainer does not receive your vehicle data, credentials, location or usage.**

This policy covers the macOS app. It explains what Hisingen accesses, what it stores on your Mac, and what it sends to other services.

## 1. What the project does not collect

Hisingen has no account service, vehicle-data server, command relay, usage analytics, advertising or crash reporting. It does not sell data.

The maintainer sees information about you only if you send it, for example in a GitHub issue or a security report. See [What not to share publicly](#9-what-not-to-share-publicly).

## 2. Services Hisingen contacts

The services below operate independently and can keep ordinary request logs, including your IP address, under their own policies.

### Your vehicle manufacturer

| Service | What Hisingen sends | What it receives |
|---|---|---|
| Polestar | Your sign-in, session tokens, the VIN, requests and remote commands | Vehicle readings, location, software and diagnostic information |
| Volvo Cars | Authorization details, session tokens, developer API credentials, the VIN, requests and remote commands | Vehicle readings, location and diagnostic information |

You enter your Polestar password in Hisingen, which sends it to Polestar. You enter your Volvo password on Volvo's page in your browser, and Hisingen never sees it.

Some Polestar functions use services that Polestar has not documented for third parties. They can change without notice.

### Services that are on by default

| Service | What Hisingen sends | How to stop it |
|---|---|---|
| Apple geocoding | The vehicle's coordinates, to find the street address | Turn off **Vehicle Location** |
| Apple map | The area shown in **Places and Routes**, to draw its map. Nothing is sent until you choose **Show Map** | Do not open the map |
| Open-Meteo | The vehicle's coordinates, rounded to two decimals (about a kilometre), for weather, air quality and the solar forecast | Turn off **Vehicle Weather** |
| GitHub | A request for the update feed and, when you update, the download | Turn off **Update Checks** |

None of these requests contains your VIN, your manufacturer sign-in or its tokens.

Vehicle Weather works separately from Vehicle Location. **If you turn off only Vehicle Location, Hisingen can still fetch the position for the weather request.** Turn off both if you do not want coordinates sent to either service.

Two optional features send more to the same services. If you choose a saved charge location for the solar forecast, that position is sent, also rounded. If you enter solar panels, their tilt and direction are sent, but not their size. If you look up addresses in the Mileage Log, the start and end positions of the trips shown go to Apple.

### Volvo sign-in through GitHub Pages

Volvo returns the sign-in result to a static page at `https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html`, which passes it to the app. GitHub hosts the page and handles that browser request, which includes the one-time authorization code. The page stores nothing. The code cannot be used without a second value that stays in the app.

### Services you choose to connect

Hisingen contacts these only after you set them up.

| Service | What Hisingen sends |
|---|---|
| Home Assistant | Your access token, charger requests, commands and charging plans, to the address you enter |
| NexBlue, Easee or Zaptec | Your sign-in for that service, then requests for charger status and sessions, charger commands and, where supported, schedules |
| Tibber | Your access token, and requests for your home's prices, consumption, production and live power |
| Tibber Data API (optional) | Your own client ID and secret and the sign-in tokens, and requests for your home's prices |
| Perific | Your sign-in for that service, then requests for house-meter readings |
| Elpriset just nu.se | The price zone and date |
| ENTSO-E | Your token, the price zone and the dates |
| Octopus Energy | The Agile region letter and dates, only after you turn that region on. No account or key |
| A webhook in an automation rule | The rule's identifier, the kind of start and the time, to the address you enter. No VIN or location |
| evcc | A read request to the local address you enter. No token and no commands |
| Electricity Maps | Your token and the grid zone |
| ntfy | The title and text of each phone alert, to `ntfy.sh` or the server you enter |

Anyone who knows an ntfy topic can read its alerts unless the server requires a token. **Private Notification Banners** leaves the details out of the text. If you send phone alerts through Home Assistant, its companion app passes them on.

If your Home Assistant address starts with `http`, the token and data cross your network unencrypted. Hisingen asks for your consent before it saves such an address.

## 3. Credentials

Hisingen stores credentials in the macOS Keychain, in items that do not sync through iCloud Keychain. They are not written to the vehicle database, settings archives, exports or logs.

| Account | What the Keychain holds |
|---|---|
| Polestar | Email, password and session tokens, and your own Developer Portal credentials if you use them |
| Volvo | Session tokens, and your own client secret and API key if you use them |
| Zaptec | Account and password, because Zaptec does not issue a token that can be renewed |
| Easee, NexBlue, Perific | A token. The password is used to sign in and is not stored |
| Home Assistant, Tibber, ENTSO-E, Electricity Maps | The access token you enter |
| Phone alerts | The ntfy server, topic and token, or the Home Assistant action |

Signing out of a service, or disconnecting it, deletes its credentials. [Keychain](docs/security/keychain.md) lists every item.

## 4. What Hisingen stores on your Mac

Vehicle history is kept in `~/Library/Application Support/Hisingen/hisingen.sqlite3` and its `-wal` and `-shm` companion files. The database is not encrypted by Hisingen. It contains VINs.

| Data | Stored by default? | Contents |
|---|---|---|
| Last known vehicle state | Yes, for 7 days | Most readings, including the VIN, battery, odometer, locks, warnings and weather. It leaves out the location, owner's name, registration and images |
| Readings over time | Yes | Odometer, trip meters, consumption, temperatures, connectivity, tyre pressure, air quality, warnings and battery-health estimates |
| Commands you sent | Yes | The command, time, result and any error |
| Charging history | No; turn on **Store charging history** | Times, battery levels, energy, power, cost and, for a paired charger, its identifier |
| Precise location history | No; turn on **Store precise location history** | Coordinates with readings, and charging locations rounded to four decimals (about 10 metres) |
| Trips, fuel and maintenance you enter | When you enter them | What you type, including places. Addresses you look up in the Mileage Log are stored with their trips |
| House-meter use and electricity prices | When you connect them | Up to 64 days of hourly use, in `~/Library/Caches/Hisingen/`. The files are readable only by your macOS account |

Turning off precise location history also deletes the coordinates already stored.

Ordinary settings, such as nicknames, the selected VIN and your electricity rate, are stored in macOS preferences.

Battery health, cost and some energy figures are estimates that Hisingen calculates. They are not manufacturer or meter readings.

## 5. How long it is kept

| Data | Kept for |
|---|---|
| Last known vehicle state | 7 days |
| Charging samples and readings over time | 90 days, or 30, 180 or 365 if you choose |
| Commands you sent | 180 days |
| Charging sessions | 2 years, then monthly totals without places or times |
| Battery-health estimates | 10 years |

[Data retention](docs/data-retention.md) has the full list.

## 6. How to delete it

| Action | What it removes |
|---|---|
| Sign out | The account's credentials, the last known vehicle state, charging baselines and command receipts. History stays unless **Erase local history on sign out** is on. It is off by default |
| Erase This Vehicle's Local Data | One vehicle's history, state and artwork. You stay signed in |
| Erase All Local Vehicle Data | All vehicle history and state, and all saved vehicle and home charging credentials |
| Remove Connection and Token | Everything Home Charging stores, except charging sessions already recorded |

These actions cannot reach copies outside the app, such as Time Machine backups, exported files and files you have shared.

## 7. Backups and exports

macOS and other backup software can copy Hisingen's files.

**Automatic Backup** is off until you choose a folder. Hisingen then writes a copy of the database there every week. The copy is not encrypted. If the folder syncs to a cloud service, that service receives it.

Exports are created when you ask for them and can contain VINs, times and locations. A settings archive contains preferences only.

## 8. Notifications, logs and Spotlight

- **Notifications** can show details such as battery level or lock state on your lock screen. Control this in macOS settings, or turn on **Private Notification Banners**.
- **Logs and diagnostics** stay on your Mac. Hisingen is written not to log passwords, tokens or API keys. A log of recent requests with sensitive values removed is kept for 24 hours. Review a diagnostic export before you share it.
- **Spotlight** can show the vehicle's name, battery, range and charging state on your Mac. The VIN is not added to the index. If you turn on **Find trips and charges in Spotlight** under Privacy, the date and the distance or energy of your trips and charges are added too, without places, coordinates or notes. Trips marked Private are left out unless you also turn on **Include private trips**. That index stays on your Mac and is cleared when you turn the option off, sign out or erase the data.

## 9. What not to share publicly

Do not post any of these in a public issue, screenshot or log:

- passwords, tokens, authorization codes, client secrets or API keys
- a full VIN or registration number
- your email address, home address or precise vehicle location
- unedited API responses

Report security and privacy vulnerabilities privately, as described in the [security policy](SECURITY.md).

## 10. Changes and contact

This policy changes when Hisingen's features, storage or connections change. The date at the top shows the latest revision, and the repository keeps earlier versions.

For general questions, use the [issue tracker](https://github.com/NicolasKheirallah/Hisingen/issues). The source code is public, so you can check how the app handles data.

Technical detail is in the [privacy architecture](docs/security/privacy.md), [data retention](docs/data-retention.md) and [persistence](docs/architecture/persistence.md) documents.
