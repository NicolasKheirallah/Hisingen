#!/usr/bin/env python3
"""Release identity, versioning, checkpoints and publication state."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import platform
import re
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone

SCRIPT_ROOT = Path(__file__).resolve().parent.parent
ROOT = Path(os.environ.get("HISINGEN_RELEASE_SOURCE_ROOT", SCRIPT_ROOT)).resolve()
sys.path.insert(0, str(SCRIPT_ROOT / "Scripts"))
import changelog  # noqa: E402  (Scripts/ is not a package; the path is set just above)
VERSION = re.compile(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\Z")

# The standalone Windows executable is the required fourth download. It has no updater; its
# signing state is conditional, while the signed package channel is appended by the checkpoint.
WINDOWS_ASSET = "Hisingen-win-x64.exe"
WINDOWS_APPINSTALLER = "Hisingen-win-x64.appinstaller"

# Everything a person downloads from a release. The feed, notes and manifest are pipeline
# inputs, not downloads.
PUBLIC_ASSETS = ("Hisingen.dmg", "Hisingen.app.zip", "SHA256SUMS", WINDOWS_ASSET)
CHECKSUMMED_ASSETS = ("Hisingen.dmg", "Hisingen.app.zip")
PUBLICATION_FEED_FILES = ("updates/appcast.xml", "updates/Hisingen.app.md")
MACOS_MANIFEST_FILES = (
    *CHECKSUMMED_ASSETS,
    "SHA256SUMS",
    *PUBLICATION_FEED_FILES,
)

# Check runs that must all have succeeded, from GitHub Actions, on the commit being released
# before Release may skip its own test job.
GITHUB_ACTIONS_APP_ID = 15368
CI_PROOF_CHECKS = ("ci-required", "build-and-test (macos-15)", "build-and-test (macos-26)", "package")
WINDOWS_CI_PROOF_CHECKS = ("windows-required",)
COMBINED_CI_PROOF_CHECKS = (*CI_PROOF_CHECKS, *WINDOWS_CI_PROOF_CHECKS)


def run(*args, check=True, input=None):
    result = subprocess.run(
        args,
        text=True,
        input=input,
        capture_output=True,
        timeout=180,
        encoding="utf-8",
    )
    if check and result.returncode:
        raise RuntimeError(f"{args[0]} {args[1]} failed: {result.stderr.strip()}")
    return result


def run_bytes(*args, check=True):
    result = subprocess.run(args, capture_output=True, timeout=180)
    if check and result.returncode:
        error = result.stderr.decode("utf-8", errors="replace").strip()
        raise RuntimeError(f"{args[0]} {args[1]} failed: {error}")
    return result


def semver(value):
    value = value.removeprefix("v")
    if not VERSION.fullmatch(value):
        raise ValueError("Expected a stable MAJOR.MINOR.PATCH version without leading zeroes")
    return tuple(map(int, value.split(".")))


def version_string(value):
    return ".".join(map(str, value))


def next_version(latest, current, bump="patch"):
    current_parts = semver(current)
    latest_parts = semver(latest) if latest else (0, 0, 0)
    if current_parts < latest_parts:
        raise ValueError("Info.plist version is behind the latest stable tag")
    if bump not in ("patch", "minor", "major"):
        requested = semver(bump)
    elif current_parts > latest_parts:
        requested = current_parts
    elif not latest:
        requested = current_parts
    else:
        major, minor, patch = latest_parts
        requested = {"patch": (major, minor, patch + 1), "minor": (major, minor + 1, 0), "major": (major + 1, 0, 0)}[bump]
    if requested <= latest_parts:
        raise ValueError("New version must be greater than the latest stable release")
    return version_string(requested)


def latest_tag():
    tags = run("git", "tag", "--merged", "origin/main", "--list", "v*").stdout.splitlines()
    valid = [tag for tag in tags if VERSION.fullmatch(tag.removeprefix("v"))]
    return max(valid, key=semver) if valid else None


def plist_at(ref=None):
    data = run_bytes("git", "show", f"{ref}:Resources/Info.plist").stdout if ref else Path("Resources/Info.plist").read_bytes()
    return plistlib.loads(data)


def ensure_build_increases(plist, previous):
    build = str(plist["CFBundleVersion"])
    if not re.fullmatch(r"[1-9][0-9]*", build):
        raise ValueError("CFBundleVersion must be a positive integer")
    if previous and int(build) <= int(previous["CFBundleVersion"]):
        raise ValueError("CFBundleVersion must increase beyond the previous release")


def validate(tag):
    if not tag.startswith("v"):
        raise ValueError("Release tag must start with v")
    semver(tag)
    head = run("git", "rev-parse", "HEAD").stdout.strip()
    tagged = run("git", "rev-parse", f"refs/tags/{tag}^{{commit}}").stdout.strip()
    if head != tagged:
        raise ValueError("Release checkout does not equal the tagged commit")
    # Windows and the shared fixtures are build inputs now that a release also publishes a
    # Windows executable derived from them.
    inputs = ("Sources", "Resources", "Shared/Fixtures", "Windows", "Package.swift", "Package.resolved", "Scripts", ".github", "CHANGELOG.md", "Makefile", "LICENSE", "THIRD_PARTY_NOTICES.md", "site/oauth-callback.html")
    if run("git", "diff", "--quiet", "HEAD", "--", *inputs, check=False).returncode:
        raise ValueError("Tracked release build inputs differ from the tagged commit")
    if run("git", "ls-files", "--others", "--exclude-standard", "--", *inputs).stdout:
        raise ValueError("Untracked release build inputs are not part of the tagged commit")
    run("git", "merge-base", "--is-ancestor", head, "origin/main")
    plist = plist_at()
    if plist["CFBundleShortVersionString"] != tag[1:]:
        raise ValueError("Tag and Info.plist versions differ")
    release_notes = Path("CHANGELOG.md").read_text(encoding="utf-8")
    if not re.search(rf"^## \[{re.escape(tag[1:])}\](?:\s|$)", release_notes, re.M):
        raise ValueError("CHANGELOG.md does not contain this release")
    earlier = [t for t in run("git", "tag", "--merged", "HEAD", "--list", "v*").stdout.splitlines() if VERSION.fullmatch(t[1:]) and semver(t) < semver(tag)]
    previous = max(earlier, key=semver) if earlier else None
    ensure_build_increases(plist, plist_at(previous) if previous else None)
    return head


def bring_release_branch_up_to_date(branch, version):
    run("git", "fetch", "origin", f"+refs/heads/{branch}:refs/remotes/origin/{branch}")
    if run("git", "merge-base", "--is-ancestor", "origin/main", f"origin/{branch}", check=False).returncode == 0:
        return
    run("git", "checkout", "-q", "-B", branch, f"origin/{branch}")
    run("git", "config", "user.name", "github-actions[bot]")
    run("git", "config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    try:
        merged = run("git", "merge", "--no-commit", "--no-ff", "origin/main", check=False)
        if merged.returncode:
            raise ValueError(
                f"{branch} could not be merged with main. Resolve conflicts on the release branch, "
                "or close the release pull request and delete its remote branch before preparing again."
            )
        if changelog.assemble(version, Path("CHANGELOG.md"), Path("changelog.d")):
            run("git", "add", "-u", "--", "CHANGELOG.md", "changelog.d")
        run("git", "commit", "-m", f"merge: origin/main into {branch}")
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError):
        run("git", "merge", "--abort", check=False)
        raise
    run("git", "push", "origin", f"HEAD:refs/heads/{branch}")


def prepare(bump):
    if run("git", "status", "--porcelain=v1").stdout:
        raise ValueError("Release preparation requires a clean checkout")
    if run("git", "rev-parse", "HEAD").stdout != run("git", "rev-parse", "origin/main").stdout:
        raise ValueError("Release preparation must start at current origin/main")
    current = plist_at()
    latest = latest_tag()
    version = next_version(latest, current["CFBundleShortVersionString"], bump)
    branch = f"release/v{version}"
    existing = run("git", "ls-remote", "--heads", "origin", f"refs/heads/{branch}").stdout.strip()
    if not existing:
        current["CFBundleShortVersionString"] = version
        current["CFBundleVersion"] = str(int(current["CFBundleVersion"]) + 1)
        text = Path("CHANGELOG.md").read_text(encoding="utf-8")
        heading = f"## [{version}] - {datetime.now(timezone.utc).date()}"
        if not re.search(rf"^## \[{re.escape(version)}\](?:\s|$)", text, re.M):
            if "## [Unreleased]" in text:
                text = text.replace("## [Unreleased]", heading, 1)
            elif changelog.fragment_paths(Path("changelog.d")):
                # The fragments are the notes; commit subjects would only repeat them.
                match = re.search(r"^## \[", text, re.M)
                pos = match.start() if match else len(text)
                text = text[:pos] + f"{heading}\n\n" + text[pos:]
            else:
                commits = run("git", "log", "--format=%s", f"{latest}..HEAD" if latest else "HEAD").stdout.splitlines()
                notes = "\n".join(f"- {line}" for line in commits if not line.startswith("chore(release):"))
                entry = f"{heading}\n\n### Changed\n\n{notes}\n\n"
                match = re.search(r"^## \[", text, re.M)
                pos = match.start() if match else len(text)
                text = text[:pos] + entry + text[pos:]
        run("git", "checkout", "-b", branch)
        Path("Resources/Info.plist").write_bytes(plistlib.dumps(current, sort_keys=False))
        Path("CHANGELOG.md").write_text(text, encoding="utf-8")
        changelog.assemble(version, Path("CHANGELOG.md"), Path("changelog.d"))
        run("git", "config", "user.name", "github-actions[bot]")
        run("git", "config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
        staged = ["Resources/Info.plist", "CHANGELOG.md"]
        if run("git", "ls-files", "changelog.d").stdout.strip():
            staged.append("changelog.d")  # records the removed fragments
        run("git", "add", "-A", *staged)
        run("git", "commit", "-m", f"chore(release): prepare v{version}")
        run("git", "push", "--set-upstream", "origin", f"HEAD:refs/heads/{branch}")
    else:
        bring_release_branch_up_to_date(branch, version)
    prs = json.loads(run("gh", "pr", "list", "--head", branch, "--base", "main", "--state", "open", "--json", "url").stdout)
    if not prs:
        run("gh", "pr", "create", "--base", "main", "--head", branch, "--title", f"chore(release): prepare v{version}", "--body", f"Prepare v{version}. After this pull request passes CI and merges, Auto Release tags the tested main commit and dispatches production release.")
    # GITHUB_TOKEN-created branches and PRs need explicit checks.
    run("gh", "workflow", "run", "ci.yml", "--ref", branch)
    run("gh", "workflow", "run", "security.yml", "--ref", branch)
    print(f"Release pull request ready: {branch}")


def auto():
    expected = os.environ["CI_HEAD_SHA"]
    head = run("git", "rev-parse", "HEAD").stdout.strip()
    current_main = run("git", "ls-remote", "origin", "refs/heads/main").stdout.split()[0]
    if head != expected or head != current_main:
        print("Release skipped: a newer main commit exists")
        return
    if run("git", "status", "--porcelain=v1").stdout:
        raise ValueError("Auto release requires a clean checkout")
    if "[skip release]" in run("git", "log", "-1", "--format=%B").stdout:
        print("Release skipped by commit")
        return
    latest = latest_tag()
    current = plist_at()["CFBundleShortVersionString"]
    if latest and semver(current) < semver(latest):
        raise ValueError("Info.plist version is behind the latest stable release")
    tag = f"v{current}"
    if not latest or semver(current) > semver(latest):
        existing = run("git", "rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}", check=False)
        if existing.returncode == 0 and existing.stdout.strip() != head:
            raise ValueError("Release tag already points to another commit")
        timeout = int(os.environ.get("CI_PROOF_TIMEOUT_SECONDS", "2400"))
        interval = int(os.environ.get("CI_PROOF_POLL_SECONDS", "20"))
        wait_for_combined_ci_proof(expected, timeout, interval)
        # Polling can consume long enough for main to advance. Never tag from a stale SHA.
        current_main = run("git", "ls-remote", "origin", "refs/heads/main").stdout.split()[0]
        if head != expected or head != current_main:
            print("Release skipped: main advanced while exact-SHA CI proof was pending")
            return
        if existing.returncode:
            run("git", "tag", "-a", tag, "-m", f"Release {tag}", head)
            validate(tag)
            run("git", "push", "origin", f"refs/tags/{tag}")
        validate(tag)
        run("gh", "workflow", "run", "release.yml", "--ref", "main", "-f", f"tag={tag}")
        print(f"Release dispatched for tested commit {head}: {tag}")
        return
    existing = run("git", "rev-parse", f"refs/tags/{tag}^{{commit}}").stdout.strip()
    if existing == head:
        release = run("gh", "release", "view", tag, "--json", "isDraft", check=False)
        if release.returncode or json.loads(release.stdout)["isDraft"]:
            timeout = int(os.environ.get("CI_PROOF_TIMEOUT_SECONDS", "2400"))
            interval = int(os.environ.get("CI_PROOF_POLL_SECONDS", "20"))
            wait_for_combined_ci_proof(expected, timeout, interval)
            current_main = run("git", "ls-remote", "origin", "refs/heads/main").stdout.split()[0]
            if head != expected or head != current_main:
                print("Release skipped: main advanced while exact-SHA CI proof was pending")
                return
            run("gh", "workflow", "run", "release.yml", "--ref", "main", "-f", f"tag={tag}")
            print(f"Release dispatch resumed: {tag}")
        else:
            print("Release already published")
        return
    prepare("patch")


def digest(path):
    with Path(path).open("rb") as stream:
        if hasattr(hashlib, "file_digest"):
            return hashlib.file_digest(stream, "sha256").hexdigest()
        value = hashlib.sha256()
        while chunk := stream.read(1024 * 1024):
            value.update(chunk)
        return value.hexdigest()


def create_manifest(path, tag, files):
    sha = validate(tag)
    if len({Path(f).name for f in files}) != len(files):
        raise ValueError("Artifact basenames must be unique")
    toolchain = {"developer_dir": os.environ.get("DEVELOPER_DIR", ""), "architecture": platform.machine()}
    if toolchain["developer_dir"]:
        toolchain.update(xcode=run("xcodebuild", "-version").stdout.strip(), swift=run("swift", "--version").stdout.strip(), sdk=run("xcrun", "--sdk", "macosx", "--show-sdk-version").stdout.strip())
    data = {"schema": 1, "tag": tag, "source_sha": sha, "version": tag[1:], "build": str(plist_at()["CFBundleVersion"]), "files": {str(f): digest(f) for f in files}, "toolchain": toolchain}
    Path(path).write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def verify_manifest(path, tag):
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if data["schema"] != 1 or data["tag"] != tag or data["source_sha"] != validate(tag):
        raise ValueError("Checkpoint identity does not match the release source")
    if data["build"] != str(plist_at()["CFBundleVersion"]) or data["version"] != tag[1:]:
        raise ValueError("Checkpoint version/build does not match source")
    if not data["files"]:
        raise ValueError("Empty checkpoint manifest")
    for name, expected in data["files"].items():
        file = Path(name)
        if file.is_absolute() or ".." in file.parts:
            raise ValueError("Checkpoint path escapes artifact directory")
        if file.is_symlink() or digest(file) != expected:
            raise ValueError(f"Checkpoint digest mismatch: {name}")
    return data


def validate_windows_asset_names(tag, names):
    """Return the approved public Windows asset order, rejecting mixed channels."""
    if not names or len(set(names)) != len(names):
        raise ValueError("Windows checkpoint must contain a nonempty unique asset set")
    if any(Path(name).name != name for name in names):
        raise ValueError("Windows checkpoint asset paths must be basenames")
    expected_sbom = f"Hisingen-windows-{tag[1:]}-sbom.spdx.json"
    expected_msix = f"Hisingen-win-x64-{tag[1:]}.0.msix"
    if WINDOWS_ASSET not in names:
        raise ValueError("Windows checkpoint is missing the x64 standalone executable")
    unexpected = [
        name for name in names
        if name not in (WINDOWS_ASSET, expected_sbom, expected_msix, WINDOWS_APPINSTALLER)
    ]
    if any(name.startswith("Hisingen-win-arm64") for name in names):
        raise ValueError(
            "ARM64 release artifacts are blocked until real-hardware acceptance is recorded"
        )
    if unexpected:
        raise ValueError("Windows checkpoint contains unexpected assets: " + ", ".join(unexpected))
    has_package = expected_msix in names
    has_feed = WINDOWS_APPINSTALLER in names
    if has_package != has_feed:
        raise ValueError("A signed MSIX and its stable App Installer descriptor must be staged together")
    if expected_sbom not in names:
        # Local -NoCheckpoint and checkpoint-only callers can omit the release SBOM.
        # Release staging below explicitly requires it.
        pass
    order = [
        name for name in (WINDOWS_ASSET, expected_sbom, expected_msix, WINDOWS_APPINSTALLER)
        if name in names
    ]
    return tuple(order)


def create_windows_manifest(path, tag, *files):
    """Bind approved Windows artifacts to the exact release commit."""
    sha = validate(tag)
    names = validate_windows_asset_names(tag, tuple(Path(file).name for file in files))
    file_map = {}
    for file in files:
        name = Path(file).name
        path_value = Path(file)
        if path_value.is_symlink() or not path_value.is_file():
            raise ValueError("Windows checkpoint input is missing or is a symlink: " + str(file))
        file_map[name] = digest(file)
    data = {
        "schema": 2,
        "tag": tag,
        "source_sha": sha,
        "version": tag[1:],
        "files": file_map,
        "public_assets": list(names),
        "architectures": ["x64"],
        "arm64_release_policy": "blocked pending recorded real-hardware validation",
        "toolchain": {"architecture": platform.machine()},
    }
    Path(path).write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def verify_windows_manifest(path, tag, *files):
    """Check that staged Windows artifacts are the ones built from the validated tag."""
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if data.get("schema") != 2 or data.get("tag") != tag or data.get("source_sha") != validate(tag) or data.get("version") != tag[1:]:
        raise ValueError("Windows checkpoint identity does not match the release source")
    names = tuple(data.get("files", {}))
    validate_windows_asset_names(tag, names)
    if data.get("public_assets") != list(validate_windows_asset_names(tag, names)):
        raise ValueError("Windows checkpoint public asset order is not canonical")
    if data.get("architectures") != ["x64"] or "real-hardware" not in data.get("arm64_release_policy", ""):
        raise ValueError("Windows checkpoint architecture policy is not x64-only")
    if files:
        supplied = tuple(Path(file).name for file in files)
        if set(supplied) != set(names):
            raise ValueError("Windows checkpoint file set differs from the restored artifact set")
        candidates = {Path(file).name: Path(file) for file in files}
    else:
        candidates = {name: Path(name) for name in names}
    for name, expected in data["files"].items():
        file = candidates.get(name)
        if file is None or file.is_symlink() or not file.is_file() or digest(file) != expected:
            raise ValueError(f"Windows artifact digest mismatch: {name}")
    return data


def verify_macos_checksum_file(path):
    """Verify the notarized checkpoint's two-line macOS checksum file."""
    entries = []
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        if not line:
            raise ValueError("SHA256SUMS contains a blank line")
        match = re.fullmatch(r"([0-9a-f]{64})  ([^/\\\\]+)", line)
        if not match or not match.group(2):
            raise ValueError("SHA256SUMS has an invalid entry")
        entries.append(match.groups())
    expected_names = tuple(CHECKSUMMED_ASSETS)
    if tuple(name for _, name in entries) != expected_names:
        raise ValueError(
            "Restored SHA256SUMS must contain exactly the two notarized macOS downloads"
        )
    for expected, name in entries:
        if not Path(name).is_file() or Path(name).is_symlink() or digest(name) != expected:
            raise ValueError(f"Restored SHA256SUMS does not match notarized asset: {name}")
    return entries


