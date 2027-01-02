#!/usr/bin/env python3
"""Behavioral release regressions using disposable Git repositories and API fakes."""
from contextlib import contextmanager
from datetime import datetime
import importlib.util
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location("release_support", ROOT / "Scripts/release-support.py")
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


def result(stdout="", returncode=0, stderr=""):
    return subprocess.CompletedProcess([], returncode, stdout, stderr)


@contextmanager
def repository(version="1.1.0", build="2"):
    with tempfile.TemporaryDirectory() as temp:
        previous = Path.cwd()
        os.chdir(temp)
        try:
            subprocess.run(["git", "init", "-q"], check=True)
            subprocess.run(["git", "config", "user.name", "Release tests"], check=True)
            subprocess.run(["git", "config", "user.email", "tests@example.invalid"], check=True)
            Path("Resources").mkdir()
            Path("Sources").mkdir()
            Path("Sources/App.swift").write_text("struct App {}\n")
            Path("site/updates").mkdir(parents=True)
            Path("site/oauth-callback.html").write_text("<script>location.href='hisingen://oauth/volvo/callback'</script>\n")
            Path("site/updates/appcast.xml").write_text("<rss />\n")
            Path("Resources/Info.plist").write_bytes(plistlib.dumps({"CFBundleShortVersionString": version, "CFBundleVersion": build}))
            Path("CHANGELOG.md").write_text(f"# Changelog\n\n## [{version}] - 2026-10-31\n\n- Tested\n")
            subprocess.run(["git", "add", "."], check=True)
            subprocess.run(["git", "commit", "-qm", "test release"], check=True)
            subprocess.run(["git", "update-ref", "refs/remotes/origin/main", "HEAD"], check=True)
            subprocess.run(["git", "tag", "v" + version], check=True)
            yield Path(temp)
        finally:
            os.chdir(previous)


def commit_unicode_release_notes():
    changelog = Path("CHANGELOG.md")
    changelog.write_text(
        changelog.read_text(encoding="utf-8").replace(
            "- Tested", "- Tested \u201drelease notes\u201d"),
        encoding="utf-8",
    )
    subprocess.run(["git", "add", "CHANGELOG.md"], check=True)
    subprocess.run(["git", "commit", "--amend", "-qm", "test release"], check=True)
    subprocess.run(["git", "tag", "-f", "v1.1.0"], check=True)
    subprocess.run(
        ["git", "update-ref", "refs/remotes/origin/main", "HEAD"],
        check=True,
    )


@contextmanager
def ascii_default_path_reads():
    original = Path.read_text

    def read_text(path, encoding=None, errors=None, newline=None):
        return original(
            path,
            encoding=encoding or "ascii",
            errors=errors,
            newline=newline,
        )

    with patch.object(Path, "read_text", read_text):
        yield


class VersionTests(unittest.TestCase):
    def test_manual_bump_is_preserved(self):
        self.assertEqual(release.next_version("v1.2.3", "2.0.0"), "2.0.0")

    def test_patch_minor_major(self):
        for bump, expected in [("patch", "1.2.4"), ("minor", "1.3.0"), ("major", "2.0.0")]:
            self.assertEqual(release.next_version("v1.2.3", "1.2.3", bump), expected)

    def test_decreasing_current_or_requested_version_is_rejected(self):
        for args in [("v2.0.0", "1.0.0", "patch"), ("v2.0.0", "2.0.0", "1.9.9"), ("v2.0.0", "2.0.0", "2.0.0")]:
            with self.assertRaises(ValueError):
                release.next_version(*args)

    def test_invalid_stable_versions(self):
        for value in ["01.2.3", "1.2", "1.2.3-beta", "1.2.3\n", "1.2.3;echo bad", "-1.2.3"]:
            with self.assertRaises(ValueError):
                release.semver(value)

    def test_build_number_must_increase(self):
        for build in ["0", "2", "01", "1.2"]:
            with self.assertRaises(ValueError):
                release.ensure_build_increases({"CFBundleVersion": build}, {"CFBundleVersion": "2"})
        release.ensure_build_increases({"CFBundleVersion": "3"}, {"CFBundleVersion": "2"})


class IdentityTests(unittest.TestCase):
    def test_command_output_uses_utf8_decoding(self):
        completed = subprocess.CompletedProcess([], 0, "\u201d", "")
        with patch.object(release.subprocess, "run", return_value=completed) as process:
            release.run("git", "status")
        self.assertEqual(process.call_args.kwargs["encoding"], "utf-8")

    def test_historical_plist_is_loaded_without_text_decoding(self):
        payload = plistlib.dumps({
            "CFBundleShortVersionString": "1.0.0",
            "CFBundleVersion": "1",
            "ReleaseMarker": "\u205d",
        })
        completed = subprocess.CompletedProcess([], 0, payload, b"")
        with patch.object(release.subprocess, "run", return_value=completed) as process:
            plist = release.plist_at("v1.0.0")
        self.assertEqual(plist["ReleaseMarker"], "\u205d")
        self.assertFalse(process.call_args.kwargs.get("text", False))

    def test_tag_and_head_must_be_identical(self):
        with repository():
            release.validate("v1.1.0")
            Path("new-file").write_text("new source")
            subprocess.run(["git", "add", "."], check=True)
            subprocess.run(["git", "commit", "-qm", "different source"], check=True)
            subprocess.run(["git", "update-ref", "refs/remotes/origin/main", "HEAD"], check=True)
            with self.assertRaisesRegex(ValueError, "does not equal"):
                release.validate("v1.1.0")

    def test_validation_reads_unicode_release_notes_as_utf8(self):
        with repository():
            commit_unicode_release_notes()
            with ascii_default_path_reads():
                release.validate("v1.1.0")

    def test_tag_cannot_name_an_unrelated_main_history(self):
        with repository():
            subprocess.run(["git", "update-ref", "-d", "refs/remotes/origin/main"], check=True)
            with self.assertRaises(RuntimeError):
                release.validate("v1.1.0")

    def test_bad_changelog_cannot_publish(self):
        with repository():
            Path("CHANGELOG.md").write_text("# Changelog\n## [1.1.00]\n")
            subprocess.run(["git", "add", "CHANGELOG.md"], check=True)
            subprocess.run(["git", "commit", "-qm", "invalid changelog"], check=True)
            subprocess.run(["git", "tag", "-f", "v1.1.0"], check=True, stdout=subprocess.PIPE)
            subprocess.run(["git", "update-ref", "refs/remotes/origin/main", "HEAD"], check=True)
            with self.assertRaisesRegex(ValueError, "CHANGELOG"):
                release.validate("v1.1.0")

    def test_tracked_source_mutation_after_checkout_is_rejected(self):
        with repository():
            Path("Sources/App.swift").write_text("struct DifferentApp {}\n")
            with self.assertRaisesRegex(ValueError, "Tracked release build inputs"):
                release.validate("v1.1.0")
            subprocess.run(["git", "add", "Sources/App.swift"], check=True)
            with self.assertRaisesRegex(ValueError, "Tracked release build inputs"):
                release.validate("v1.1.0")

    def test_untracked_source_is_rejected_but_ignored_generated_inputs_are_allowed(self):
        with repository():
            Path("Sources/Unexpected.swift").write_text("struct Unexpected {}\n")
            with self.assertRaisesRegex(ValueError, "Untracked release build inputs"):
                release.validate("v1.1.0")
            Path(".git/info/exclude").write_text("Sources/Unexpected.swift\n")
            release.validate("v1.1.0")

    def test_windows_sources_are_bound_to_the_release_tag(self):
        with repository():
            Path("Windows").mkdir()
            Path("Windows/tool.txt").write_text("untracked windows source")
            with self.assertRaisesRegex(ValueError, "Untracked release build inputs"):
                release.validate("v1.1.0")

    def test_generated_site_feed_does_not_invalidate_build_identity(self):
        with repository():
            Path("site/updates/appcast.xml").write_text("<rss>Generated final feed</rss>\n")
            release.validate("v1.1.0")

    def test_callback_source_cannot_change_with_the_generated_feed(self):
        with repository():
            Path("site/oauth-callback.html").write_text("<script>Unexpected callback</script>\n")
            with self.assertRaisesRegex(ValueError, "Tracked release build inputs"):
                release.validate("v1.1.0")

    def test_checkpoint_binds_source_and_bytes(self):
        with repository():
            Path("signed-app.zip").write_bytes(b"signed artifact")
            release.create_manifest("checkpoint.json", "v1.1.0", ["signed-app.zip"])
            release.verify_manifest("checkpoint.json", "v1.1.0")
            Path("signed-app.zip").write_bytes(b"changed artifact")
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                release.verify_manifest("checkpoint.json", "v1.1.0")

    def test_checkpoint_cannot_escape_directory(self):
        with repository():
            Path("signed-app.zip").write_bytes(b"signed artifact")
            release.create_manifest("checkpoint.json", "v1.1.0", ["signed-app.zip"])
            data = json.loads(Path("checkpoint.json").read_text())
            data["files"] = {"../secret": "bad"}
            Path("checkpoint.json").write_text(json.dumps(data))
            with self.assertRaisesRegex(ValueError, "escapes"):
                release.verify_manifest("checkpoint.json", "v1.1.0")


