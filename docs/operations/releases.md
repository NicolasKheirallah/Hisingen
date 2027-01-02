# Releases

Release preparation creates a pull request. Production builds use an existing tag
whose resolved commit must equal the checked-out source and belong to main's
history. Changing code requires a new version/tag; there is no checkout override.

## Preparation and tagging

`Scripts/release-support.py` owns versioning and release state. Local
`make release VERSION=patch`, the Prepare Release workflow, and Auto Release use
that same implementation. Supported bumps are `patch`, `minor`, `major`, or an
exact stable `MAJOR.MINOR.PATCH` without leading zeroes. Version and build numbers
must increase. Stable version baselines exclude malformed and unrelated tags.

After successful CI for an upstream main push, Auto Release compares the tested
SHA with current main and ignores stale runs. `[skip release]` on the triggering
commit skips automation. If main already contains a new release version, it tags
that tested commit and dispatches Release from main with that tag. Otherwise it prepares the
version/changelog pull request. After that PR passes checks and merges, the next
successful main run tags the tested version.

Release notes come from changelog fragments. Each change adds a small file under
`changelog.d/` (see its README), and preparation moves them into the new version's section of
`CHANGELOG.md`, in filename order, then removes them in the same release pull request. If the
changelog already has an `## [Unreleased]` section, preparation renames it and appends the
fragments to it; with neither, it falls back to the commit subjects since the last tag.
`Scripts/changelog.py check` validates the fragments in the portable checks.

If main advances after preparation, Auto Release merges the tested main commit into the open
release branch and adds the newly merged changelog fragments to the release notes before pushing
the update. The updated branch runs CI and Security again. If the merge conflicts, resolve the
conflicts on the release branch, or close the release pull request and delete its remote branch
before preparing again.

Preparation never directly updates main. Bot-created branches/PRs explicitly
dispatch CI and Security because GitHub suppresses ordinary recursive events from
GITHUB_TOKEN. An interrupted preparation can reuse its branch/PR. A tagged commit
with no completed release can resume dispatch rather than disappearing as a no-op.
Only the intended release tag is pushed; unrelated local tags are not published.

## Release window

The release pull request starts from the main commit that passed CI. `main` does not
require a pull request to be on its latest tip, so unrelated merges do not force another
release-branch run. Auto Release still merges a newer tested `main` when that changes
the release contents or notes, and conflicts remain explicit.

1. Merge every change that belongs in the release, and wait for CI to pass on the last main
   commit. Auto Release then opens the release pull request.
2. Merge nothing else to main until the release pull request has merged and Auto Release has
   tagged. Keep changes for a later release on their own branches with a fragment under
   `changelog.d/`.

A first CI failure on a main push is re-run once automatically (Retry Main CI). Look at the
run summary before treating a green re-run as clean.

### Merge queue

CI already runs on `merge_group`, so it is ready if the repository moves to an organization.
GitHub does not offer merge queues for public repositories owned by a personal account.
Until then, enable auto-merge on reviewed pull requests and update branches one at a time
after `main` advances. Drafts skip native jobs until they become ready. Ready pull requests
run portable checks and both native test architectures without repeating release packaging,
while the resulting `main` push still runs the complete validation matrix. Keep `ci-required`
as the required status check.

After an organization transfer, add a squash `merge_queue` rule to the `protect-main`
ruleset, group up to five entries with `ci-required` as the required check, and preserve the
existing required-status rule. `Scripts/configure-ci-protection.py` does not manage that
rule. Queue merges still push to main and trigger the same complete CI run, so Auto Release
is unaffected.

## Production stages

Release jobs run under the shared `release-stable` concurrency group. A numerical
version guard also rejects distribution rollback, including reversed completion
order. `queue: max` retains up to 100 pending runs rather than replacing the
previous pending release. The monotonic guard remains necessary because queue
arrival order can differ from dispatch order. An existing tag can be dispatched
again from main.

1. **Validate:** require workflow ref, tag, checkout, plist version, changelog,
   increasing build number and main ancestry to agree. Run portable checks.
2. **Test:** reuse CI's result when every required check passed for the tagged commit.
   Otherwise run the credential-free deterministic tests before production signing credentials
   become available. Each architecture gets one bounded retry for a stalled Swift test runner.
3. **Build:** compile arm64 on macOS 15 and x86_64 on macOS 26 in parallel. The signing job
   restores those outputs, merges and signs the universal app, and uploads `signed-app.zip` plus
   its digest/identity checkpoint. The app is stripped, so the job also uploads
   `release-symbols-<tag>`, which GitHub keeps for 90 days. Download it for any release whose
   crash reports you expect to read later.