def stage_windows(tag, checkpoint):
    """Fold approved Windows artifacts into the immutable publication transaction."""
    macos = verify_manifest("release-manifest.json", tag)
    expected_macos_files = set(MACOS_MANIFEST_FILES)
    restored_macos_files = set(macos["files"])
    if restored_macos_files != expected_macos_files:
        missing = sorted(expected_macos_files - restored_macos_files)
        unexpected = sorted(restored_macos_files - expected_macos_files)
        raise ValueError(
            "Restored macOS release manifest has the wrong publication set; "
            f"missing={missing}, unexpected={unexpected}"
        )
    if "public_assets" in macos or "windows" in macos:
        raise ValueError("Restored macOS release manifest is already extended or was replaced")
    verify_macos_checksum_file("SHA256SUMS")

    data = verify_windows_manifest(checkpoint, tag)
    expected_sbom = f"Hisingen-windows-{tag[1:]}-sbom.spdx.json"
    if expected_sbom not in data["public_assets"]:
        raise ValueError("Release Windows checkpoint is missing its generated SPDX SBOM")
    windows_assets = tuple(data["public_assets"])
    checksummed = (*CHECKSUMMED_ASSETS, *windows_assets)
    missing = [name for name in checksummed if not Path(name).is_file()]
    if missing:
        raise ValueError("Missing publication assets: " + ", ".join(missing))
    lines = [f"{digest(name)}  {Path(name).name}" for name in checksummed]
    Path("SHA256SUMS").write_text("\n".join(lines) + "\n", encoding="utf-8")
    final = dict(macos)
    final["files"] = dict(macos["files"])
    final["files"]["SHA256SUMS"] = digest("SHA256SUMS")
    for name in windows_assets:
        final["files"][name] = digest(name)
    final["public_assets"] = [
        "Hisingen.dmg",
        "Hisingen.app.zip",
        "SHA256SUMS",
        *windows_assets,
    ]
    final["windows"] = {
        "source_sha": data["source_sha"],
        "architectures": data["architectures"],
        "arm64_release_policy": data["arm64_release_policy"],
        "signed_msix_channel": "enabled" if WINDOWS_APPINSTALLER in windows_assets else "disabled",
    }
    Path("release-manifest.json").write_text(
        json.dumps(final, indent=2) + "\n",
        encoding="utf-8",
    )
    verify_manifest("release-manifest.json", tag)
    absent = [name for name in final["public_assets"] if name not in final["files"]]
    if absent:
        raise ValueError("Publication manifest is missing assets: " + ", ".join(absent))
    print("Staged approved Windows artifacts and refreshed checksums for " + tag)