class CiProofTests(unittest.TestCase):
    @staticmethod
    def combined_runs():
        return [{
            "id": index,
            "name": name,
            "status": "completed",
            "conclusion": "success",
            "started_at": "2026-11-22T10:00:00Z",
            "completed_at": "2026-11-22T10:01:00Z",
            "app": release.GITHUB_ACTIONS_APP_ID,
        } for index, name in enumerate(release.COMBINED_CI_PROOF_CHECKS, 1)]

    def runs(self, **overrides):
        names = {name: "success" for name in release.CI_PROOF_CHECKS}
        names.update(overrides)
        return [{"name": name, "conclusion": result, "completed_at": "2026-11-22T10:00:00Z", "app": release.GITHUB_ACTIONS_APP_ID} for name, result in names.items()]

    def test_every_required_check_green_is_proof(self):
        self.assertTrue(release.ci_proof_from(self.runs()))

    def test_a_missing_failed_or_skipped_check_is_not_proof(self):
        for name in release.CI_PROOF_CHECKS:
            for result in ("failure", "cancelled", "skipped", None):
                with self.subTest(name=name, result=result):
                    self.assertFalse(release.ci_proof_from(self.runs(**{name: result})))
            self.assertFalse(release.ci_proof_from([run for run in self.runs() if run["name"] != name]))

    def test_checks_from_other_apps_do_not_count(self):
        self.assertFalse(release.ci_proof_from([{**run, "app": 1} for run in self.runs()]))

    def test_the_newest_attempt_decides(self):
        failed_then_fixed = self.runs() + [{"name": "package", "conclusion": "failure", "completed_at": "2026-11-22T09:00:00Z", "app": release.GITHUB_ACTIONS_APP_ID}]
        self.assertTrue(release.ci_proof_from(failed_then_fixed))
        fixed_then_broken = self.runs() + [{"name": "package", "conclusion": "failure", "completed_at": "2026-11-22T11:00:00Z", "app": release.GITHUB_ACTIONS_APP_ID}]
        self.assertFalse(release.ci_proof_from(fixed_then_broken))

    def test_a_newer_skipped_check_does_not_replace_green_proof(self):
        skipped = {
            "name": "package",
            "conclusion": "skipped",
            "completed_at": "2026-11-22T11:00:00Z",
            "app": release.GITHUB_ACTIONS_APP_ID,
        }
        self.assertTrue(release.ci_proof_from(self.runs() + [skipped]))
        combined = self.combined_runs()
        skipped["id"] = 99
        skipped["status"] = "completed"
        skipped["started_at"] = "2026-11-22T11:00:00Z"
        self.assertEqual(
            release.combined_ci_proof_state_from(combined + [skipped])[0],
            "success",
        )

    def test_only_a_full_commit_sha_is_accepted(self):
        for value in ("", "main", "abc123", "g" * 40, "a" * 41):
            with self.subTest(value=value), self.assertRaises(ValueError):
                release.ci_proof(value)

    def test_trusted_release_tooling_can_target_another_source_checkout(self):
        with tempfile.TemporaryDirectory(prefix="validated tag ") as directory:
            script = ROOT / "Scripts/release-support.py"
            probe = (
                "import importlib.util, pathlib; "
                f"spec=importlib.util.spec_from_file_location('probe', {str(script)!r}); "
                "module=importlib.util.module_from_spec(spec); "
                "spec.loader.exec_module(module); print(module.ROOT)"
            )
            completed = subprocess.run(
                [sys.executable, "-c", probe],
                capture_output=True,
                check=True,
                text=True,
                env={
                    **os.environ,
                    "HISINGEN_RELEASE_SOURCE_ROOT": directory,
                },
            )
            self.assertEqual(
                Path(completed.stdout.strip()),
                Path(directory).resolve(),
            )

    def test_windows_proof_is_an_independent_exact_sha_aggregate(self):
        complete = [{
            "name": "windows-required",
            "conclusion": "success",
            "completed_at": "2026-11-22T10:00:00Z",
            "app": release.GITHUB_ACTIONS_APP_ID,
        }]
        self.assertTrue(release.windows_ci_proof_from(complete))
        self.assertFalse(release.windows_ci_proof_from([]))
        failed = [{**complete[0], "conclusion": "failure", "completed_at": "2026-11-22T11:00:00Z"}]
        self.assertFalse(release.windows_ci_proof_from(complete + failed))
        for value in ("main", "abc123", "g" * 40):
            with self.subTest(value=value), self.assertRaises(ValueError):
                release.windows_ci_proof(value)

    def test_combined_proof_distinguishes_success_pending_failed_and_missing(self):
        complete = self.combined_runs()
        state, details = release.combined_ci_proof_state_from(complete)
        self.assertEqual(state, "success")
        self.assertTrue(all(value == "success" for value in details.values()))

        pending = [
            *complete,
            {
                **complete[-1],
                "id": 99,
                "status": "in_progress",
                "conclusion": None,
                "started_at": "2026-11-22T11:00:00Z",
                "completed_at": None,
            },
        ]
        self.assertEqual(
            release.combined_ci_proof_state_from(pending)[0], "pending")

        failed = [
            {**row, "conclusion": "failure"} if row["name"] == "windows-required" else row
            for row in complete
        ]
        self.assertEqual(
            release.combined_ci_proof_state_from(failed)[0], "failed")
        missing = [row for row in complete if row["name"] != "windows-required"]
        self.assertEqual(
            release.combined_ci_proof_state_from(missing)[0], "missing")

    def test_missing_windows_aggregate_uses_the_exact_sha_workflow_run_state(self):
        checks = [
            row for row in self.combined_runs()
            if row["name"] != "windows-required"
        ]
        pending_run = [{
            "id": 1,
            "status": "in_progress",
            "conclusion": None,
            "run_attempt": 1,
            "created_at": "2026-11-22T10:00:00Z",
            "updated_at": "2026-11-22T10:00:01Z",
            "head_sha": "a" * 40,
        }]
        state, details = release.combined_ci_proof_state_from(
            checks, pending_run)
        self.assertEqual(state, "pending")
        self.assertEqual(details["windows-required"], "pending")
        failed_run = [{**pending_run[0], "status": "completed",
                       "conclusion": "failure",
                       "updated_at": "2026-11-22T10:02:00Z"}]
        self.assertEqual(
            release.combined_ci_proof_state_from(checks, failed_run)[0],
            "failed")
        green_without_aggregate = [{
            **failed_run[0], "conclusion": "success"
        }]
        self.assertEqual(
            release.combined_ci_proof_state_from(
                checks, green_without_aggregate)[0],
            "missing")

    def test_combined_proof_polling_is_bounded_and_reports_the_terminal_state(self):
        with (
            patch.object(release, "combined_ci_proof_state",
                         side_effect=[("pending", {"windows-required": "pending"}),
                                      ("success", {"windows-required": "success"})]),
            patch.object(release.time, "sleep") as sleep,
        ):
            result = release.wait_for_combined_ci_proof("a" * 40, 60, 1)
        self.assertEqual(result, {"windows-required": "success"})
        sleep.assert_called_once()

        with (
            patch.object(release, "combined_ci_proof_state",
                         return_value=("failed", {"windows-required": "failed"})),
            self.assertRaisesRegex(ValueError, "failed"),
        ):
            release.wait_for_combined_ci_proof("a" * 40, 60, 1)

        with (
            patch.object(release, "combined_ci_proof_state",
                         return_value=("missing", {"windows-required": "missing"})),
            patch.object(release.time, "monotonic", side_effect=[0, 2]),
            self.assertRaisesRegex(TimeoutError, "missing"),
        ):
            release.wait_for_combined_ci_proof("a" * 40, 1, 1)

    def test_combined_proof_requirement_fails_closed_unless_every_check_is_green(self):
        for state in ("pending", "failed", "missing"):
            with (
                self.subTest(state=state),
                patch.object(
                    release, "combined_ci_proof_state",
                    return_value=(state, {"windows-required": state})),
                self.assertRaisesRegex(ValueError, state),
            ):
                release.require_combined_ci_proof("a" * 40)
        with patch.object(
                release, "combined_ci_proof_state",
                return_value=("success", {"windows-required": "success"})):
            self.assertEqual(
                release.require_combined_ci_proof("a" * 40),
                {"windows-required": "success"})


