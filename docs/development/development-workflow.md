# Development workflow

How a change moves from idea to pull request. [CONTRIBUTING.md](../../CONTRIBUTING.md) has the contribution rules, and [Getting started](getting-started.md) covers setup.

1. Read the page for the area you will change. If it disagrees with the code, the code is correct, and the page needs a fix in the same pull request.
2. Make the provider or domain change. See [Adding a vehicle feature](adding-a-feature.md) for the order.
3. Add or update a sanitized fixture in `Tests/HisingenTests/Fixtures/`, and a test for the behaviour.
4. Update the interface, if users see the change.
5. Update the documentation and add a [changelog fragment](../../changelog.d/README.md).
6. Validate locally.

## Local validation

Install the pre-commit hook once in each clone:

```bash
make hooks
```

The hook checks what the staged files can affect: localization keys, untranslated text and Markdown links. It takes about two seconds. `HISINGEN_SKIP_HOOKS=1 git commit` skips it once, and CI runs the same checks.

Before you open a pull request, run the full local CI:

```bash
make ci
```

`make ci` runs the portable checks, the build, the deterministic tests and packaging. For a quicker check while you work, run a single suite:

```bash
sh Scripts/build-lane.sh run --wait 1800 -- env HISINGEN_BUILD_CONFIGURATION=fixture sh Scripts/test.sh --skip Live --no-parallel --filter VehicleCapabilityTests
```

The build lane stops several worktrees on one Mac from compiling at the same time. See [Sharing a machine](../operations/build.md#sharing-a-machine).

If text in the interface cannot have a translation key yet, `node Scripts/verify-l10n-usage.mjs --update-baseline` updates the baseline of known exceptions. It only removes entries, so new text always needs a key.

## Pull requests

Keep each pull request to one change. Commit subjects follow `feat(area): summary` or `fix(area): summary`. CI must pass before a merge. See [Continuous integration](../operations/ci.md).

Report unrelated problems in an issue, or add them to [Technical debt](../architecture/technical-debt.md). Do not fix them in the same pull request.