def published_versions():
    tags = run("gh", "api", "--paginate", "repos/{owner}/{repo}/releases?per_page=100", "--jq", ".[] | select(.draft == false and .prerelease == false) | .tag_name").stdout.splitlines()
    return [tag for tag in tags if VERSION.fullmatch(tag.removeprefix("v"))]


def monotonic(tag):
    semver(tag)
    published = published_versions()
    if published and semver(tag) < max(map(semver, published)):
        raise ValueError("A newer version is already published; refusing distribution rollback")


def check_runs_for_commit(sha):
    if not re.fullmatch(r"[0-9a-f]{40}", sha):
        raise ValueError("CI proof needs a full commit SHA")
    listing = run(
        "gh",
        "api",
        "--paginate",
        f"repos/{{owner}}/{{repo}}/commits/{sha}/check-runs?per_page=100",
        "--jq",
        ".check_runs[] | {id, name, status, conclusion, started_at, completed_at, app: .app.id}",
    ).stdout
    return [json.loads(line) for line in listing.splitlines() if line.strip()]


def windows_workflow_runs_for_commit(sha):
    if not re.fullmatch(r"[0-9a-f]{40}", sha):
        raise ValueError("Windows CI proof needs a full commit SHA")
    listing = run(
        "gh",
        "api",
        "--paginate",
        f"repos/{{owner}}/{{repo}}/actions/workflows/windows.yml/runs?head_sha={sha}&per_page=100",
        "--jq",
        ".workflow_runs[] | {id, status, conclusion, run_attempt, "
        "created_at, updated_at, head_sha}",
    ).stdout
    return [json.loads(line) for line in listing.splitlines() if line.strip()]