class PublicationTests(unittest.TestCase):
    def test_release_publishes_only_installer_archive_checksums_and_windows_exe(self):
        self.assertEqual(release.PUBLIC_ASSETS, ("Hisingen.dmg", "Hisingen.app.zip", "SHA256SUMS", "Hisingen-win-x64.exe"))

    def test_release_notes_explain_the_unsigned_windows_executable(self):
        notes = release.release_notes_header()
        self.assertIn("Hisingen-win-x64.exe", notes)
        self.assertIn("Get-FileHash", notes)
        self.assertIn("unsigned", notes)
        signed_notes = release.release_notes_header((*release.PUBLIC_ASSETS,
                                                     release.WINDOWS_APPINSTALLER))
        self.assertIn("Authenticode-signed", signed_notes)
        self.assertIn("separately", signed_notes)

    def test_publish_rechecks_combined_exact_sha_proof_before_any_github_action(self):
        with repository():
            Path("artifact.zip").write_bytes(b"verified")
            release.create_manifest(
                "release-manifest.json", "v1.1.0", ["artifact.zip"])
            source_sha = json.loads(
                Path("release-manifest.json").read_text())["source_sha"]
            proof_shas = []
            github_calls = []
            original_run = release.run

            def refused(sha):
                proof_shas.append(sha)
                raise ValueError("Combined exact-SHA CI proof is pending")

            def tracked(*args, **kwargs):
                if args and args[0] == "gh":
                    github_calls.append(args)
                return original_run(*args, **kwargs)

            with (
                patch.object(release, "require_combined_ci_proof",
                             side_effect=refused),
                patch.object(release, "run", side_effect=tracked),
            ):
                with self.assertRaisesRegex(ValueError, "pending"):
                    release.publish("v1.1.0")
            self.assertEqual(proof_shas, [source_sha])
            self.assertEqual(github_calls, [])

    def test_draft_drops_stale_assets_and_uploads_only_public_files(self):
        with repository():
            names = ("a.zip", "SUMS")
            for name in (*names, "extra.json"):
                Path(name).write_bytes(name.encode())
            release.create_manifest("release-manifest.json", "v1.1.0", [*names, "extra.json"])
            calls = []
            original_run = release.run

            def api(*args, **kwargs):
                calls.append(args)
                if args[:3] == ("gh", "release", "view"):
                    return result('{"isDraft":true,"assets":[{"name":"a.zip"},{"name":"Hisingen.zip"},{"name":"release-manifest.json"}]}')
                if args[:3] == ("gh", "release", "download"):
                    out = Path(args[args.index("--dir") + 1])
                    for name in names:
                        (out / name).write_bytes(Path(name).read_bytes())
                    return result()
                if args[:2] == ("gh", "release"):
                    return result()
                return original_run(*args, **kwargs)

            with patch.object(release, "PUBLIC_ASSETS", names), patch.object(release, "run", side_effect=api), patch.object(release, "monotonic"), patch.object(release, "require_combined_ci_proof"):
                release.publish("v1.1.0")
            deleted = {c[4] for c in calls if c[:3] == ("gh", "release", "delete-asset")}
            self.assertEqual(deleted, {"Hisingen.zip", "release-manifest.json"})
            upload = next(c for c in calls if c[:3] == ("gh", "release", "upload"))
            self.assertEqual(set(upload[4:]) - {"--clobber"}, set(names))

    def test_draft_with_an_unexpected_downloaded_asset_is_not_published(self):
        with repository():
            Path("artifact.zip").write_bytes(b"verified")
            release.create_manifest("release-manifest.json", "v1.1.0", ["artifact.zip"])
            calls = []
            original_run = release.run

            def api(*args, **kwargs):
                calls.append(args)
                if args[:3] == ("gh", "release", "view"):
                    return result('{"isDraft":true,"assets":[]}')
                if args[:3] == ("gh", "release", "download"):
                    out = Path(args[args.index("--dir") + 1])
                    (out / "artifact.zip").write_bytes(b"verified")
                    (out / "Hisingen.zip").write_bytes(b"stray")
                    return result()
                if args[:2] == ("gh", "release"):
                    return result()
                return original_run(*args, **kwargs)

            with patch.object(release, "PUBLIC_ASSETS", ("artifact.zip",)), patch.object(release, "run", side_effect=api), patch.object(release, "monotonic"), patch.object(release, "require_combined_ci_proof"):
                with self.assertRaisesRegex(ValueError, "unexpected assets"):
                    release.publish("v1.1.0")
            self.assertFalse(any(c[:3] == ("gh", "release", "edit") for c in calls))

    def test_manifest_without_a_public_asset_cannot_publish(self):
        with repository():
            Path("artifact.zip").write_bytes(b"verified")
            release.create_manifest("release-manifest.json", "v1.1.0", ["artifact.zip"])
            with patch.object(release, "monotonic"), patch.object(release, "require_combined_ci_proof"), self.assertRaisesRegex(ValueError, "missing public assets"):
                release.publish("v1.1.0")

    def test_older_completion_cannot_overwrite_newer_release(self):
        with patch.object(release, "published_versions", return_value=["v2.0.1", "v2.1.0"]):
            with self.assertRaisesRegex(ValueError, "rollback"):
                release.monotonic("v2.0.2")
            release.monotonic("v2.1.0")
            release.monotonic("v2.1.1")

    def test_immutable_retry_verifies_existing_assets_without_upload(self):
        with repository():
            Path("artifact.zip").write_bytes(b"verified")
            release.create_manifest("release-manifest.json", "v1.1.0", ["artifact.zip"])
            calls = []
            original_run = release.run

            def api(*args, **kwargs):
                calls.append(args)
                if args[:3] == ("gh", "release", "view"):
                    return result('{"isDraft":false}')
                if args[:3] == ("gh", "release", "download"):
                    out = Path(args[args.index("--dir") + 1])
                    (out / "artifact.zip").write_bytes(Path("artifact.zip").read_bytes())
                    return result()
                return original_run(*args, **kwargs)

            with patch.object(release, "PUBLIC_ASSETS", ("artifact.zip",)), patch.object(release, "run", side_effect=api), patch.object(release, "monotonic"), patch.object(release, "require_combined_ci_proof"):
                release.publish("v1.1.0")
            self.assertFalse(any("upload" in c or "edit" in c for c in calls))

    def test_draft_is_not_published_if_download_hash_differs(self):
        with repository():
            Path("artifact.zip").write_bytes(b"verified")
            release.create_manifest("release-manifest.json", "v1.1.0", ["artifact.zip"])
            calls = []
            original_run = release.run

            def api(*args, **kwargs):
                calls.append(args)
                if args[:3] == ("gh", "release", "view"):
                    return result('{"isDraft":true}')
                if args[:3] == ("gh", "release", "upload"):
                    return result()
                if args[:3] == ("gh", "release", "download"):
                    out = Path(args[args.index("--dir") + 1])
                    (out / "artifact.zip").write_bytes(b"corrupt upload")
                    return result()
                return original_run(*args, **kwargs)

            with patch.object(release, "PUBLIC_ASSETS", ("artifact.zip",)), patch.object(release, "run", side_effect=api), patch.object(release, "monotonic"), patch.object(release, "require_combined_ci_proof"):
                with self.assertRaisesRegex(ValueError, "differs"):
                    release.publish("v1.1.0")
            self.assertFalse(any("edit" in c for c in calls))


