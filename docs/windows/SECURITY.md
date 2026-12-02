# Windows security design

The threat model follows [the repository policy](../../SECURITY.md) and protects OAuth grants, vehicle identity/location and the ability to change vehicle or charger state. Preserve direct provider connections and local processing. Current Swift code and tests take precedence over older assumptions in the macOS threat-model document, including which commands prompt and which dependencies are linked.

| Threat | Required control |
| --- | --- |
| Secret exposure | Use per-user, per-machine protected credential storage scoped by provider, account and grant. Remove credentials on sign-out. Treat embedded desktop identifiers as public. Keep tokens and precise location out of routine logs, support archives and transfer files. [Credential structures](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw) |
| OAuth interception or account mix-up | Use PKCE and one-time expiring state, exact callback validation and approved vendor redirects. Bind read and write grants to the correct account subject. Serialize refresh and reject results from prior session epochs. Handle Polestar's read and command flows separately. |
| Unauthorized vehicle action | Deny writes by default. Centralize feature opt-in, current account, VIN, capabilities and risk policy across all entry points. Recheck account and VIN after any consent wait. Deep links require confirmation. A protected action fails closed if Windows Hello/device owner confirmation cannot be obtained. |
| Duplicate or unconfirmed state change | Serialize by vehicle and command family, honor cooldowns, expire stale work, and avoid blind replay. Transport delivery and matching fresh vehicle telemetry are distinct receipt states. Reversals are independently authorized. |
| Locally exposed data | Limit cached readings and location retention. Apply screenshot privacy redaction at the display and any subordinate surface. Validate imported archives and use explicit consent for precise-location exports. |
| Malicious update | Require the OS to verify the exact trusted MSIX publisher, package integrity, HTTPS update descriptor and timestamp. Keep signing material in the release environment; make required mode fail closed and delete the imported key after use. |

The Windows callback authority now has negative tests for expired, colliding, replayed, cross-provider, cross-account, wrong-grant, fragment and smuggled-query callbacks, and a refused callback no longer consumes the live flow. The protected store is DPAPI with user scope under a per-user directory, and replaces each credential file in one step; the platform-mapping document records why it is not a literal Keychain mapping. Before external accounts are enabled, add native Windows Hello verification, a Credential Manager round trip, vendor-specific Volvo/Polestar authorization requests, and live browser-flow validation. No live provider verification is recorded in this workspace.

Release payloads run in fixture configuration, so ignored provider configuration cannot be copied
into binaries. Packaging rejects PDBs, WebView state, secret-like names, unknown files and a changed
unpacked payload. Certificate imports are in-memory; the PFX base64 and password are only accepted
through environment-scoped release inputs, and signing also requires a configured HTTPS timestamp.
An unsigned standalone is explicit development/current-release behavior, not evidence of package
trust. Signed feed operation remains blocked until a real certificate, publisher and HTTPS host have
independent installation and update evidence.