def newest_checks(check_runs, required):
    newest = {}
    for check in check_runs:
        if check.get("app") != GITHUB_ACTIONS_APP_ID or check.get("name") not in required:
            continue
        # A skipped check in a diagnostic or scope-limited run did not inspect the commit.
        # It must not replace an older applicable result for the same immutable SHA.
        if check.get("conclusion") == "skipped":
            continue
        order = (
            check.get("started_at") or check.get("completed_at") or "",
            check.get("id") or 0,
        )
        previous = newest.get(check["name"])
        previous_order = (
            previous.get("started_at") or previous.get("completed_at") or "",
            previous.get("id") or 0,
        ) if previous else ("", 0)
        if order > previous_order:
            newest[check["name"]] = check
    return newest


def ci_proof_for(check_runs, required):
    newest = newest_checks(check_runs, required)
    return all(
        newest.get(name, {}).get("status", "completed")
        == "completed" and newest.get(name, {}).get("conclusion") == "success"
        for name in required
    )


def ci_proof_from(check_runs):
    return ci_proof_for(check_runs, CI_PROOF_CHECKS)


def windows_ci_proof_from(check_runs):
    return ci_proof_for(check_runs, WINDOWS_CI_PROOF_CHECKS)


def ci_proof(sha):
    """True when every required macOS CI check on `sha` has a newest green result."""
    return ci_proof_from(check_runs_for_commit(sha))