class WindowsAssetTests(unittest.TestCase):
    @staticmethod
    def sbom():
        name = "Hisingen-windows-1.1.0-sbom.spdx.json"
        Path(name).write_text('{"spdxVersion":"SPDX-2.3"}\n')
        return name

    @staticmethod
    def macos_manifest():
        for name in release.CHECKSUMMED_ASSETS:
            Path(name).write_bytes(name.encode())
        Path("updates").mkdir(exist_ok=True)
        Path("updates/appcast.xml").write_text("<rss />\n")
        Path("updates/Hisingen.app.md").write_text("notes\n")
        Path("SHA256SUMS").write_text("".join(
            f"{release.digest(name)}  {name}\n"
            for name in release.CHECKSUMMED_ASSETS
        ))
        release.create_manifest(
            "release-manifest.json", "v1.1.0",
            list(release.MACOS_MANIFEST_FILES))

    def test_windows_checkpoint_reads_release_notes_as_utf8(self):
        with repository():
            commit_unicode_release_notes()
            Path("Hisingen-win-x64.exe").write_bytes(b"single file bytes")
            with ascii_default_path_reads():
                release.create_windows_manifest(
                    "windows-checkpoint.json",
                    "v1.1.0",
                    "Hisingen-win-x64.exe",
                )

    def test_windows_checkpoint_binds_the_exe_to_the_tag(self):
        with repository():
            Path("Hisingen-win-x64.exe").write_bytes(b"single file bytes")
            release.create_windows_manifest("windows-checkpoint.json", "v1.1.0", "Hisingen-win-x64.exe")
            release.verify_windows_manifest("windows-checkpoint.json", "v1.1.0", "Hisingen-win-x64.exe")
            Path("Hisingen-win-x64.exe").write_bytes(b"changed bytes")
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                release.verify_windows_manifest("windows-checkpoint.json", "v1.1.0", "Hisingen-win-x64.exe")

    def test_windows_checkpoint_rejects_a_wrong_name_or_tag(self):
        with repository():
            Path("Hisingen-win-x64.exe").write_bytes(b"single file bytes")
            release.create_windows_manifest("windows-checkpoint.json", "v1.1.0", "Hisingen-win-x64.exe")
            with self.assertRaisesRegex(ValueError, "file set"):
                release.verify_windows_manifest("windows-checkpoint.json", "v1.1.0", "Hisingen-win-arm64.exe")
            with self.assertRaisesRegex(ValueError, "identity"):
                release.verify_windows_manifest("windows-checkpoint.json", "v1.1.1", "Hisingen-win-x64.exe")
            with self.assertRaisesRegex(ValueError, "missing the x64"):
                release.create_windows_manifest("bad.json", "v1.1.0", "Hisingen.App.exe")

    def test_staged_windows_asset_is_published_with_the_other_downloads(self):
        with repository():
            self.macos_manifest()
            macos_manifest = json.loads(
                Path("release-manifest.json").read_text())
            Path("Hisingen-win-x64.exe").write_bytes(b"exe")
            sbom = self.sbom()
            release.create_windows_manifest(
                "windows-checkpoint.json", "v1.1.0",
                "Hisingen-win-x64.exe", sbom)
            release.stage_windows("v1.1.0", "windows-checkpoint.json")
            lines = Path("SHA256SUMS").read_text().splitlines()
            manifest = json.loads(Path("release-manifest.json").read_text())
            expected = ("Hisingen.dmg", "Hisingen.app.zip",
                        "Hisingen-win-x64.exe", sbom)
            self.assertEqual([line.split("  ")[1] for line in lines], list(expected))
            self.assertTrue(set(expected).issubset(manifest["files"]))
            self.assertEqual(len(lines), len(release.CHECKSUMMED_ASSETS) + 2)
            self.assertEqual(manifest["windows"]["architectures"], ["x64"])
            self.assertEqual(manifest["windows"]["signed_msix_channel"], "disabled")
            for name in (*release.PUBLICATION_FEED_FILES, *release.CHECKSUMMED_ASSETS):
                self.assertEqual(
                    manifest["files"][name], macos_manifest["files"][name])
            self.assertEqual(manifest["toolchain"], macos_manifest["toolchain"])

            calls = []
            original_run = release.run

            def api(*args, **kwargs):
                calls.append(args)
                if args[:3] == ("gh", "release", "view"):
                    return result('{"isDraft":true,"assets":[]}')
                if args[:3] == ("gh", "release", "download"):
                    out = Path(args[args.index("--dir") + 1])
                    for name in manifest["public_assets"]:
                        (out / name).write_bytes(Path(name).read_bytes())
                    return result()
                if args[:2] == ("gh", "release"):
                    return result()
                return original_run(*args, **kwargs)

            with patch.object(release, "run", side_effect=api), patch.object(release, "monotonic"), patch.object(release, "require_combined_ci_proof"):
                release.publish("v1.1.0")
            upload = next(c for c in calls if c[:3] == ("gh", "release", "upload"))
            self.assertEqual(set(upload[4:]) - {"--clobber"},
                             set(manifest["public_assets"]))

    def test_a_tampered_windows_asset_cannot_be_staged(self):
        with repository():
            self.macos_manifest()
            Path("Hisingen-win-x64.exe").write_bytes(b"single file bytes")
            sbom = self.sbom()
            release.create_windows_manifest(
                "windows-checkpoint.json", "v1.1.0",
                "Hisingen-win-x64.exe", sbom)
            Path("Hisingen-win-x64.exe").write_bytes(b"tampered")
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                release.stage_windows("v1.1.0", "windows-checkpoint.json")

    def test_staging_verifies_the_restored_macos_manifest_before_overwrite(self):
        with repository():
            self.macos_manifest()
            Path("Hisingen-win-x64.exe").write_bytes(b"exe")
            sbom = self.sbom()
            release.create_windows_manifest(
                "windows-checkpoint.json", "v1.1.0",
                "Hisingen-win-x64.exe", sbom)
            original = Path("release-manifest.json").read_bytes()
            Path("Hisingen.dmg").write_bytes(b"tampered notarized input")
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                release.stage_windows("v1.1.0", "windows-checkpoint.json")
            self.assertEqual(Path("release-manifest.json").read_bytes(), original)

    def test_staging_rejects_missing_extra_or_already_extended_macos_manifests(self):
        mutations = (
            ("missing", lambda data: data["files"].pop("updates/appcast.xml")),
            ("extra", lambda data: data["files"].__setitem__(
                "stray.txt", release.digest("stray.txt"))),
            ("extended", lambda data: data.__setitem__("windows", {})),
            ("tag", lambda data: data.__setitem__("tag", "v1.1.1")),
        )
        for label, mutate in mutations:
            with self.subTest(label=label), repository():
                self.macos_manifest()
                if label == "extra":
                    Path("stray.txt").write_bytes(b"stray")
                Path("Hisingen-win-x64.exe").write_bytes(b"exe")
                sbom = self.sbom()
                release.create_windows_manifest(
                    "windows-checkpoint.json", "v1.1.0",
                    "Hisingen-win-x64.exe", sbom)
                manifest = json.loads(Path("release-manifest.json").read_text())
                mutate(manifest)
                Path("release-manifest.json").write_text(json.dumps(manifest))
                before = Path("release-manifest.json").read_bytes()
                with self.assertRaisesRegex(
                        ValueError, "identity|wrong publication set|already extended"):
                    release.stage_windows("v1.1.0", "windows-checkpoint.json")
                self.assertEqual(Path("release-manifest.json").read_bytes(), before)

    def test_staging_rejects_stale_or_invalid_restored_macos_checksums(self):
        for replacement in (
            "not a checksum\n",
            "".join(f"{'0' * 64}  {name}\n"
                    for name in release.CHECKSUMMED_ASSETS),
        ):
            with self.subTest(replacement=replacement[:16]), repository():
                self.macos_manifest()
                Path("SHA256SUMS").write_text(replacement)
                release.create_manifest(
                    "release-manifest.json", "v1.1.0",
                    list(release.MACOS_MANIFEST_FILES))
                Path("Hisingen-win-x64.exe").write_bytes(b"exe")
                sbom = self.sbom()
                release.create_windows_manifest(
                    "windows-checkpoint.json", "v1.1.0",
                    "Hisingen-win-x64.exe", sbom)
                with self.assertRaisesRegex(
                        ValueError, "invalid entry|does not match notarized"):
                    release.stage_windows("v1.1.0", "windows-checkpoint.json")

    def test_signed_msix_and_feed_are_an_atomic_pair(self):
        with repository():
            exe = "Hisingen-win-x64.exe"
            sbom = self.sbom()
            package = "Hisingen-win-x64-1.1.0.0.msix"
            feed = release.WINDOWS_APPINSTALLER
            for name in (exe, sbom, package, feed):
                Path(name).write_bytes(name.encode())
            release.create_windows_manifest(
                "windows-checkpoint.json", "v1.1.0", exe, sbom, package, feed)
            data = release.verify_windows_manifest(
                "windows-checkpoint.json", "v1.1.0")
            self.assertIn(package, data["public_assets"])
            self.assertIn(feed, data["public_assets"])
            for missing in (package, feed):
                with self.subTest(missing=missing):
                    with self.assertRaisesRegex(ValueError, "together"):
                        release.validate_windows_asset_names(
                            "v1.1.0", tuple(name for name in
                                            (exe, sbom, package, feed)
                                            if name != missing))

    def test_arm64_release_assets_are_explicitly_blocked(self):
        with self.assertRaisesRegex(ValueError, "real-hardware"):
            release.validate_windows_asset_names(
                "v1.1.0", ("Hisingen-win-x64.exe",
                           "Hisingen-win-arm64.exe"))

    def test_windows_publishes_use_isolated_msbuild_intermediates(self):
        script = (ROOT / "Windows/scripts/publish-release.ps1").read_text()
        package = (ROOT / "Windows/scripts/package-msix.ps1").read_text()
        development = (ROOT / "Windows/scripts/publish-development.ps1").read_text()
        self.assertIn("--artifacts-path", script)
        self.assertIn("publish-single-", script)
        self.assertIn("--artifacts-path", package)
        self.assertIn("--artifacts-path", development)

    def test_windows_publish_versions_follow_macos(self):
        validation = (
            ROOT / "Windows/scripts/publish-validation.ps1").read_text()
        development = (
            ROOT / "Windows/scripts/publish-development.ps1").read_text()
        package = (ROOT / "Windows/scripts/package-msix.ps1").read_text()
        standalone = (
            ROOT / "Windows/scripts/publish-release.ps1").read_text()
        project_versioning = (
            ROOT / "Windows/Directory.Build.props").read_text()
        self.assertIn("Resolve-HisingenReleaseVersion", validation)
        self.assertIn("HisingenMacOSMarketingVersion", project_versioning)
        self.assertIn("<AssemblyVersion", project_versioning)
        self.assertIn("<FileVersion", project_versioning)
        for script in (development, package, standalone):
            self.assertIn("releaseVersion.MarketingVersion", script)
            self.assertIn("releaseVersion.PackageVersion", script)
        self.assertNotIn("[string] $Version = '1.0.0.0'", development + package)

    def test_single_file_publish_validates_winui_activation_and_launch(self):
        release_script = (ROOT / "Windows/scripts/publish-release.ps1").read_text()
        validation = (ROOT / "Windows/scripts/publish-validation.ps1").read_text()
        development = (ROOT / "Windows/scripts/publish-development.ps1").read_text()
        package = (ROOT / "Windows/scripts/package-msix.ps1").read_text()
        project = (ROOT / "Windows/src/Hisingen.App/Hisingen.App.csproj").read_text()
        self.assertIn("Assert-HisingenSingleFileManifest", release_script)
        self.assertIn("%MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY%", validation)
        self.assertIn("-p:HisingenStandaloneName=$artifactName", release_script)
        self.assertIn("ProjectPriFileName", project)
        self.assertIn("$(HisingenStandaloneName).pri", project)
        self.assertIn("$prepared = Join-Path $workspace $exeName", release_script)
        self.assertIn("-Path $prepared -Workspace $workspace", release_script)
        self.assertIn("Invoke-HisingenLaunchSmokeTest", release_script)
        self.assertIn("Invoke-HisingenCliExitSmokeTest", release_script)
        self.assertIn("DurationSeconds = 15", validation)
        self.assertIn("Test-HisingenCanLaunchPlatform", development)
        self.assertIn("Resolve-HisingenWindowsSdkTool", package)
        self.assertNotIn("Resolve-WindowsSdkTool 'makeappx' $Platform", package)

    def test_seed_sync_job_names_the_release_tag_not_the_branch(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        match = re.search(r"\n  seed-sync:\n(.*?)(?=\n  [a-z][a-z-]*:\n)", workflow, re.S)
        self.assertIsNotNone(match, "seed-sync job not found")
        # A job-level `TAG: github.ref_name` resolves to `main` on a workflow_dispatch run and
        # names the seed branch and PR after it, so the job must inherit `inputs.tag`.
        self.assertNotIn("github.ref_name", match.group(1))
        self.assertIn("TAG: ${{ inputs.tag }}", workflow)

    def test_windows_ci_and_release_share_the_complete_validation_entrypoint(self):
        windows = (ROOT / ".github/workflows/windows.yml").read_text()
        release_workflow = (ROOT / ".github/workflows/release.yml").read_text()
        shared = (ROOT / "Windows/scripts/validate-ci.ps1").read_text()
        self.assertIn("./scripts/validate-ci.ps1 -Unsigned", windows)
        self.assertIn("./scripts/validate-ci.ps1 -Unsigned -Tag $env:TAG",
                      release_workflow)
        for command in ("'restore'", "'format'", "'test'", "'build'"):
            self.assertIn(command, shared)
        self.assertIn("-p:Platform=ARM64", shared)
        self.assertIn("publish-release.ps1", shared)
        self.assertIn("generate-sbom.py", shared)

    def test_locked_sbom_generation_is_deterministic_and_source_bound(self):
        with repository():
            sha = subprocess.run(
                ["git", "rev-parse", "HEAD"], check=True,
                capture_output=True, text=True).stdout.strip()
            assets = Path("Windows/src/Hisingen.App/obj/project.assets.json")
            assets.parent.mkdir(parents=True)
            assets.write_text(json.dumps({
                "libraries": {
                    "Example.Package/1.2.3": {
                        "type": "package",
                        "sha512": "AQID",
                    }
                }
            }))
            test_assets = Path("Windows/tests/Hisingen.Persistence.Tests/obj/project.assets.json")
            test_assets.parent.mkdir(parents=True)
            test_assets.write_text(json.dumps({
                "libraries": {
                    "MSTest.TestFramework/4.0.0": {
                        "type": "package",
                        "sha512": "AQID",
                    }
                }
            }))
            output = Path("Windows/artifacts/test.spdx.json")
            output.parent.mkdir()
            command = [
                sys.executable, str(ROOT / "Windows/scripts/generate-sbom.py"),
                "--windows-root", str(Path("Windows").resolve()),
                "--output", str(output.resolve()),
                "--source-sha", sha,
                "--version", "1.1.0",
            ]
            subprocess.run(command, check=True)
            first = output.read_bytes()
            subprocess.run(command, check=True)
            self.assertEqual(output.read_bytes(), first)
            data = json.loads(first)
            self.assertEqual(data["spdxVersion"], "SPDX-2.3")
            self.assertIn(sha, data["documentNamespace"])
            self.assertTrue(any(
                package["name"] == "Example.Package"
                for package in data["packages"]))
            self.assertFalse(any(
                package["name"] == "MSTest.TestFramework"
                for package in data["packages"]))


class AutoRecoveryTests(unittest.TestCase):
    def test_preparation_pushes_only_a_release_branch(self):
        with repository() as folder:
            remote = folder / "remote.git"
            subprocess.run(["git", "init", "--bare", "-q", str(remote)], check=True)
            subprocess.run(["git", "remote", "add", "origin", str(remote)], check=True)
            calls = []
            original_run = release.run

            def fake(*args, **kwargs):
                if args[0] == "gh":
                    calls.append(args)
                    return result("[]" if args[1:3] == ("pr", "list") else "")
                return original_run(*args, **kwargs)

            # The disposable remote is local test infrastructure, not a source input.
            subprocess.run(["git", "config", "core.excludesFile", "/dev/null"], check=True)
            Path(".git/info/exclude").write_text("remote.git/\n")
            with patch.object(release, "run", side_effect=fake):
                release.prepare("patch")
            self.assertIn("release/v1.1.1", original_run("git", "ls-remote", "origin").stdout)
            self.assertNotIn("refs/heads/main", original_run("git", "ls-remote", "origin").stdout)
            self.assertEqual(original_run("git", "tag").stdout.strip(), "v1.1.0")
            self.assertIn(("gh", "workflow", "run", "ci.yml", "--ref", "release/v1.1.1"), calls)

    def prepared_release(self, folder):
        """A repository whose release branch is prepared and pushed, with the checkout back on main."""
        remote = folder / "remote.git"
        subprocess.run(["git", "init", "--bare", "-q", str(remote)], check=True)
        subprocess.run(["git", "remote", "add", "origin", str(remote)], check=True)
        subprocess.run(["git", "config", "core.excludesFile", "/dev/null"], check=True)
        Path(".git/info/exclude").write_text("remote.git/\n")
        main = subprocess.run(["git", "branch", "--show-current"], capture_output=True, text=True, check=True).stdout.strip()
        original_run = release.run

        def fake(*args, **kwargs):
            if args[0] == "gh":
                return result("[]" if args[1:3] == ("pr", "list") else "")
            return original_run(*args, **kwargs)

        with patch.object(release, "run", side_effect=fake):
            release.prepare("patch")
        subprocess.run(["git", "checkout", "-q", main], check=True)
        return main, fake, original_run

    def advance_main(self, name, text):
        Path(name).write_text(text)
        subprocess.run(["git", "add", name], check=True)
        subprocess.run(["git", "commit", "-qm", f"change {name}"], check=True)
        subprocess.run(["git", "update-ref", "refs/remotes/origin/main", "HEAD"], check=True)

    def test_a_release_branch_that_main_has_moved_past_is_brought_up_to_date(self):
        with repository() as folder:
            main, fake, original_run = self.prepared_release(folder)
            self.advance_main("Sources/App.swift", "struct App { var later = true }\n")
            with patch.object(release, "run", side_effect=fake):
                release.prepare("patch")
            remote = folder / "remote.git"
            contained = subprocess.run(["git", "--git-dir", str(remote), "merge-base", "--is-ancestor", original_run("git", "rev-parse", "origin/main").stdout.strip(), "refs/heads/release/v1.1.1"])
            self.assertEqual(contained.returncode, 0, "the release branch still lacks the newest main commit")
            plist = subprocess.run(["git", "--git-dir", str(remote), "show", "refs/heads/release/v1.1.1:Resources/Info.plist"], capture_output=True, check=True).stdout
            self.assertEqual(plistlib.loads(plist)["CFBundleShortVersionString"], "1.1.1")

    def test_a_current_release_branch_is_left_alone(self):
        with repository() as folder:
            main, fake, original_run = self.prepared_release(folder)
            before = original_run("git", "ls-remote", "origin", "refs/heads/release/v1.1.1").stdout
            with patch.object(release, "run", side_effect=fake):
                release.prepare("patch")
            self.assertEqual(original_run("git", "ls-remote", "origin", "refs/heads/release/v1.1.1").stdout, before)

    def test_a_release_branch_that_conflicts_with_main_is_reported_and_not_pushed(self):
        with repository() as folder:
            main, fake, original_run = self.prepared_release(folder)
            before = original_run("git", "ls-remote", "origin", "refs/heads/release/v1.1.1").stdout
            self.advance_main("CHANGELOG.md", "# Changelog\n\n## [1.1.1] - 2026-11-01\n\n- Written on main\n")
            with patch.object(release, "run", side_effect=fake):
                with self.assertRaises(ValueError):
                    release.prepare("patch")
            self.assertEqual(original_run("git", "ls-remote", "origin", "refs/heads/release/v1.1.1").stdout, before)
            self.assertEqual(original_run("git", "status", "--porcelain").stdout, "", "the failed merge was not aborted")

    def test_an_updated_release_consumes_new_fragments_once(self):
        with repository() as folder:
            Path("changelog.d").mkdir()
            first = "- **First fix.** Prepared with the release.\n"
            later = "- **Second fix.** Merged after preparation.\n"
            self.advance_main("changelog.d/first.fixed.md", first)
            main, fake, original_run = self.prepared_release(folder)
            self.advance_main("changelog.d/second.fixed.md", later)
            with patch.object(release, "run", side_effect=fake):
                release.prepare("patch")
            original_run("git", "checkout", "-q", main)
            self.advance_main("Sources/App.swift", "struct App { var later = true }\n")
            with patch.object(release, "run", side_effect=fake):
                release.prepare("patch")

            remote = folder / "remote.git"
            branch = "refs/heads/release/v1.1.1"
            notes = original_run("git", "--git-dir", str(remote), "show", f"{branch}:CHANGELOG.md").stdout
            section = notes.split("## [1.1.1]", 1)[1].split("## [1.1.0]", 1)[0]
            self.assertEqual(section.count(first), 1)
            self.assertEqual(section.count(later), 1)
            files = original_run("git", "--git-dir", str(remote), "ls-tree", "-r", branch, "--", "changelog.d").stdout
            self.assertEqual(files, "")
            self.assertEqual(original_run("git", "status", "--porcelain").stdout, "")

    def test_an_invalid_new_fragment_leaves_the_release_branch_intact(self):
        with repository() as folder:
            _, fake, original_run = self.prepared_release(folder)
            before = original_run("git", "ls-remote", "origin", "refs/heads/release/v1.1.1").stdout
            Path("changelog.d").mkdir()
            self.advance_main("changelog.d/broken.fixed.md", "missing the bullet\n")
            with patch.object(release, "run", side_effect=fake):
                with self.assertRaisesRegex(ValueError, "broken.fixed.md"):
                    release.prepare("patch")
            self.assertEqual(original_run("git", "ls-remote", "origin", "refs/heads/release/v1.1.1").stdout, before)
            self.assertEqual(original_run("git", "status", "--porcelain").stdout, "")

    def test_preparation_turns_changelog_fragments_into_the_new_sections_and_removes_them(self):
        with repository() as folder:
            remote = folder / "remote.git"
            subprocess.run(["git", "init", "--bare", "-q", str(remote)], check=True)
            subprocess.run(["git", "remote", "add", "origin", str(remote)], check=True)
            Path("changelog.d").mkdir()
            Path("changelog.d/README.md").write_text("Fragments live here.\n")
            Path("changelog.d/a-fix.fixed.md").write_text("- **A thing was fixed.** It no longer breaks.\n")
            Path("changelog.d/new-thing.added.md").write_text("- **A thing was added.** It does something.\n")
            subprocess.run(["git", "add", "."], check=True)
            subprocess.run(["git", "commit", "-qm", "add fragments"], check=True)
            subprocess.run(["git", "update-ref", "refs/remotes/origin/main", "HEAD"], check=True)
            original_run = release.run

            def fake(*args, **kwargs):
                if args[0] == "gh":
                    return result("[]" if args[1:3] == ("pr", "list") else "")
                return original_run(*args, **kwargs)

            subprocess.run(["git", "config", "core.excludesFile", "/dev/null"], check=True)
            Path(".git/info/exclude").write_text("remote.git/\n")
            with patch.object(release, "run", side_effect=fake):
                release.prepare("patch")
            text = original_run("git", "show", "HEAD:CHANGELOG.md").stdout
            self.assertLess(text.index("## [1.1.1]"), text.index("## [1.1.0]"))
            self.assertLess(text.index("### Added"), text.index("### Fixed"))
            self.assertIn("- **A thing was added.** It does something.", text)
            self.assertNotIn("add fragments", text, "fragments replace the commit-subject fallback")
            tracked = original_run("git", "ls-files", "changelog.d").stdout.split()
            self.assertEqual(tracked, ["changelog.d/README.md"])

    def test_tagged_commit_with_failed_dispatch_resumes(self):
        calls = []

        def fake(*args, **kwargs):
            calls.append(args)
            if args[:2] == ("git", "rev-parse"): return result("abc\n")
            if args[:2] == ("git", "ls-remote"): return result("abc\trefs/heads/main\n")
            if args[:2] == ("git", "status"): return result()
            if args[:2] == ("git", "log"): return result("release merge")
            if args[:3] == ("gh", "release", "view"): return result(returncode=1, stderr="release not found")
            return result()

        with (
            patch.dict(os.environ, {"CI_HEAD_SHA": "abc"}),
            patch.object(release, "run", side_effect=fake),
            patch.object(release, "wait_for_combined_ci_proof"),
            patch.object(release, "latest_tag", return_value="v1.1.0"),
            patch.object(
                release, "plist_at",
                return_value={"CFBundleShortVersionString": "1.1.0"}),
        ):
            release.auto()
        self.assertIn(("gh", "workflow", "run", "release.yml", "--ref", "main", "-f", "tag=v1.1.0"), calls)
        self.assertFalse(any("push" in c for c in calls))

    def test_stale_ci_does_not_tag_or_prepare(self):
        calls = []

        def fake(*args, **kwargs):
            calls.append(args)
            return result("old\n" if args[:2] == ("git", "rev-parse") else "new\trefs/heads/main\n")

        with patch.dict(os.environ, {"CI_HEAD_SHA": "old"}), patch.object(release, "run", side_effect=fake):
            release.auto()
        self.assertFalse(any("push" in c or "tag" in c or "workflow" in c for c in calls))

    def test_auto_release_waits_for_combined_exact_sha_proof_before_resuming(self):
        order = []

        def fake(*args, **kwargs):
            if args[:2] == ("git", "rev-parse"):
                return result("abc\n")
            if args[:2] == ("git", "ls-remote"):
                return result("abc\trefs/heads/main\n")
            if args[:2] == ("git", "status"):
                return result()
            if args[:2] == ("git", "log"):
                return result("release merge\n")
            if args[:3] == ("gh", "release", "view"):
                return result(returncode=1, stderr="release not found")
            if args[:3] == ("gh", "workflow", "run"):
                order.append("dispatch")
                return result()
            return result()

        def proof(sha, *_):
            self.assertEqual(sha, "abc")
            order.append("proof")

        with (
            patch.dict(os.environ, {"CI_HEAD_SHA": "abc"}),
            patch.object(release, "run", side_effect=fake),
            patch.object(release, "wait_for_combined_ci_proof",
                         side_effect=proof),
            patch.object(release, "latest_tag", return_value="v1.1.0"),
            patch.object(
                release, "plist_at",
                return_value={"CFBundleShortVersionString": "1.1.0"}),
            patch.object(release, "validate", return_value="abc"),
        ):
            release.auto()
        self.assertEqual(order, ["proof", "dispatch"])

    def test_new_version_tag_is_created_only_after_combined_exact_sha_proof(self):
        order = []

        def fake(*args, **kwargs):
            if args[:2] == ("git", "rev-parse"):
                if args[-1] == "HEAD":
                    return result("abc\n")
                return result(returncode=1)
            if args[:2] == ("git", "ls-remote"):
                return result("abc\trefs/heads/main\n")
            if args[:2] == ("git", "status"):
                return result()
            if args[:2] == ("git", "log"):
                return result("release merge\n")
            if args[:2] == ("git", "tag"):
                order.append("tag")
                return result()
            if args[:3] == ("gh", "workflow", "run"):
                order.append("dispatch")
                return result()
            return result()

        with (
            patch.dict(os.environ, {"CI_HEAD_SHA": "abc"}),
            patch.object(release, "run", side_effect=fake),
            patch.object(
                release, "wait_for_combined_ci_proof",
                side_effect=lambda *_: order.append("proof")),
            patch.object(release, "latest_tag", return_value="v1.0.0"),
            patch.object(
                release, "plist_at",
                return_value={"CFBundleShortVersionString": "1.1.0"}),
            patch.object(release, "validate", return_value="abc"),
        ):
            release.auto()
        self.assertEqual(order, ["proof", "tag", "dispatch"])

    def test_macos_only_commit_prepares_without_waiting_for_windows_ci(self):
        calls = []

        def fake(*args, **kwargs):
            calls.append(args)
            if args[:2] == ("git", "rev-parse"):
                if len(args) == 3 and args[2] == "HEAD":
                    return result("abc\n")
                return result("tagged-by-another-commit\n")
            if args[:2] == ("git", "ls-remote"):
                return result("abc\trefs/heads/main\n")
            if args[:2] == ("git", "status"):
                return result()
            if args[:2] == ("git", "log"):
                return result("macOS-only release preparation\n")
            return result()

        with (
            patch.dict(os.environ, {"CI_HEAD_SHA": "abc"}),
            patch.object(release, "run", side_effect=fake),
            patch.object(release, "wait_for_combined_ci_proof") as proof,
            patch.object(release, "latest_tag", return_value="v1.1.0"),
            patch.object(
                release, "plist_at",
                return_value={"CFBundleShortVersionString": "1.1.0"}),
            patch.object(release, "prepare") as prepare,
        ):
            release.auto()
        prepare.assert_called_once_with("patch")
        proof.assert_not_called()
        self.assertFalse(any("workflow" in call or "tag" in call for call in calls))

    def test_auto_release_rechecks_main_after_a_long_combined_proof_wait(self):
        main = iter(("abc\trefs/heads/main\n", "new\trefs/heads/main\n"))

        def fake(*args, **kwargs):
            if args[:2] == ("git", "rev-parse"):
                return result("abc\n")
            if args[:2] == ("git", "ls-remote"):
                return result(next(main))
            if args[:2] == ("git", "status"):
                return result()
            if args[:2] == ("git", "log"):
                return result("release merge\n")
            return result()

        with (
            patch.dict(os.environ, {"CI_HEAD_SHA": "abc"}),
            patch.object(release, "run", side_effect=fake),
            patch.object(release, "wait_for_combined_ci_proof") as proof,
            patch.object(release, "prepare") as prepare,
            patch.object(release, "latest_tag", return_value="v1.0.0"),
            patch.object(
                release, "plist_at",
                return_value={"CFBundleShortVersionString": "1.1.0"}),
        ):
            release.auto()
        proof.assert_called_once()
        prepare.assert_not_called()

    def test_skip_release_commit_does_not_tag_or_prepare(self):
        replies = [result("abc\n"), result("abc\trefs/heads/main\n"), result(), result("maintenance [skip release]\n")]
        with (
            patch.dict(os.environ, {"CI_HEAD_SHA": "abc"}),
            patch.object(release, "run", side_effect=replies) as commands,
            patch.object(release, "prepare") as prepare,
        ):
            release.auto()
        prepare.assert_not_called()
        self.assertEqual(commands.call_count, len(replies))


@unittest.skipUnless(sys.platform == "darwin", "PlistBuddy is unavailable on this host")
class AppEntitlementsTests(unittest.TestCase):
    TEAM = "TEAM123456"
    BUNDLE = "io.kheirallah.hisingen"

    def run_script(self, *, expires=2090, bundle=BUNDLE, groups=("TEAM123456.*",), with_profile=True):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            contents = root / "Hisingen.app/Contents"
            contents.mkdir(parents=True)
            (contents / "Info.plist").write_bytes(plistlib.dumps({"CFBundleIdentifier": self.BUNDLE}))
            # A real profile is a signed envelope; this stand-in for `security cms -D` hands back the plist.
            tools = root / "bin"
            tools.mkdir()
            (tools / "security").write_text('#!/bin/sh\ncp "$4" "$6"\n')
            (tools / "security").chmod(0o755)
            profile = root / "app.provisionprofile"
            profile.write_bytes(plistlib.dumps({
                "TeamIdentifier": [self.TEAM],
                "ExpirationDate": datetime(expires, 1, 1),
                "Entitlements": {
                    "com.apple.application-identifier": f"{self.TEAM}.{bundle}",
                    "keychain-access-groups": list(groups)}}))
            environment = {**os.environ, "PATH": f"{tools}:{os.environ['PATH']}",
                           "PROVISIONING_PROFILE": str(profile) if with_profile else ""}
            output = root / "entitlements.plist"
            completed = subprocess.run(
                ["sh", "Scripts/app-entitlements.sh", str(root / "Hisingen.app"), str(output)],
                cwd=ROOT, env=environment, capture_output=True, text=True)
            return completed, plistlib.loads(output.read_bytes()), (contents / "embedded.provisionprofile").exists()

    def test_without_a_profile_the_entitlements_do_not_change(self):
        completed, entitlements, embedded = self.run_script(with_profile=False)
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assertEqual(entitlements, plistlib.loads((ROOT / "Resources/Hisingen.entitlements").read_bytes()))
        self.assertFalse(embedded)

    def test_a_matching_profile_is_embedded_and_grants_one_group(self):
        completed, entitlements, embedded = self.run_script()
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assertEqual(entitlements["keychain-access-groups"], [f"{self.TEAM}.{self.BUNDLE}"])
        self.assertEqual(entitlements["com.apple.application-identifier"], f"{self.TEAM}.{self.BUNDLE}")
        self.assertTrue(embedded)

    def test_a_profile_macos_would_refuse_stops_the_build(self):
        for wrong in ({"expires": 2020}, {"bundle": "com.example.other"}, {"groups": ()}):
            with self.subTest(wrong):
                completed, entitlements, embedded = self.run_script(**wrong)
                self.assertNotEqual(completed.returncode, 0)
                self.assertNotIn("keychain-access-groups", entitlements)
                self.assertFalse(embedded)


class NotaryRecoveryTests(unittest.TestCase):
    def test_stapled_checkpoint_is_assessed_without_resubmission(self):
        with tempfile.TemporaryDirectory() as temp:
            previous = Path.cwd()
            os.chdir(temp)
            try:
                Path("app.dmg").write_bytes(b"stapled bytes")
                Path("state").mkdir()
                Path("state/app.dmg.json").write_text(json.dumps({"sha256": "pre-staple-digest", "accepted_sha256": release.digest("app.dmg"), "id": "accepted-id"}))
                with patch.dict(os.environ, {"NOTARY_STATE_DIR": "state"}), patch.object(release.subprocess, "run") as apple, patch.object(release, "run", return_value=result()) as commands:
                    release.notarize("app.dmg")
                apple.assert_not_called()
                self.assertIn(("sh", "Scripts/stapler-validate.sh", "app.dmg"), [call.args for call in commands.call_args_list])
            finally:
                os.chdir(previous)

    def test_known_request_is_waited_without_resubmission(self):
        with tempfile.TemporaryDirectory() as temp:
            previous = Path.cwd()
            os.chdir(temp)
            try:
                Path("app.dmg").write_bytes(b"same signed bytes")
                Path("state").mkdir()
                Path("state/app.dmg.json").write_text(json.dumps({"sha256": release.digest("app.dmg"), "id": "known-id"}))
                calls = []

                def apple(args, **kwargs):
                    calls.append(args)
                    return result('{"status":"Accepted","id":"known-id"}')

                with patch.dict(os.environ, {"NOTARY_STATE_DIR": "state"}), patch.object(release.subprocess, "run", side_effect=apple), patch.object(release, "run", return_value=result()):
                    release.notarize("app.dmg")
                self.assertEqual(calls[0][2:4], ["info", "known-id"])
                self.assertFalse(any("submit" in c for c in calls))
            finally:
                os.chdir(previous)

    def test_rejection_is_not_retried(self):
        with tempfile.TemporaryDirectory() as temp:
            previous = Path.cwd()
            os.chdir(temp)
            try:
                Path("app.dmg").write_bytes(b"signed bytes")
                calls = []

                def apple(args, **kwargs):
                    calls.append(args)
                    return result(json.dumps({"id": "request", "status": "Invalid" if args[2] == "info" else "Submitted"}))

                with patch.dict(os.environ, {"NOTARY_STATE_DIR": "state"}), patch.object(release.subprocess, "run", side_effect=apple), patch.object(release.time, "sleep") as sleep:
                    with self.assertRaisesRegex(ValueError, "rejected"):
                        release.notarize("app.dmg")
                self.assertEqual(len([c for c in calls if "submit" in c]), 1)
                sleep.assert_not_called()
            finally:
                os.chdir(previous)


class EntrypointTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which("sh"), "POSIX shell is unavailable on this host")
    def test_local_release_only_delegates_to_shared_preparation(self):
        with tempfile.TemporaryDirectory() as temp:
            tool = Path(temp) / "gh"
            log = Path(temp) / "calls"
            tool.write_text('#!/bin/sh\nprintf "%s\\n" "$*" > "$RELEASE_TEST_LOG"\n')
            tool.chmod(0o755)
            env = dict(os.environ, PATH=temp + os.pathsep + os.environ["PATH"], RELEASE_TEST_LOG=str(log))
            subprocess.run(["sh", str(ROOT / "Scripts/release.sh"), "minor"], env=env, check=True)
            self.assertEqual(log.read_text().strip(), "workflow run tag-release.yml --ref main -f bump=minor")