4. **Notarize:** restore that checkpoint, submit/resume Apple's app request,
   staple and assess the app, package/sign the DMG, submit/resume its request,
   then staple/assess it. Each artifact has one notarization owner.
5. **Verify:** validate the packaged app and architectures, produce checksums,
   download checksum-pinned Sparkle tools, generate notes/appcast, and verify
   signatures against the final embedded key. Save the complete publication input.
6. **Publish:** attest provenance, create/reuse a draft release, upload assets,
   download and compare their hashes, then publish the complete release. Publication uses
   trusted `main` workflow tooling against the validated tag workspace, so an existing tag can
   receive corrected release gates without changing the tag or its artifacts.
   Existing published releases are verified rather than overwritten.
7. **Distribute:** call the reusable Pages workflow and update Homebrew under
   monotonic version guards. A release run remains incomplete if either fails.

The publication input includes the DMG, `Hisingen.app.zip`, SHA256SUMS, signed feed,
signed notes and an identity/digest manifest. Only the first three are release assets:
the DMG, the app archive and the checksums that cover both. The feed and notes are
served from Pages beside the feed, and the manifest stays in the run artifact. Publication
removes any other asset from the draft and refuses to publish if one remains. The release
body opens with a "Verify your download" section (checksum, attestation, signature and
notarization commands). Pages uses the verified site artifact from
the same run.
The Pages deployment verifies served callback/feed bytes and referenced release
assets over HTTPS. Homebrew hashes the published DMG and refuses a cask downgrade.
Missing Homebrew credentials fail preflight instead of silently skipping a channel.

## Windows artifacts and signing

Windows validation and publication are part of the same Release transaction but keep separate
evidence gates. `windows-build` reruns the locked x64 and ARM64 restore/build/test/format path,
publishes the standalone x64 EXE, and generates an application-only SPDX SBOM. The complete
`windows-required` check for the exact tag SHA remains mandatory for publication; Release-local
tests never substitute for hosted macOS and Windows proof.

The release signing mode determines the Windows asset matrix:

| Mode | Published Windows assets |
| --- | --- |
| Unset or `unsigned` | `Hisingen-win-x64.exe` plus the matching SBOM |
| `required` | The signed standalone EXE, signed x64 MSIX, stable App Installer descriptor and SBOM |

Required signing is a separate narrow job with no build, test or application execution. It imports
the PFX only after unsigned bytes are checkpointed, signs and verifies/timestamps the selected
artifacts, checkpoints the final bytes and removes the certificate and private key. Production
certificate, publisher, timestamp and descriptor inputs are environment-scoped requirements, not
defaults. The package embeds the exact validated updater URI and package verification refuses
missing, BOM, insecure, wrong-port or wrong-architecture values.

The release stage first verifies the notarized macOS manifest and then extends it with the approved
Windows set. It regenerates `SHA256SUMS`, uploads and downloads each asset, and compares every
hash before publication. Manual and automatic releases both repeat the complete exact-SHA CI proof
immediately before release API mutation. ARM64 remains blocked from publication until physical
hardware evidence is recorded. A remote App Installer deployment, clean install/update/rollback,
winget and Store submission remain operator evidence outside the repository workflow.

See [the Windows release runbook](../windows/RELEASES.md) for signing inputs, package/feed
requirements, rollback, and the captured hardware evidence required for future distribution.

## Retrying failures

Use **Re-run failed jobs** to preserve successful build checkpoints. A publication
or distribution retry should consume the saved artifact rather than recompile
source under the same version. Checkpoint manifests bind hashes to tag, source SHA,
version and build. They reject modified inputs before reuse.

Notarization saves request IDs and artifact hashes under `notary-state`. A retry
resumes the known request instead of creating another submission. Submission,
status polling, stapling and assessment have bounded operations. Permanent
rejection is fatal and retains Apple's diagnostic JSON; transient transport errors
receive bounded retries. Always-run recovery uploads preserve request state and an
already-built DMG. Signing keychains and private-key files are removed on job exit.

A full rebuild may produce different signed/archive bytes. It must not replace an
already published immutable release. Publish a new version if source or final
artifact identity changes. Verify provenance independently with:

```sh
gh attestation verify Hisingen.dmg --owner NicolasKheirallah
```

The attestation covers `Hisingen.dmg`, `Hisingen.app.zip` and `SHA256SUMS`.

## Repository policy and rollout