def windows_ci_proof(sha):
    """Require a newest green Windows aggregate on the exact commit."""
    return windows_ci_proof_from(check_runs_for_commit(sha))


def combined_ci_proof_state_from(check_runs, windows_workflow_runs=()):
    """Classify exact-SHA release proof as success, pending, failed or missing."""
    required = COMBINED_CI_PROOF_CHECKS
    newest = newest_checks(check_runs, required)
    state_by_check = {}
    for name in required:
        check = newest.get(name)
        if check is None:
            state_by_check[name] = "missing"
            continue
        status = check.get("status")
        conclusion = check.get("conclusion")
        if status != "completed" and conclusion is None:
            state_by_check[name] = "pending"
        elif conclusion == "success":
            state_by_check[name] = "success"
        else:
            state_by_check[name] = "failed"

    if state_by_check["windows-required"] == "missing":
        latest_run = None
        latest_order = ("", 0, 0)
        for workflow_run in windows_workflow_runs:
            order = (
                workflow_run.get("updated_at") or workflow_run.get("created_at") or "",
                workflow_run.get("run_attempt") or 0,
                workflow_run.get("id") or 0,
            )
            if order > latest_order:
                latest_order = order
                latest_run = workflow_run
        if latest_run is not None:
            if latest_run.get("status") != "completed":
                state_by_check["windows-required"] = "pending"
            elif latest_run.get("conclusion") != "success":
                state_by_check["windows-required"] = "failed"

    if "failed" in state_by_check.values():
        state = "failed"
    elif "pending" in state_by_check.values():
        state = "pending"
    elif "missing" in state_by_check.values():
        state = "missing"
    else:
        state = "success"
    return state, state_by_check


