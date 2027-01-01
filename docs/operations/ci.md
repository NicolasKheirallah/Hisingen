# Continuous integration

Eleven workflows live in `.github/workflows/`: CI, Security, Dependency Review,
Deploy site, Live Account Integration, Auto Release, Retry Main CI, Prepare Release,
Release, Windows, and Close Inactive Issues.

## Required validation

`ci.yml` runs on main pushes, main pull requests, merge groups, and manual dispatch.
A pull request's run is cancelled when a newer push arrives. Non-PR runs use the
commit SHA in their concurrency key, so every main and merge-group commit keeps its run
instead of replacing a still-pending earlier commit. Draft pull
requests skip the native matrix until the `ready_for_review` transition. Ready pull
requests still compile and test both native architectures, but they skip the duplicate
release build and packaging jobs. Main pushes and merge groups run the complete matrix.
The jobs are:

| Job | Contract |
| --- | --- |
| `changes` | Reports whether the diff can affect the app and whether packaging is required. Drafts and documentation-only changes skip native work; pull requests do not repeat release packaging. |
| `portable-checks` | Shared lint, workflow security audit (zizmor), source hygiene, localization, documentation, notices, VIN scoping, contrast, source invariants, updater checks, and release/test-runner regressions. |
| `build-and-test (macos-15)` | Native arm64 build, tests and coverage floor on the deployment baseline. |
| `build-and-test (macos-26)` | x86_64 cross-build on an arm64 runner, with tests run under Rosetta, and the coverage floor on the newer supported runtime. |
| `package-arch (arm64)`, `package-arch (x86_64)` | Each architecture's release binary, built on its own arm64 runner (x86_64 is cross-built) for main, merge-group and manual runs. |
| `package` | Merges the two binaries, builds the ad-hoc app and DMG, validates both and runs the smoke test on main, merge-group and manual runs. |
| `ci-required` | Runs even after failure or cancellation. It accepts the exact selected lane contract from `changes`: selected jobs must succeed and unselected jobs must skip. |

`ci-required` is the only status check the `protect-main` ruleset requires, so jobs can be
renamed or added without touching repository settings. Inspect or re-apply the ruleset with
`python3 Scripts/configure-ci-protection.py --aggregate` (add `--apply` to change it). See
[releases.md](releases.md) for production restrictions.

The required check is not strict against the latest `main` tip. A green pull request can merge
when its own CI passed and GitHub can merge it without conflicts, even if another pull request
advanced `main` afterward. This avoids forcing every open branch to update and rerun CI in a
loop. The merged commit still receives a complete `main` CI run; any conflict or failed merged
integration remains visible on `main` and blocks release reuse.

`workflow_dispatch` runs the native test lanes but skips release packaging. It is a
diagnostic path, not a substitute for a pull request's `ci-required` check.

A failed CI run on a main push is re-run once by Retry Main CI (`retry-main-ci.yml`), failed
jobs only. Auto Release needs a green run on the exact main commit, so a flaky job would
otherwise hold a release until someone re-ran it by hand, usually after main had moved on. The
first attempt's failed jobs are written to the run summary and raised as a warning, so a job that
only passed on retry is visible. Treat that as a bug to fix. A second failure is final.

Release reads the same results: when CI's `ci-required`, both `build-and-test` jobs and
`package` all succeeded for the tagged commit, Release skips its own repeat of the test
suites. A skipped check from a diagnostic or scope-limited rerun is not a new result and does
not replace an earlier applicable success for the same immutable commit. Anything less, and
Release runs the fallback test suites itself.

## Shared local and hosted phases

`Scripts/ci-checks.sh` defines the phases: `portable`, `macos-test`, `build-arch ARCH`
and `package` are what the hosted jobs run, and `macos` runs the test phase plus the
universal package in one go, which is what local CI and Release's dry run use. Workflows and local CI call these scripts rather than copying
the validation commands into multiple places.

```sh
make ci
sh Scripts/ci-local.sh --committed
```

The first command checks the working tree and rejects untracked build inputs.
The second checks an isolated archive of HEAD, so uncommitted changes cannot make
a broken commit appear healthy. Neither command proves the other hosted OS and
architecture lane passes. Local packaging uses a temporary output directory and
prints its location so failures retain diagnostics without deleting existing apps.

The toolchain contract is `.github/ci-toolchain.json`. Blocking hosted jobs pin
Xcode 26.3; they do not silently select a newer installed Xcode. Local compatibility
runs can set `XCODE_VERSION` explicitly. Node, Python, Go and ShellCheck versions
are pinned in the workflows; ShellCheck's downloaded archive has a checked digest.
GitHub supports `queue: max`, which actionlint 1.7.12 does not yet parse. The
shared lint command validates that exact extension and its cancellation contract,
then normalizes only the validated queue field before invoking actionlint. Invalid
values, duplicates, nesting and conflicting cancellation fail behavioral checks;
other workflow diagnostics remain fatal.

SwiftPM repository and binary-artifact caches are keyed by dependency/toolchain
inputs. Compiled products and generated credentials are not shared caches. The
CodeQL job builds the dependencies before the tracer starts, then touches the app
sources so the instrumented build compiles and extracts only this repository's
module.