`Scripts/configure-ci-protection.py` inspects/applies main protection, production
ref policies and immutable-release configuration. It saves the previous settings
in ignored local task state before applying them. Its transitional check set
matches existing main CI and omits the retired macOS 14 context. Once the new
workflow succeeds on main, `--aggregate` switches to `ci-required`.

The production environment permits only `main` workflow refs. The release workflow
must be dispatched from trusted `main` code with a validated tag input; it then checks
out that exact tag before production work begins. Pages permits main, gh-pages and
`v*` tag refs so it can serve the reusable release job. Release tags cannot be
updated or deleted. New immutable releases protect uploaded assets as well.

Keep signing, Apple notarization, Sparkle private keys and tap-write credentials
in `production-release`; keep vehicle test credentials in `live-integration`.
Normal CI and CodeQL use fixture configuration. GitHub does not expose saved
secret values through its API, so changing secret scope requires the original
credential material; the protection script does not retrieve or print it.

## Secrets and variables

| Name | Purpose |
| --- | --- |
| `MACOS_CERT_P12` | Base64 Developer ID Application certificate export. |
| `MACOS_CERT_PASSWORD` | Certificate export password. |
| `MACOS_PROVISIONING_PROFILE` | Optional. Base64 Developer ID provisioning profile; see [Data protection keychain](#data-protection-keychain). |
| `NOTARY_APPLE_ID`, `NOTARY_TEAM_ID`, `NOTARY_APP_PASSWORD` | Apple notarization authentication. |
| `VOLVO_CLIENT_ID`, `VOLVO_CLIENT_SECRET`, `VOLVO_VCC_API_KEY` | Production backend build configuration; values embedded in the app are recoverable. |
| `POLESTAR_IMAGE_API_KEY` | Optional production image API configuration. |
| `SPARKLE_PUBLIC_ED_KEY` | Base64 32-byte public key embedded in the app. |
| `SPARKLE_PRIVATE_ED_KEY` | Native Sparkle private-key export, used only for signing. |
| `SPARKLE_TOOLS_SHA256` | Repository variable holding the pinned Sparkle tools archive digest. |
| `HOMEBREW_TAP_TOKEN` | Token with write access to the Homebrew tap. |

The workflow checks required configuration before its production build. Installed
apps trust the public key they contain, so a new signing key needs a migration release.

## Data protection keychain

A release keeps its secrets in the login keychain until it is built with a provisioning profile:

1. In the Apple Developer portal, create a **Developer ID** provisioning profile for
   `io.kheirallah.hisingen`.
2. Build locally with `PROVISIONING_PROFILE=<path>` and confirm that the app launches and that an
   existing sign-in still works.
3. Save the profile, base64 encoded, as `MACOS_PROVISIONING_PROFILE` in `production-release`.

`Scripts/app-entitlements.sh` stops the build if the profile has expired, is for another app or does
not allow the keychain access group. Keep the profile in every later release: a build without it
cannot read the items that moved, and everyone would have to sign in again. Replace the profile
before it expires.

## Rotating embedded app credentials

The Volvo client ID/secret, VCC API key and Polestar image API key are embedded in
every release build (values are recoverable from the binary by design; see the table
above). Rotation is a release, not a settings change:

1. Rotate or reissue the credential at the provider.
2. Update the production environment secret (`VOLVO_CLIENT_ID`,
   `VOLVO_CLIENT_SECRET`, `VOLVO_VCC_API_KEY`, `POLESTAR_IMAGE_API_KEY`).
3. Ship the next signed release and run `Scripts/validate-release.sh` on its
   artifacts before publishing.

Installed clients pick the new values up with that release. Local builds use
`.env.secrets` through `Scripts/inject-secrets.sh` instead.

## Live integration

Live Account Integration is manual and uses a dedicated test account. It never
selects remote-command suites. Polestar read-only checks complete before the
stream soak begins. Hosted soak duration is an integer from 60 to 1800 seconds;
run longer investigations locally. Discovery and execution counts must be nonzero.

Polestar requires `HISINGEN_TEST_EMAIL` and `HISINGEN_TEST_PASSWORD`; its VIN is
optional. Volvo requires `HISINGEN_TEST_VOLVO_CLIENT_ID`,
`HISINGEN_TEST_VOLVO_CLIENT_SECRET`, `HISINGEN_TEST_VOLVO_VCC_API_KEY` and
`HISINGEN_TEST_VOLVO_REFRESH_TOKEN`; its VIN is optional. If the identity provider
rotates a refresh token, refresh the environment secret through the account's
approved credential process. Disposable runner persistence does not update a saved
GitHub secret. The hosted workflow has not recorded a run, so the first one also tests the credentials. Tests clean their local account state even after failure.