def combined_ci_proof_state(sha):
    return combined_ci_proof_state_from(
        check_runs_for_commit(sha),
        windows_workflow_runs_for_commit(sha),
    )


def require_combined_ci_proof(sha):
    """Fail closed unless every exact-SHA macOS and Windows release check is green."""
    state, details = combined_ci_proof_state(sha)
    if state != "success":
        raise ValueError(
            f"Combined exact-SHA CI proof is {state}: "
            + json.dumps(details, sort_keys=True)
        )
    return details


def wait_for_combined_ci_proof(
    sha,
    timeout_seconds=2400,
    interval_seconds=20,
):
    """Bounded exact-SHA wait for complete macOS and Windows release proof."""
    if not re.fullmatch(r"[0-9a-f]{40}", sha):
        raise ValueError("Combined CI proof needs a full commit SHA")
    timeout_seconds = int(timeout_seconds)
    interval_seconds = int(interval_seconds)
    if timeout_seconds <= 0 or interval_seconds <= 0:
        raise ValueError("CI proof timeout and polling interval must be positive")
    deadline = time.monotonic() + timeout_seconds
    last = None
    while True:
        last = combined_ci_proof_state(sha)
        state, details = last
        if state == "success":
            return details
        if state == "failed":
            raise ValueError(
                "Combined exact-SHA CI proof failed: " + json.dumps(details, sort_keys=True)
            )
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError(
                f"Combined exact-SHA CI proof timed out while {state}: "
                + json.dumps(details, sort_keys=True)
            )
        time.sleep(min(interval_seconds, remaining))


def release_notes_header(public_assets=None):
    assets = tuple(public_assets or PUBLIC_ASSETS)
    windows_extra = ""
    if WINDOWS_APPINSTALLER in assets:
        executable_signature = (
            "The Windows executable is Authenticode-signed and timestamped with the same "
            "production identity used by the MSIX."
        )
    else:
        executable_signature = (
            "The Windows executable is unsigned and has no trusted publisher signature."
        )
    if any(name.endswith("-sbom.spdx.json") for name in assets):
        windows_extra += (
            "\nThe Windows SPDX SBOM is generated from the locked NuGet restore for this exact "
            "commit. It inventories dependencies; it is not an audit or a hardware-validation record."
        )
    if WINDOWS_APPINSTALLER in assets:
        windows_extra += (
            "\nThis release also includes a signed, versioned x64 MSIX and the stable App "
            "Installer descriptor. The signature and timestamp must validate, and package/feed "
            "hosting must be operated and tested separately."
        )
    names = ", ".join(f"`{name}`" for name in assets)
    return f"""## Verify your download

This release contains: {names}. `SHA256SUMS` covers every downloadable binary and package.

Run these in the folder holding the files you downloaded.

```sh
# Checksum, for the file you downloaded
grep Hisingen.dmg SHA256SUMS | shasum -a 256 -c -

# Build provenance, signed by GitHub Actions for this repository
gh attestation verify Hisingen.dmg --owner NicolasKheirallah

# Developer ID signature and Apple notarization ticket
xcrun stapler validate Hisingen.dmg
spctl -a -t open --context context:primary-signature -vv Hisingen.dmg
```

For `Hisingen.app.zip`, use its name in the commands above, unzip it, then run `spctl -a -t exec -vv Hisingen.app`.

On Windows, check the executable in PowerShell:

```powershell
(Get-FileHash -Algorithm SHA256 Hisingen-win-x64.exe).Hash.ToLowerInvariant()
gh attestation verify Hisingen-win-x64.exe --owner NicolasKheirallah
```

Compare the hash with its line in `SHA256SUMS`. The Windows executable is a self-contained
single file: it bundles the .NET and Windows App SDK runtimes, and needs no installer.
{executable_signature} It has no updater or registered protocol handler in standalone form, so sign-in
callbacks and automatic updates are not available to it. ARM64 is not advertised as a release
architecture until real-hardware acceptance is recorded.{windows_extra}
"""