class WindowsPackagingStructureTests(unittest.TestCase):
    def test_windows_path_triggers_cover_release_and_packaging_inputs(self):
        workflow = (ROOT / ".github/workflows/windows.yml").read_text()
        expected = (
            ".github/workflows/windows.yml",
            ".github/workflows/release.yml",
            ".github/workflows/auto-release.yml",
            "Windows/**",
            "Scripts/release-support.py",
            "Scripts/auto-release.sh",
            "Scripts/test-release-pipeline.py",
            "Scripts/test-release-validation.py",
            "Scripts/ci-checks.sh",
            "Shared/Fixtures/**",
            "Sources/Hisingen/Resources/**",
            "Sources/Hisingen/Domain/TripSegmentation.swift",
            "Tests/HisingenTests/Unit/SharedTripSegmentationTests.swift",
            "Resources/Info.plist",
            "CHANGELOG.md",
        )
        trigger = workflow.split("  pull_request:", 1)[0]
        for path in expected:
            with self.subTest(path=path):
                self.assertIn(f"'{path}'", trigger)

    def test_package_validation_has_allowlist_identity_and_negative_checks(self):
        package = (ROOT / "Windows/scripts/package-msix.ps1").read_text()
        validation = (ROOT / "Windows/scripts/publish-validation.ps1").read_text()
        tests = (ROOT / "Windows/scripts/test-publish-validation.ps1").read_text()
        for marker in (
                "Assert-HisingenPackagePayload",
                "Assert-HisingenPackageManifest",
                "Assert-HisingenAppInstaller",
                "Assert-HisingenPayloadMatch"):
            self.assertIn(marker, package)
            self.assertIn(marker, validation)
        for marker in (
                "hisingen", "StartupTask", "ProcessorArchitecture",
                "Forbidden", "Unexpected", "AppInstaller"):
            self.assertIn(marker, validation + tests)
        self.assertIn("'.pdb'", validation)
        self.assertIn("Hisingen.App.exe.WebView2", tests)
        self.assertIn("Protocol", validation)
        self.assertIn("app-installer-uri.txt", package)
        self.assertIn("app-installer-uri.txt", validation)
        self.assertIn("AppInstallerUri $AppInstallerUri", package)
        self.assertIn("$AppInstallerUri.AbsoluteUri", package)
        self.assertIn("Assert-HisingenAppInstallerUri $AppInstallerUri $Platform",
                      package)
        self.assertIn("-Platform $Platform)", package)
        self.assertIn("IsDefaultPort", validation)
        self.assertIn("architecture segment", validation)
        self.assertIn("hasOtherArchitecture", validation)
        self.assertIn("ReadAllBytes", validation)
        self.assertNotIn("ReadAllText(\n            $uriFile", validation)
        self.assertLess(
            package.index("app-installer-uri.txt"),
            package.index("Invoke-CheckedTool $makeAppx @('pack'"))
        for marker in (
                "missing required files",
                "does not exactly match",
                "'HTTPS'",
                "default HTTPS port 443",
                "architecture segment",
                "opposite architecture segment",
                "UTF-8 no-BOM bytes"):
            self.assertIn(marker, tests)

    def test_signing_controls_are_explicit_and_require_a_timestamp(self):
        package = (ROOT / "Windows/scripts/package-msix.ps1").read_text()
        executable = (ROOT / "Windows/scripts/publish-release.ps1").read_text()
        importer = (ROOT / "Windows/scripts/import-signing-certificate.ps1").read_text()
        validation = (ROOT / "Windows/scripts/publish-validation.ps1").read_text()
        for script in (package, executable):
            self.assertIn("-Unsigned", script)
            self.assertIn("SigningCertificateThumbprint", script)
            self.assertIn("TimestampUri", script)
        self.assertIn("Signed MSIX packaging requires an HTTPS timestamp", package)
        self.assertIn("/tr", validation)
        self.assertIn("TimeStamperCertificate", validation)
        self.assertIn("Base64", importer)
        self.assertNotRegex(importer, r"MI[A-Za-z0-9+/]{40,}={0,2}")
        self.assertNotIn("Import-PfxCertificate", importer)
        cleanup = (
            ROOT / "Windows/scripts/remove-signing-certificate.ps1").read_text()
        self.assertIn("store.Remove", cleanup)
        self.assertIn("keyHandle.Delete", cleanup)
        self.assertIn("unsupported private-key provider", cleanup)

    def test_release_signing_mode_is_conditional_and_fail_closed(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        for marker in (
                "WINDOWS_RELEASE_SIGNING",
                "mode == 'required'",
                "WINDOWS_CODE_SIGNING_PFX_BASE64",
                "WINDOWS_SIGNING_TIMESTAMP_URL",
                "Missing configured Windows signing inputs",
                "Hisingen-win-x64.appinstaller",
                "remove-signing-certificate.ps1"):
            self.assertIn(marker, workflow)
        self.assertNotIn("-----BEGIN", workflow)

    def test_windows_build_never_imports_or_uses_a_private_signing_key(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        build = workflow.split("  windows-build:\n", 1)[1].split(
            "\n  windows-sign:\n", 1)[0]
        signing = workflow.split("  windows-sign:\n", 1)[1].split(
            "\n  publish:\n", 1)[0]
        for marker in (
                "WINDOWS_CODE_SIGNING_PFX_BASE64",
                "WINDOWS_CODE_SIGNING_PASSWORD",
                "import-signing-certificate",
                "sign-release-artifacts",
                "SigningCertificateThumbprint"):
            self.assertNotIn(marker, build)
        self.assertIn("validate-ci.ps1 -Unsigned", build)
        self.assertIn("-PrepareForSigning", build)
        self.assertIn("windows-build-checkpoint.json", build)
        self.assertNotIn("validate-ci.ps1", signing)
        self.assertNotIn("package-msix.ps1", signing)
        self.assertNotIn("publish-release.ps1", signing)
        self.assertIn("verify-windows-manifest", signing)
        self.assertLess(
            signing.index("Verify pre-sign checkpoint before importing"),
            signing.index("Import production signing identity only for signing"))
        self.assertLess(
            signing.index("Sign, verify and checkpoint exact final Windows bytes"),
            signing.index("Remove imported signing identity and private key"))
        self.assertIn("if: ${{ always() && steps.signing.outcome == 'success' }}",
                      signing)
        self.assertIn("WINDOWS_RELEASE_SIGNING_MODE: ${{ steps.mode.outputs.mode }}",
                      workflow.split("  windows-build:\n", 1)[1].split(
                          "\n  windows-sign:\n", 1)[0])
        self.assertIn(
            "WINDOWS_RELEASE_SIGNING_MODE: ${{ needs.windows-build.outputs.signing }}",
            signing)
        self.assertIn(
            "WINDOWS_SIGNING_CERTIFICATE_THUMBPRINT: ${{ steps.signing.outputs.thumbprint }}",
            signing)
        self.assertNotIn("'${{ steps.mode.outputs.mode }}'", workflow)
        self.assertNotIn("'${{ needs.windows-build.outputs.signing }}'", workflow)
        self.assertNotIn("'${{ steps.signing.outputs.thumbprint }}'", workflow)

    def test_signing_job_checkpoints_and_attests_only_final_exact_bytes(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        signing = workflow.split("  windows-sign:\n", 1)[1].split(
            "\n  publish:\n", 1)[0]
        sign_script = (
            ROOT / "Windows/scripts/sign-release-artifacts.ps1").read_text()
        jobs = WorkflowGatingTests.parse_jobs(workflow)
        self.assertIn("windows-build", jobs["windows-sign"]["needs"])
        self.assertIn("windows-sign", jobs["publish"]["needs"])
        self.assertNotIn("windows-build", jobs["publish"]["needs"])
        self.assertIn("Invoke-HisingenSignFile", sign_script)
        self.assertIn("Assert-HisingenSignedFile", sign_script)
        self.assertIn("windows-manifest", sign_script)
        self.assertIn("verify-windows-manifest", sign_script)
        self.assertNotIn("dotnet", sign_script.lower())
        self.assertIn("Hisingen-win-x64-${{ needs.validate.outputs.version }}.0.msix",
                      workflow)
        self.assertIn(
            "if: needs.windows-sign.outputs.signing == 'required'",
            workflow)
        self.assertGreater(
            signing.index("Verify pre-sign checkpoint"),
            0)

    def test_arm64_is_compile_gated_but_not_advertised(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        shared = (ROOT / "Windows/scripts/validate-ci.ps1").read_text()
        readme = (ROOT / "docs/windows/HARDWARE-VALIDATION.md")
        self.assertIn("-p:Platform=ARM64", shared)
        self.assertNotIn("Hisingen-win-arm64.exe", workflow)
        self.assertTrue(readme.exists(), "real-hardware evidence requirements are missing")


class WorkflowGatingTests(unittest.TestCase):
    """A skipped job must not silently skip everything downstream of it.

    A job without its own `if` runs only when every job behind it, directly or not, succeeded.
    `test` is skipped whenever CI already proved the commit, so the 3.0.2 release built for 46
    minutes and then skipped notarize, publish and the distribution channels. Any job with a
    conditional ancestor has to state its own condition, with `!cancelled()` or `always()`.
    """

    @staticmethod
    def parse_jobs(text):
        jobs, current, in_jobs, listing = {}, None, False, False
        for line in text.splitlines():
            if line.startswith("jobs:"):
                in_jobs = True
                continue
            if not in_jobs:
                continue
            if re.match(r"^\S", line) and not line.startswith("#"):
                break
            name = re.match(r"^  ([A-Za-z0-9_-]+):\s*$", line)
            if name:
                current = name.group(1)
                jobs[current] = {"needs": [], "if": None}
                continue
            if current is None:
                continue
            needs = re.match(r"^    needs:\s*(.*)$", line)
            if needs:
                jobs[current]["needs"] += [n.strip() for n in needs.group(1).strip("[]").split(",") if n.strip()]
                listing = not needs.group(1).strip()
                continue
            item = re.match(r"^      - ([A-Za-z0-9_-]+)\s*$", line)
            if listing and item:
                jobs[current]["needs"].append(item.group(1))
                continue
            if re.match(r"^    \S", line):
                listing = False
            condition = re.match(r"^    if:\s*(.+)$", line)
            if condition:
                jobs[current]["if"] = condition.group(1)
        return jobs

    @classmethod
    def ungated_jobs(cls, text):
        jobs = cls.parse_jobs(text)

        def ancestors(name, seen=None):
            seen = set() if seen is None else seen
            for parent in jobs[name]["needs"]:
                if parent in jobs and parent not in seen:
                    seen.add(parent)
                    ancestors(parent, seen)
            return seen

        problems = []
        for name, job in jobs.items():
            if not any(jobs[parent]["if"] for parent in ancestors(name)):
                continue
            condition = job["if"] or ""
            if "!cancelled()" not in condition and "always()" not in condition:
                problems.append(name)
        return problems

    def test_release_jobs_behind_a_conditional_job_state_their_own_condition(self):
        text = (ROOT / ".github/workflows/release.yml").read_text()
        self.assertIn("notarize", self.parse_jobs(text), "release.yml jobs were not parsed")
        self.assertEqual(self.ungated_jobs(text), [])

    def test_release_fallback_tests_without_packaging_and_retries_a_stalled_run(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        test = workflow.split("\n  test:\n", 1)[1].split("\n  build-arch:\n", 1)[0]
        self.assertEqual(test.count("sh Scripts/ci-checks.sh macos-test"), 2)
        self.assertNotIn("HISINGEN_CI_PACKAGE", test)
        self.assertIn("continue-on-error: true", test)
        self.assertIn("steps.release-tests.outcome != 'success'", test)

    def test_release_proof_uses_trusted_workflow_tooling_for_existing_tags(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        jobs = ("ci-proof", "windows-ci-proof", "publication-ci-proof")
        for name in jobs:
            block = workflow.split(f"\n  {name}:\n", 1)[1]
            if name != "publication-ci-proof":
                next_job = "  windows-ci-proof:" if name == "ci-proof" else "  test:"
                block = block.split(f"\n{next_job}\n", 1)[0]
            else:
                block = block.split("\n  publish:\n", 1)[0]
            with self.subTest(job=name):
                self.assertIn("ref: ${{ github.workflow_sha }}", block)

    def test_release_publish_uses_trusted_tooling_against_the_tag_workspace(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        publish = workflow.split("\n  publish:\n", 1)[1].split(
            "\n  deploy-pages:\n", 1)[0]
        self.assertIn("path: .release-tools", publish)
        self.assertIn("ref: ${{ github.workflow_sha }}", publish)
        self.assertIn(
            "HISINGEN_RELEASE_SOURCE_ROOT: ${{ github.workspace }}",
            publish,
        )
        self.assertIn(
            'python3 .release-tools/Scripts/release-support.py publish "$TAG"',
            publish,
        )

    def test_release_builds_each_architecture_once_then_signs_restored_binaries(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        jobs = self.parse_jobs(workflow)
        self.assertIn("build-arch", jobs)
        architecture = workflow.split("\n  build-arch:\n", 1)[1].split("\n  build:\n", 1)[0]
        signing = workflow.split("\n  build:\n", 1)[1].split("\n  notarize:\n", 1)[0]
        self.assertEqual(architecture.count("make build-arch ARCH="), 1)
        self.assertIn("release-arch-${{ matrix.arch }}.tar", architecture)
        self.assertIn("dsymutil", architecture)
        self.assertIn("download-artifact", signing)
        self.assertIn("release-arch-*", signing)
        self.assertIn("make package-universal", signing)
        self.assertIn("Hisingen-symbols.zip", signing)
        self.assertNotIn("release-build.sh build", signing)
        self.assertIn("build-arch", jobs["build"]["needs"])

    def test_windows_build_joins_the_release_publication(self):
        text = (ROOT / ".github/workflows/release.yml").read_text()
        jobs = self.parse_jobs(text)
        self.assertIn("windows-build", jobs, "release.yml has no Windows build job")
        self.assertIn("windows-sign", jobs, "release.yml has no isolated signing job")
        self.assertIn("windows-sign", jobs["publish"]["needs"])
        self.assertNotIn("windows-build", jobs["publish"]["needs"])
        self.assertIn("stage-windows", text)
        self.assertIn("Hisingen-win-x64.exe", text)
        self.assertIn("windows-ci-proof", jobs["windows-build"]["needs"])
        self.assertIn("windows-ci-proof", jobs)
        self.assertIn("windows-ci-proof", jobs["windows-build"]["if"])
        self.assertIn("windows-build", jobs["windows-sign"]["needs"])

    def test_windows_ci_has_a_required_aggregate(self):
        text = (ROOT / ".github/workflows/windows.yml").read_text()
        jobs = self.parse_jobs(text)
        self.assertIn("windows-required", jobs)
        self.assertIn("build", jobs["windows-required"]["needs"])
        self.assertIn("always()", jobs["windows-required"]["if"])
        self.assertIn("name: windows-required", text)

    def test_release_rejects_missing_windows_ci_even_if_its_build_succeeds(self):
        text = (ROOT / ".github/workflows/release.yml").read_text()
        self.assertIn("windows-ci-proof \"$SHA\"", text)
        self.assertIn("no newest green windows-required", (
            ROOT / "Scripts/release-support.py").read_text())

    def test_publication_requires_and_rechecks_combined_exact_sha_proof(self):
        workflow = (ROOT / ".github/workflows/release.yml").read_text()
        support = (ROOT / "Scripts/release-support.py").read_text()
        jobs = self.parse_jobs(workflow)
        proof = jobs["publication-ci-proof"]
        self.assertIn("validate", proof["needs"])
        self.assertIn("notarize", proof["needs"])
        self.assertIn("windows-sign", proof["needs"])
        self.assertIn("!cancelled()", proof["if"])
        self.assertIn("combined-ci-proof \"$SHA\"", workflow)
        proof_block = workflow.split("  publication-ci-proof:\n", 1)[1].split(
            "\n  publish:\n", 1)[0]
        publish_block = workflow.split("  publish:\n", 1)[1].split(
            "\n  deploy-pages:\n", 1)[0]
        self.assertIn("checks: read", proof_block)
        self.assertIn("actions: read", proof_block)
        self.assertIn("checks: read", publish_block)
        self.assertIn("actions: read", publish_block)
        self.assertIn("publication-ci-proof", jobs["publish"]["needs"])
        self.assertIn("needs.publication-ci-proof.result", jobs["publish"]["if"])
        publish = support.split("def publish(tag):", 1)[1].split(
            "\ndef notarize", 1)[0]
        self.assertIn(
            'require_combined_ci_proof(data["source_sha"])',
            publish)
        self.assertIn("require_combined_ci_proof(sha)", support)

    def test_auto_release_polls_bounded_combined_exact_sha_proof(self):
        workflow = (ROOT / ".github/workflows/auto-release.yml").read_text()
        support = (ROOT / "Scripts/release-support.py").read_text()
        entrypoint = (ROOT / "Scripts/auto-release.sh").read_text()
        self.assertIn("timeout-minutes: 45", workflow)
        self.assertIn("CI_PROOF_TIMEOUT_SECONDS: '2400'", workflow)
        self.assertIn("CI_PROOF_POLL_SECONDS: '20'", workflow)
        self.assertIn("release-support.py auto", entrypoint)
        self.assertIn("wait_for_combined_ci_proof(expected, timeout, interval)",
                      support)
        self.assertIn("combined_ci_proof_state(sha)", support)
        self.assertIn("windows_workflow_runs_for_commit(sha)", support)
        self.assertIn("main advanced while exact-SHA CI proof was pending",
                      support)
        for state in ("pending", "failed", "missing"):
            self.assertIn(f'"{state}"', support)

    def test_release_workflow_runs_only_from_trusted_main(self):
        text = (ROOT / ".github/workflows/release.yml").read_text()
        self.assertNotIn('tags: ["v*"]', text)
        self.assertIn('test "$REQUEST_REF" = "refs/heads/main"', text)
        self.assertNotIn("HOMEBREW_TAP_TOKEN: ${{ secrets.HOMEBREW_TAP_TOKEN }}\n        run: |\n          python3", text)

    def test_the_check_catches_the_shape_that_skipped_the_3_0_2_release(self):
        workflow = (
            "jobs:\n"
            "  validate:\n    runs-on: ubuntu\n"
            "  test:\n    needs: validate\n    if: needs.validate.outputs.proven != 'true'\n"
            "  build:\n    needs: [validate, test]\n    if: ${{ !cancelled() }}\n"
            "  notarize:\n    needs: [validate, build]\n"
            "  publish:\n    needs: notarize\n    if: ${{ !cancelled() && needs.notarize.result == 'success' }}\n"
        )
        self.assertEqual(self.ungated_jobs(workflow), ["notarize"])


if __name__ == "__main__":
    program = unittest.main(exit=False)
    if not program.result.wasSuccessful():
        raise SystemExit(1)
    print("release-regressions-passed")