Line coverage has a committed floor in `.github/coverage-floor.json`. A run below it fails,
and a run two or more points above it prints a reminder. Raise the floor in the change that
adds the tests; it only moves up. The same file lists per-layer floors under `layers`, keyed by
a path prefix inside `Sources/Hisingen/`, so a layer such as the widget service cannot sit near
zero behind a healthy total. A prefix that matches no sources fails the run instead of retiring
its floor silently. The Windows port has no coverage gate yet. `windows.yml` gates
Windows changes separately, with `windows-required` aggregating its jobs the same way
`ci-required` aggregates CI.

## Credential-free tests and packaging

Normal CI sets `HISINGEN_BUILD_CONFIGURATION=fixture`. Secret injection then
ignores local environment files and supplied production API variables, and makes
the same fixture configuration on every regeneration. CodeQL also builds without
production credentials.

The test wrapper discovers tests, applies the execution filters, rejects empty
selection and integration suites leaking into the deterministic set, then records
execution results. `HISINGEN_TEST_OUTPUT_DIR` selects the report directory. xUnit
results, selected-test metadata and execution summaries distinguish discovery from
actual execution; a zero-test or all-disabled run fails.

Tests still use global serialization while shared-resource tests require it.
Timing-sensitive suites use injected clocks and explicit events with cancellation
and bounded failure deadlines. A timeout is a diagnostic bound, not an assertion
that a scheduler must run within a tiny real-time window.

Universal packaging preserves the built app and uses `package-dmg` rather than
rebuilding it. Mandatory artifact validation mounts the DMG, checks the packaged
app's signatures, plist and architectures, compares it with the input app, and
runs `--ci-smoke-test`. That entry path checks resources and Sparkle loading before
creating AppDelegate, opening persistence, or starting account/network activity.

## Diagnostics and security

Build/test jobs upload results and diagnostic files even after failure, with
bounded retention. Their summaries record commit, runner and selected toolchain.
Build failures remain failures when output is piped into a log. `Scripts/test.sh` compiles
the app and test targets once with `swift build --build-tests`, using the run's coverage and
warnings-as-errors flags. Discovery and execution then use `--skip-build`. Discovery must not
build: `swift test list` ignores `--enable-code-coverage`, so letting it compile left
uninstrumented products and forced a second full compile in the run. The compiler output is
kept in `build.log` even when the build fails before tests start, and the log marks the build,
discover and run stages with elapsed seconds.

`security.yml` runs Swift CodeQL on main pushes, on its weekly schedule, and by manual
dispatch. Pull requests do not run this advisory job, because it would compete
with required CI for macOS runners. Its fixture build uses the same pinned Xcode
and enforces an automated TRAP-file extraction floor so silent extractor drops fail fast.
CodeQL is advisory
to publication unless its result is explicitly added to the repository policy;
compilation success alone is not a claim that no security alerts exist.

Dependency Review runs for pull requests and rejects high/critical dependency
findings. Its result and CodeQL's do not gate merging; only `ci-required` does. On a release
pull request that the bot created, Dependency Review shows `action_required` until a maintainer
approves the run, and a queued CodeQL run can take hours to get a macOS runner. Neither holds
the release. Dependabot tracks pinned Actions and Swift dependencies and waits seven days after a release
before proposing it; security updates skip that wait. A bump that moves a pinned version breaks
`check-third-party-notices.py` by design: run it with `--fix` on the branch, then confirm the
package's license and notice texts did not change. The package
includes Sparkle and gRPC/NIO dependencies; see Package.resolved and the
third-party notices for the resolved set.

Source hygiene checks selected committed changes as well as local edits. Its
filename/content patterns are narrow guardrails. GitHub secret scanning and push
protection provide separate token detection; neither is a guarantee that source
contains no credentials.

## Pages and live tests

Pages serves the Volvo OAuth callback and the signed Sparkle appcast. Release
calls the reusable Pages workflow with its verified release artifact and waits
for deployment. The deployment verifier checks byte equality over HTTPS and
availability/length of referenced release assets. The feed's release notes ship in
the same Pages artifact, so the verifier also compares their bytes. A callback-only
main deployment preserves the live feed and its notes instead of restoring a stale
source copy.

Live integration remains manual and separate from deterministic CI. Hosted soak
duration must be 60 through 1800 seconds; longer soaks run locally. Polestar
read-only tests and its soak run sequentially to avoid competing account sessions.
The test wrapper rejects a filter that matches no tests. No ordinary CI job sends
vehicle commands. See [releases.md](releases.md) for account credentials.

To check the six-hour charging comparison against current SE3 electricity prices
and Open-Meteo radiation, run the opt-in test below. It uses fixed central Stockholm
coordinates, a sample solar array and an in-memory price database. It needs no
account or charger. A network outage or a gap in either feed can fail this check.

```sh
sh Scripts/build-lane.sh run --wait 1800 -- env HISINGEN_BUILD_CONFIGURATION=fixture HISINGEN_LIVE_PUBLIC_ENERGY=1 sh Scripts/test.sh --no-parallel --filter PublicEnergyLiveTests
```

## Manual research validators

`audit-polestar-coverage-doc.mjs`, `verify-page-coverage.mjs` and historical design
checks require local research documents or render assets that are intentionally
absent from the committed source tree. Run them manually when working on those
artifacts. Required portable checks operate only on versioned inputs; they do not
turn missing private research files into a hosted CI dependency.