def publish(tag):
    data = verify_manifest("release-manifest.json", tag)
    require_combined_ci_proof(data["source_sha"])
    public_assets = tuple(data.get("public_assets", PUBLIC_ASSETS))
    missing = [name for name in PUBLIC_ASSETS if name not in public_assets or name not in data["files"]]
    if missing:
        raise ValueError("Release manifest is missing public assets: " + ", ".join(missing))
    if len(set(public_assets)) != len(public_assets):
        raise ValueError("Release manifest has duplicate public assets")
    if WINDOWS_ASSET in public_assets:
        core = {"Hisingen.dmg", "Hisingen.app.zip", "SHA256SUMS"}
        windows_assets = tuple(
            name for name in public_assets if name not in core
        )
        if set(public_assets) - (core | set(windows_assets)):
            raise ValueError("Release manifest public asset allowlist was not respected")
        validate_windows_asset_names(tag, windows_assets)
    monotonic(tag)
    found = run("gh", "release", "view", tag, "--json", "isDraft,assets", check=False)
    if found.returncode:
        if "not found" not in found.stderr.lower() and "404" not in found.stderr:
            raise RuntimeError(found.stderr)
        run("gh", "release", "create", tag, "--verify-tag", "--draft", "--title", tag, "--generate-notes", "--notes", release_notes_header(public_assets))
        is_draft, existing = True, []
    else:
        details = json.loads(found.stdout)
        is_draft, existing = details["isDraft"], [asset["name"] for asset in details.get("assets", [])]
    files = list(public_assets)
    if is_draft:
        for name in existing:
            if name not in public_assets:
                run("gh", "release", "delete-asset", tag, name, "--yes")
        run("gh", "release", "upload", tag, *files, "--clobber")
    with tempfile.TemporaryDirectory(prefix="hisingen-published-") as temp:
        run("gh", "release", "download", tag, "--dir", temp)
        if is_draft:
            unexpected = sorted(path.name for path in Path(temp).iterdir() if path.name not in public_assets)
            if unexpected:
                raise ValueError("Draft release has unexpected assets: " + ", ".join(unexpected))
        for file in files:
            published = Path(temp) / Path(file).name
            if not published.is_file() or digest(published) != digest(file):
                raise ValueError(f"Published asset differs from checkpoint: {file}")
    if is_draft:
        monotonic(tag)
        run("gh", "release", "edit", tag, "--draft=false", "--latest")
    print(f"Verified complete release: {tag}")


