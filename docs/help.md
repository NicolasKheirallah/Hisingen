# Help

[Common questions](#common-questions) · [Troubleshooting](#troubleshooting) · [Known limitations](#known-limitations) · [Report an issue](#report-an-issue)

## Common questions

### Do I need a Hisingen account?

No. There is no Hisingen account, subscription or server. You sign in with your Polestar ID or Volvo ID.

### Does it cost anything?

No. Hisingen is open source under the MIT licence, and you can [build it yourself](operations/build.md).

### Is Hisingen affiliated with Polestar or Volvo?

No. It is independent software. See the [disclaimer](../README.md#disclaimer).

### Can it affect my vehicle account?

The Volvo integration uses Volvo's developer API. The Polestar ID connection uses services that Polestar has not documented for third parties. They can change without notice, and Polestar may consider their use a breach of its terms. Polestar's Developer Portal is a documented, read-only alternative. See [Polestar setup](install.md#polestar-setup).

### Where does my data go?

History stays on your Mac and credentials stay in the macOS Keychain. Two features that are on by default send the car's position to other services: **Vehicle Location** sends coordinates to Apple for the address, and **Vehicle Weather** sends rounded coordinates to Open-Meteo. You can turn off either one in Settings. See [Privacy](using-hisingen.md#privacy).

### How current are the readings?

Hisingen shows the latest reading the car has sent to its provider. Select the time under the vehicle name to see how old each one is.

### Does it work while the Mac is asleep?

No. Refreshes, notifications and automations need the Mac awake. A [Home Assistant plan](home-charging.md#plans) or a schedule stored on the charger keeps running without the Mac.

### Can I have a Polestar and a Volvo together?

Yes. Each brand has its own sign-in, and each car keeps its own history.

## Troubleshooting

### Readings are old

A parked car can stop reporting. Hisingen keeps the last reading and shows its age.

### A feature or control is missing

1. Check that the feature is on under **Settings → Data & Controls**, and its card under **Settings → Tabs & Cards**.
2. Open the capabilities card on the **Car** tab to see whether the car supports it.
3. For a remote control, check the [authorization steps](remote-controls.md#authorize-commands) for your brand.

### Polestar stopped updating

Install the [latest release](https://github.com/NicolasKheirallah/Hisingen/releases/latest), then look for a matching [open issue](https://github.com/NicolasKheirallah/Hisingen/issues). Polestar can change its services without notice.

### Volvo sign-in fails

1. Install the [latest release](https://github.com/NicolasKheirallah/Hisingen/releases/latest).
2. Complete the sign-in in the browser window. Allow pop-ups if the browser blocks it.
3. Select *Remember me* on Volvo's page.
4. If you use your own developer application, check the client ID, client secret, VCC API key, enabled API products and permissions. The [callback URL](install.md#use-your-own-developer-application) must match exactly.
5. Try again later in case Volvo's service is down.

### A home charger does not connect

See [Home charging troubleshooting](home-charging.md#troubleshooting).

### macOS asks for the Keychain password

A build signed with a different identity from the one that saved the credentials triggers this prompt. Install the released app. If you build from source, see [Keychain](security/keychain.md#updates-and-authorization-prompts).

## Known limitations

- Polestar's services can change without notice.
- Volvo's API coverage differs between cars, regions and developer applications.
- Some Polestar fields are decoded without documentation, and a few are unconfirmed.
- Location is the last position the car reported.
- Energy and cost figures from the car's readings are estimates. A paired charger supplies measured energy.
- A provider can accept a command before the car carries it out. Do not rely on Hisingen for safety or for anything with a deadline.

## Report an issue

Look through the [existing issues](https://github.com/NicolasKheirallah/Hisingen/issues) first, then choose a form:

| What you have | Where to send it |
|---|---|
| A bug | [Bug report](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=bug_report.md) |
| A feature request | [Feature request](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=feature_request.md) |
| A result from a model, year or region | [Vehicle compatibility](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=vehicle_compatibility.md) |
| A security vulnerability | [Private report](../SECURITY.md). Do not open a public issue |

Remove the VIN, registration, email address, location and any tokens before you post.
