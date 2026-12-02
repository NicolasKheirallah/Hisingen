# Microsoft Store listing (development draft only)

This is a **development draft**, not a Store submission. Conditional signed x64 MSIX code exists,
but real publisher identity, trusted signing, Partner Center reservation, clean install/update
evidence and a final distribution choice remain prerequisites. If Microsoft Store is not selected,
no submission happens and this file stays a reference for the fields involved.

No identity, URL, logo, screenshot or hash is invented here. Nothing in this file is a Store URL
or a claim about an app that has been published.

## Fields that can be drafted today

| Field | Draft value | Source |
| --- | --- | --- |
| Display name | `Hisingen` | `DisplayName` in [../AppxManifest.xml](../AppxManifest.xml). This is a display name, not a reserved product identity. |
| Short description | `Hisingen vehicle companion for Windows` | `Description` in the app manifest. |
| License | MIT | Root [LICENSE](../../../LICENSE). |
| Supported languages | da, de, en-US, es, fi, fr, it, ko, nb, nl, nn, pl, pt, sv, zh-Hans | `Resources` in the app manifest (15 locales). |
| Minimum OS | Windows 11, `10.0.22000.0` | `TargetDeviceFamily` in the app manifest. |
| Planned architecture | x64; ARM64 only after physical-hardware validation | No real signed package is claimed yet. |
| Package logos | Generated from `Hisingen.ico` into `Assets\StoreLogo.png` and tile logos by the MSIX packaging step | [../../scripts/package-msix.ps1](../../scripts/package-msix.ps1); these are package assets, not Store screenshots. |

Use [feature parity](../../../docs/windows/FEATURE-PARITY.md) as the source for any longer
description or release notes. Do not claim features that are still marked pending there.

## Fields that cannot be drafted yet

| Field | Why it is blocked | Unblocked by |
| --- | --- | --- |
| Reserved name / Product identity | A Store product name must be reserved in Partner Center and checked for availability; the manifest display name is not that identity. | Microsoft Store selection, then the reservation in Partner Center. |
| Publisher | Must be the real Partner Center publisher and match the signing identity; the `CN=Hisingen Development` value in the app manifest is a development placeholder. | A real certificate and the Partner Center account. |
| Real signed MSIX | No real certificate-backed package is claimed. The default standalone is explicitly unsigned and MSIX signing is conditional. | Trusted x64 and (before advertising) physical ARM64 packages that pass install, upgrade and uninstall tests. |
| Logo | Final Store tiles and the store logo must come from the signed build at the required sizes; no final asset is drafted here. | A signed candidate and the Partner Center asset requirements. |
| Screenshots | Must be captured from the signed, final build at the Store's required resolutions; none are fabricated or included here. | A release candidate with approved UI. |
| Privacy policy URL | Needs a real, hosted policy covering the vehicle data the app handles; no URL is invented. | A published policy at a stable public URL. |
| Support URL | Needs a real, maintained support destination. | A published support page at a stable public URL. |
| Category and ratings | Category, content ratings and age rating answers depend on the final feature set and the Store questionnaire. | Final scope, then the Partner Center questionnaire. |
| `runFullTrust` justification | `AppxManifest.xml` declares `rescap:Capability Name="runFullTrust"`, and the Store requires a truthful written justification; a plausible-sounding one must not be invented before the packaged app's real needs are confirmed. | A packaged build and a review of why the capability is needed. |
| Certificate | The signing certificate and its subject are part of the publisher identity. | A real publisher certificate and the matching Partner Center identity. |

## Submission checklist once unblocked

1. Confirm Microsoft Store was selected. Otherwise stop here and use the [winget](../winget/README.md)
   or App Installer path instead.
2. Reserve the product name, confirm the publisher, and set the identity fields to match the
   signed MSIX exactly.
3. Sign the selected architectures; verify install, upgrade and uninstall on x64 and, before
   advertising it, physical ARM64 hardware.
4. Export Store logos and capture screenshots from the signed build at the required sizes.
5. Publish the privacy policy and support pages, then paste their real URLs.
6. Answer the category and rating questionnaire from the shipped feature set.
7. Write the `runFullTrust` justification from the packaged app's actual behaviour and review it
   against the Store policy before submitting.
8. Submit, respond to certification, and record the resulting Store URL only after it exists.