def notarize(artifact):
    artifact = Path(artifact)
    state_dir = Path(os.environ.get("NOTARY_STATE_DIR", "releases/notary-state"))
    state_dir.mkdir(parents=True, exist_ok=True)
    if artifact.is_dir():
        archive = Path(os.environ.get("NOTARY_SUBMISSION_ARCHIVE", str(state_dir / f"{artifact.name}.zip")))
        if not os.environ.get("NOTARY_SUBMISSION_ARCHIVE"):
            run("ditto", "-c", "-k", "--keepParent", str(artifact), str(archive))
    else:
        archive = artifact
    archive_sha = digest(archive)
    state_file = state_dir / f"{artifact.name}.json"
    credential_names = ("NOTARY_APPLE_ID", "NOTARY_TEAM_ID", "NOTARY_APP_PASSWORD")
    auth = ["--apple-id", os.environ["NOTARY_APPLE_ID"], "--team-id", os.environ["NOTARY_TEAM_ID"], "--password", os.environ["NOTARY_APP_PASSWORD"]] if all(os.environ.get(name) for name in credential_names) else ["--keychain-profile", os.environ.get("NOTARYTOOL_PROFILE", "hisingen-notary")]

    def request(operation, *values):
        try:
            result = subprocess.run(
                ["xcrun", "notarytool", operation, *values, *auth, "--output-format", "json"],
                capture_output=True,
                text=True,
                timeout=180,
                encoding="utf-8",
            )
        except subprocess.TimeoutExpired:
            return subprocess.CompletedProcess([], 124, "", "network timeout"), {}
        try:
            payload = json.loads(result.stdout)
        except json.JSONDecodeError:
            payload = {}
        return result, payload

    state = json.loads(state_file.read_text(encoding="utf-8")) if state_file.exists() else {}
    if artifact.is_file() and state.get("accepted_sha256") == archive_sha:
        run("sh", "Scripts/stapler-validate.sh", str(artifact))
        run("spctl", "--assess", "--type", "open", "--context", "context:primary-signature", "--verbose=2", str(artifact))
        print(f"Previously notarized checkpoint verified: {artifact}")
        return
    if state.get("sha256") != archive_sha:
        state = {"sha256": archive_sha}
    if not state.get("id"):
        for attempt in range(3):
            result, payload = request("submit", str(archive))
            if payload.get("id"):
                state["id"] = payload["id"]
                state_file.write_text(
                    json.dumps(state, indent=2) + "\n",
                    encoding="utf-8",
                )
                break
            transient = any(word in result.stderr.lower() for word in ("network", "connection", "timed out", "temporarily", "http 5"))
            if not transient or attempt == 2:
                raise RuntimeError("Notarization submission failed before returning a request ID")
            time.sleep(10 * (attempt + 1))
    request_id = state["id"]
    print(f"Notary request: {request_id}", flush=True)
    deadline = time.monotonic() + 1200
    while time.monotonic() < deadline:
        result, payload = request("info", request_id)
        status = payload.get("status")
        if status:
            (state_dir / f"{artifact.name}-status.json").write_text(
                json.dumps(payload, indent=2) + "\n",
                encoding="utf-8",
            )
        if status == "Accepted":
            break
        if status in ("Invalid", "Rejected"):
            log_result, log = request("log", request_id)
            if log_result.returncode == 0:
                (state_dir / f"{artifact.name}-rejection.json").write_text(
                    json.dumps(log, indent=2) + "\n",
                    encoding="utf-8",
                )
            raise ValueError(f"Apple rejected notarization request {request_id}; see notary diagnostics")
        if result.returncode and not any(word in result.stderr.lower() for word in ("network", "connection", "timed out", "temporarily", "http 5")):
            raise RuntimeError(f"Notary request lookup failed for {request_id}")
        time.sleep(15)
    else:
        raise RuntimeError(f"Notarization wait exceeded 20 minutes; resume request {request_id}")
    run("sh", "Scripts/stapler-staple.sh", str(artifact))
    if artifact.is_dir():
        run("spctl", "--assess", "--type", "execute", "--verbose=2", str(artifact))
    else:
        run("spctl", "--assess", "--type", "open", "--context", "context:primary-signature", "--verbose=2", str(artifact))
        state["accepted_sha256"] = digest(artifact)
        state_file.write_text(json.dumps(state, indent=2) + "\n", encoding="utf-8")
    print(f"Notarized and assessed: {artifact}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=(
        "validate", "prepare", "auto", "manifest", "verify-manifest", "windows-manifest",
        "verify-windows-manifest", "stage-windows", "monotonic", "publish", "notarize",
        "ci-proof", "windows-ci-proof", "combined-ci-proof", "wait-combined-ci-proof",
    ))
    parser.add_argument("values", nargs="*")
    args = parser.parse_args()
    os.chdir(ROOT)
    if args.command == "validate":
        print(validate(*args.values))
    elif args.command == "prepare":
        prepare(args.values[0] if args.values else "patch")
    elif args.command == "auto":
        auto()
    elif args.command == "manifest":
        create_manifest(args.values[0], args.values[1], args.values[2:])
    elif args.command == "verify-manifest":
        verify_manifest(*args.values)
    elif args.command == "windows-manifest":
        create_windows_manifest(*args.values)
    elif args.command == "verify-windows-manifest":
        verify_windows_manifest(*args.values)
    elif args.command == "stage-windows":
        stage_windows(*args.values)
    elif args.command == "monotonic":
        monotonic(*args.values)
    elif args.command == "publish":
        publish(*args.values)
    elif args.command == "notarize":
        notarize(*args.values)
    elif args.command == "ci-proof":
        # Anything short of a clear green result means "run the tests", never "block the release".
        try:
            proven = ci_proof(*args.values)
        except (RuntimeError, ValueError, subprocess.TimeoutExpired) as error:
            print(f"No CI proof available: {error}", file=sys.stderr)
            proven = False
        print("true" if proven else "false")
    elif args.command == "windows-ci-proof":
        if not windows_ci_proof(*args.values):
            raise ValueError(
                "Release refused: no newest green windows-required check exists for this exact SHA"
            )
        print("true")
    elif args.command == "combined-ci-proof":
        require_combined_ci_proof(*args.values)
        print("success")
    elif args.command == "wait-combined-ci-proof":
        wait_for_combined_ci_proof(*args.values)
        print("success")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, RuntimeError, KeyError, OSError, subprocess.TimeoutExpired) as error:
        print(f"Release refused: {error}", file=sys.stderr)
        sys.exit(1)
