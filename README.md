# Hisingen

[![macOS 15+](https://img.shields.io/badge/macOS-15%2B-000000.svg?style=flat-square&logo=apple&logoColor=white)](https://www.apple.com/macos/)
[![Homebrew Cask](https://img.shields.io/badge/homebrew-hisingen-f59e0b.svg?style=flat-square)](https://github.com/nicolaskheirallah/homebrew-tap)
[![CI](https://img.shields.io/github/actions/workflow/status/NicolasKheirallah/Hisingen/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/NicolasKheirallah/Hisingen/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/NicolasKheirallah/Hisingen?style=flat-square)](https://github.com/NicolasKheirallah/Hisingen/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-34d399.svg?style=flat-square)](LICENSE)

Hisingen is a native macOS menu bar app for Polestar and Volvo cars. It shows charge, range, lock state and vehicle warnings, sends remote commands the car supports, and keeps charging and trip history on your Mac. It connects directly to the vehicle provider: there is no Hisingen account and no Hisingen server.

[Download for macOS](https://github.com/NicolasKheirallah/Hisingen/releases/latest/download/Hisingen.dmg) · [Feature guide](docs/features.md) · [Product tour](docs/product-tour.md) · [Documentation](docs/README.md) · [Changelog](CHANGELOG.md) · [Support](#support)

<p align="center">
  <img src="assets/screenshots/now.png" width="560" alt="Hisingen Now tab showing a sample Polestar 2 at 72% battery with 308 km of estimated range, outside temperature, and controls for locks, climate and charging">
</p>

## Installation

### macOS

Hisingen requires macOS 15 or later and runs on Apple Silicon and Intel Macs. Install it with Homebrew:

```sh
brew install --cask nicolaskheirallah/tap/hisingen
```

Or [download the disk image](https://github.com/NicolasKheirallah/Hisingen/releases/latest/download/Hisingen.dmg) and drag Hisingen into Applications. Releases are signed with a Developer ID and notarized by Apple. Each one includes SHA-256 checksums and GitHub build attestations, and you can [verify a download](docs/install.md#verify-the-download-checksum) before opening it.

To connect a car, open **Settings** and sign in with your Polestar account or Volvo ID. The [installation guide](docs/install.md) covers both, along with the read-only Polestar Developer Portal connection and using your own Volvo developer application.

### Windows

A native WinUI 3 app for Windows 11 (build 22000 or later) is in development. To build it from source, install the .NET SDK version pinned in [`Windows/global.json`](Windows/global.json), then run:

```powershell
cd Windows
dotnet build Hisingen.Windows.slnx -c Release -p:Platform=x64
dotnet run --project src/Hisingen.App/Hisingen.App.csproj -c Release -p:Platform=x64
```

The Windows app does not yet have a signed installer or an update feed, and its Home Assistant connection has not been tested against a live installation. The [port plan](docs/windows/PORT-PLAN.md) and [release runbook](docs/windows/RELEASES.md) track what remains.

## Features

What you see depends on the model, model year, region, account and connected services. Hisingen checks what each car reports and shows a missing reading as unknown. The [feature guide](docs/features.md) explains every feature, with screenshots.

### Vehicle status

- See battery charge, fuel level, estimated range, charging power and time remaining in the app, the menu bar or a desktop widget.
- Check doors, windows, locks, tyre warnings, service intervals, software status and the last reported parking location. Each reading keeps its own timestamp.
- Keep Polestar and Volvo cars in one garage, with separate history for each vehicle.

<details>
<summary>Screenshots: charging, openings and the widget</summary>

<img src="assets/screenshots/now-charging-dark.png" width="560" loading="lazy" alt="Now tab in dark mode while the car charges and the cabin heats">

<img src="assets/screenshots/tour/car-openings-and-tyres.png" width="560" loading="lazy" alt="Diagram of doors and openings with tyre status">

<img src="assets/screenshots/guide/widget.png" width="361" loading="lazy" alt="Desktop widget for a sample Polestar 2 at 72% while charging">

</details>

### Remote commands

- Start or stop cabin climate, lock or unlock, and honk or flash the lights. Compatible Volvos add engine start and stop. Compatible Polestars add windows, tailgate, cabin cleaning, charge limits and schedules.
- Run several commands in order as a routine, and see whether the car confirmed each one.
- Run commands at a set time, when the car arrives or leaves, or when the battery, cable or electricity price changes.
- Send commands from Apple Shortcuts, the [command line](docs/remote-controls.md#command-line), the widget or, on macOS 26 or later, Control Center. Widget and Control Center commands always ask for confirmation in the app.

Remote commands are off until you enable them. Polestar commands use undocumented interfaces and should be treated as experimental. The [remote controls guide](docs/remote-controls.md) lists every command by brand and the authorization it needs.

<details>
<summary>Screenshots: controls, routines and automations</summary>

<img src="assets/screenshots/tour/car-controls.png" width="560" loading="lazy" alt="Remote controls for locks, windows and locating the car">

<img src="assets/screenshots/tour/plan-routine-editor.png" width="380" loading="lazy" alt="Routine editor with an ordered list of commands">

<img src="assets/screenshots/guide/automations.png" width="560" loading="lazy" alt="Automation settings with a weekday climate schedule, a departure trigger and battery and cable triggers">

</details>

### Home charging and electricity prices

- Pair a NexBlue, Easee or Zaptec charger directly, or connect one through Home Assistant. See wall power and delivered energy, start or pause charging, and import completed sessions.
- Find a cheaper charging window from Swedish spot prices, ENTSO-E prices for supported European zones, or the prices of a connected Tibber home. ENTSO-E requires your own free token.
- Have the car ready by a set time, keep a minimum charge, and split charging over several cheap windows.
- Include grid tariffs and idle fees in session costs.

A timer saved to a NexBlue charger, or a plan run by the Home Assistant component, continues while the Mac sleeps. The [home charging guide](docs/home-charging.md#what-works-where) lists supported countries and chargers.

<details>
<summary>Screenshots: planner, charger and solar forecast</summary>

<img src="assets/screenshots/tour/plan-price-planner.png" width="560" loading="lazy" alt="Charging Planner with an hourly price curve and the cheapest window">

<img src="assets/screenshots/guide/planner-rules.png" width="560" loading="lazy" alt="Planner rules: Ready By at 07:00, a 30% minimum charge and split charging">

<img src="assets/screenshots/tour/easee-charging.png" width="560" loading="lazy" alt="Easee charger card while charging">

<img src="assets/screenshots/guide/solar-forecast.png" width="440" loading="lazy" alt="Solar forecast with hourly bars and estimated panel output">

</details>

### History and reports

- Review charging sessions, detected trips, fuel fill-ups, energy use and costs over any period.
- Follow estimated battery health, tyre pressure, odometer and warnings over time.
- Export CSV, XLSX, GPX or JSON, a mileage log with places and reasons, or a handover pack when you sell the car.

Costs, trips and battery health derived from vehicle readings are estimates, and the app labels them that way. A paired charger can supply measured energy.

<details>
<summary>Screenshots: log, trips and reports</summary>

<img src="assets/screenshots/log.png" width="560" loading="lazy" alt="Log tab with an overview of the selected period">

<img src="assets/screenshots/tour/log-trips.png" width="560" loading="lazy" alt="Detected trips marked as business or private">

<img src="assets/screenshots/guide/mileage-log.png" width="460" loading="lazy" alt="Mileage log export with a rate per distance">

<img src="assets/screenshots/guide/period-report.png" width="560" loading="lazy" alt="Monthly period report for a sample car">

</details>

### Notifications and customisation

- Get alerts for charging, warnings, an unlocked car, rain with open windows and electricity prices. You can also send them to your phone through ntfy or Home Assistant.
- Choose or create a theme, and arrange tabs, cards and quick controls.
- Back up your history to a folder every week.

<details>
<summary>Screenshots: phone alerts, themes and backup</summary>

<img src="assets/screenshots/guide/phone-alerts.png" width="560" loading="lazy" alt="Phone alerts set up with ntfy">

<img src="assets/screenshots/create-theme.png" width="400" loading="lazy" alt="Theme editor with accent and background colours">

<img src="assets/screenshots/guide/automatic-backup.png" width="560" loading="lazy" alt="Automatic weekly backup settings">

</details>

The [card and settings reference](docs/card-reference.md) lists every card and Settings page.

## Vehicle compatibility

| | Polestar | Volvo |
| --- | --- | --- |
| Recognised models | Polestar 1 to 6 | EX30, EX40, EX90, EC40, ES90, C40, XC40, XC60, XC90, S60, S90, V60, V90 |
| Powertrains | Electric readings only | Electric, plug-in hybrid and combustion, where the API reports the data |
| Provider interface | Undocumented consumer services, or the official Developer Portal for read-only data | Official Volvo Cars developer APIs |
| Remote commands | Experimental, and dependent on the vehicle | Dependent on the vehicle and API permissions |

A recognised model has not necessarily been tested in every model year or region. See [vehicle support and readings](docs/vehicle-features.md) for details, and [report what works](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=vehicle_compatibility.md) on your car.

## Security and privacy

Hisingen has no analytics, advertising or backend service. On macOS, data is handled as follows:

| Data | Where it goes |
| --- | --- |
| Account credentials and tokens | Stored in the macOS Keychain and sent only to the service they belong to |
| Vehicle and charging history | Stored in a local SQLite database. The [retention schedule](docs/data-retention.md) sets how long each record is kept |
| Vehicle readings and commands | Exchanged directly with Polestar or Volvo Cars |
| Charger, meter and electricity price data | Exchanged directly with the services you connect or select |
| Vehicle location | Received from the vehicle provider. Address lookup sends coordinates to Apple, and Vehicle Weather sends coordinates rounded to two decimals to Open-Meteo. Both are on by default and can be turned off in Settings |
| Phone alerts | Off by default. When enabled, alert text goes to the ntfy server or Home Assistant instance you choose |
| Update checks | Read from a signed feed on GitHub, daily by default |

Commands such as unlock and engine start can require Touch ID, Apple Watch or your Mac password. Screenshot Privacy Mode hides vehicle identifiers and locations in screenshots you share.

Read the [privacy policy](PRIVACY.md), [security overview](docs/security/overview.md) and [threat model](docs/security/threat-model.md) for the full account. Report vulnerabilities privately through the process in [SECURITY.md](SECURITY.md).

## Documentation

| If you want to | Read |
| --- | --- |
| Install the app and connect a car | [Installation and account setup](docs/install.md) |
| See what each feature does, with screenshots | [Feature guide](docs/features.md) |
| Set up notifications, shortcuts, themes and backups | [Using Hisingen](docs/using-hisingen.md) |
| Pair a charger or plan around electricity prices | [Home charging](docs/home-charging.md) |
| Resolve a sign-in problem or a stale reading | [Help and known limitations](docs/help.md) |
| Understand the design | [Architecture overview](docs/architecture/overview.md) |
| See how provider data is read and mapped | [API overview](docs/api/overview.md) |

The [documentation index](docs/README.md) lists every guide.

## Development

The macOS app is written in Swift 6 with SwiftUI and AppKit. Building it requires macOS 15 or later and full Xcode; CI pins the version in [`.github/ci-toolchain.json`](.github/ci-toolchain.json).

```sh
git clone https://github.com/NicolasKheirallah/Hisingen.git
cd Hisingen
make doctor   # check the toolchain
make test     # run the test suite
make run      # launch the development app
```

You can build and run the standard tests without a vehicle account. [Building and validating](docs/operations/build.md) covers packaging, signing and local CI. Read [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md) before opening a pull request.

## Support

Start with [Help](docs/help.md) and the [existing issues](https://github.com/NicolasKheirallah/Hisingen/issues). If neither answers your question, open a [bug report](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=bug_report.md) or a [feature request](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=feature_request.md). Remove VINs, locations and credentials from anything you post.

Hisingen is maintained by [Nicolas Kheirallah](https://github.com/NicolasKheirallah) as an independent open-source project, without a guaranteed response time. Security fixes are made for the latest release. See [project history and credits](docs/project.md).

## Disclaimer

Hisingen is independent open-source software. Polestar and Volvo Car Corporation do not sponsor, endorse or maintain the project. Their names are trademarks of their respective owners.

Volvo connectivity uses official developer APIs. Polestar's consumer integration uses undocumented interfaces that can change without notice. Vehicle accounts and services remain subject to the providers' terms and availability.

## License

Hisingen is available under the [MIT License](LICENSE). See also the [third-party notices](THIRD_PARTY_NOTICES.md) and [terms of use](TERMS.md).
