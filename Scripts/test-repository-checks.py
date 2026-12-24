#!/usr/bin/env python3
"""Regression checks for localization safety, Git path parsing, packaging order and App Intents flag capture."""
import contextlib
import hashlib
import importlib.util
import io
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = pathlib.Path(__file__).resolve().parent.parent


def load_module(name, filename):
    spec = importlib.util.spec_from_file_location(name, ROOT / "Scripts" / filename)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


localization = load_module("localization", "check-localization.py")
sync = load_module("sync", "check-sync.py")
notices = load_module("notices", "check-third-party-notices.py")
windows_l10n = load_module("windows_l10n", "verify-windows-l10n.py")


class WindowsLiteralAuditTests(unittest.TestCase):
    def test_preference_values_identifiers_and_unit_formats_are_not_copy(self):
        for value in (
            "saved-charge-locations",
            "USAGE_MODE_",
            "startLatitude",
            "CarCardSelector",
            "Settings.Panel.SizeCompact",
            ".tsv",
            "notification-claims.sqlite3",
            "{0:0.#} kW",
            "5 min",
            "SELECT COUNT(*) FROM t",
        ):
            self.assertFalse(windows_l10n.candidate(value), value)

    def test_sentences_and_capitalized_labels_stay_copy(self):
        for value in (
            "Charging sessions",
            "{0} of {1}",
            "No signal",
            "Compact",
            "Battery health",
            "Select a car first. Nothing was sent.",
            "Create and edit charge windows and departure timers.",
        ):
            self.assertTrue(windows_l10n.candidate(value), value)

    def test_only_a_real_sql_shape_is_exempt(self):
        self.assertTrue(windows_l10n.SQL_STATEMENT_RE.search("SELECT COUNT(*) FROM history"))
        self.assertIsNone(windows_l10n.SQL_STATEMENT_RE.search("Select a car first. Nothing was sent."))
        self.assertIsNone(windows_l10n.SQL_STATEMENT_RE.search("Create and edit charge windows."))
        for value in ("_account", "direct_charger_", "conve:lock", "SQLite format 3", "True"):
            self.assertFalse(windows_l10n.candidate(value), value)


class ThirdPartyNoticeFixTests(unittest.TestCase):
    PINS = [
        {"location": "https://github.com/grpc/grpc-swift-nio-transport.git", "state": {"version": "2.12.0"}},
        {"location": "https://github.com/sparkle-project/Sparkle.git", "state": {"version": "2.10.2"}},
        {"location": "https://github.com/apple/swift-log.git", "state": {"version": "1.17.0"}},
    ]
    TEXT = """| Package | Pinned version |
|---|---|
| [grpc/grpc-swift-nio-transport](https://github.com/grpc/grpc-swift-nio-transport) | 2.10.0 |
| [apple/swift-log](https://github.com/apple/swift-log) | 1.17.0 |

[Sparkle's LICENSE at 2.10.1](https://github.com/sparkle-project/Sparkle/blob/2.10.1/LICENSE).
"""

    def test_version_cells_and_license_links_follow_package_resolved(self):
        fixed, changes = notices.fix_versions(self.TEXT, self.PINS)
        self.assertIn("(https://github.com/grpc/grpc-swift-nio-transport) | 2.12.0 |", fixed)
        self.assertIn("Sparkle/blob/2.10.2/LICENSE", fixed)
        self.assertIn("swift-log) | 1.17.0 |", fixed)
        self.assertEqual(sorted(changes), ["grpc/grpc-swift-nio-transport: 2.10.0 -> 2.12.0", "sparkle-project/Sparkle: 2.10.1 -> 2.10.2"])

    def test_a_package_the_notices_never_name_is_left_for_a_human(self):
        pins = [{"location": "https://github.com/example/new-package.git", "state": {"version": "1.0.0"}}]
        fixed, changes = notices.fix_versions(self.TEXT, pins)
        self.assertEqual((fixed, changes), (self.TEXT, []))

    def test_fixing_twice_changes_nothing(self):
        once, _ = notices.fix_versions(self.TEXT, self.PINS)
        twice, changes = notices.fix_versions(once, self.PINS)
        self.assertEqual((twice, changes), (once, []))


class LocalizationSafetyTests(unittest.TestCase):
    def test_reordered_arguments_require_positions(self):
        base = {"slope": "Cold raises consumption by %@, across %d trips."}
        self.assertTrue(localization.validate_values(base, [("slope", "%d회 기준 %@", 1)]))
        self.assertFalse(localization.validate_values(base, [("slope", "%2$d회 기준 %1$@", 1)]))

    def test_missing_wrong_and_conflicting_arguments_fail(self):
        base = {"count": "Hidden trips (%d)"}
        for value in (" ", "a", "%@", "%1$d %1$@"):
            with self.subTest(value=value):
                self.assertTrue(localization.validate_values(base, [("count", value, 1)]))
        self.assertEqual(localization.format_signature("100%%, %02d"), {1: "d"})
        self.assertNotEqual(localization.format_signature("%d"), localization.format_signature("%ld"))
        self.assertEqual(localization.format_signature("battery % on lock screen"), {})

    def test_literal_percent_does_not_mask_a_following_argument(self):
        self.assertEqual(localization.format_signature("%% %@"), {1: "@"})
        self.assertEqual(localization.format_signature("%1$@ %1$@"), {1: "@"})

    def test_blank_translations_fail_even_without_arguments(self):
        self.assertTrue(localization.validate_values({"Restore": "Restore"}, [("Restore", " ", 2)]))
        self.assertFalse(localization.validate_values({"": ""}, [("", "", 2)]))

    def test_new_untranslated_key_fails_even_if_total_is_unchanged(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            for language, entries in {
                "en": {"Old": "Old text", "New": "New text"},
                "sv": {"Old": "Gammal text", "New": "New text"},
            }.items():
                folder = root / f"{language}.lproj"
                folder.mkdir()
                (folder / "Localizable.strings").write_text("\n".join(
                    f'{json.dumps(key)} = {json.dumps(value)};' for key, value in entries.items()
                ))
            baseline = root / "counts.json"
            baseline.write_text(json.dumps({"sv": 1}))
            keys = root / "keys.json"
            keys.write_text(json.dumps({"sv": ["Old"]}))
            output = io.StringIO()
            with patch.object(localization, "RESOURCES_DIR", root), \
                    patch.object(localization, "BASELINE_PATH", baseline), \
                    patch.object(localization, "KEY_BASELINE_PATH", keys), \
                    patch("sys.argv", ["check-localization.py"]), contextlib.redirect_stdout(output):
                self.assertEqual(localization.main(), 1)
            self.assertIn("newly untranslated keys", output.getvalue())


class PluralTableTests(unittest.TestCase):
    @staticmethod
    def entry(pattern="%#@count@", **forms):
        return {"NSStringLocalizedFormatKey": pattern,
                "count": {"NSStringFormatSpecTypeKey": "NSStringPluralRuleType", **forms}}

    def failures(self, entry, value, locale="sv"):
        table = {"%d trips": entry}
        return localization.plural_failures(locale, table, table, {"%d trips": value})

    def test_a_complete_entry_passes(self):
        self.assertEqual(self.failures(self.entry(one="%d resa", other="%d resor"), "%d resor"), [])
        self.assertEqual(self.failures(self.entry(other="주행 %d회"), "주행 %d회", "ko"), [])

    def test_a_missing_form_argument_or_key_fails(self):
        self.assertTrue(self.failures(self.entry(one="%d sesja", other="%d sesji"), "%d sesji", "pl"))
        self.assertTrue(self.failures(self.entry(one="en resa", other="%d resor"), "%d resor"))
        self.assertTrue(self.failures(self.entry(one="%d resa", other="%d resor"), "%d turer"))
        base = {"%d trips": self.entry(one="%d trip", other="%d trips")}
        self.assertTrue(localization.plural_failures("sv", {}, base, {"%d trips": "%d resor"}))


class GitPathTests(unittest.TestCase):
    def test_nul_delimited_paths_preserve_whitespace_and_non_utf8(self):
        result = subprocess.CompletedProcess([], 0, stdout=b"Sources/one.swift\0Sources/line\nbreak.swift\0Sources/a b.swift\0Sources/\xff.swift\0")
        with patch.object(sync.subprocess, "run", return_value=result):
            paths = sync.untracked_files()
        self.assertEqual(len(paths), 4)
        self.assertIn("Sources/line\nbreak.swift", paths)
        self.assertTrue(all("\0" not in path for path in paths))
        self.assertIn(b"Sources/\xff.swift", [path.encode(errors="surrogateescape") for path in paths])


class PackagingOrderTests(unittest.TestCase):
    def test_parallel_default_build_waits_for_app_before_packaging(self):
        # Override only side effects. Dependencies and target selection come from the real Makefile.
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            makefile = (ROOT / "Makefile").read_text()
            makefile = makefile.replace("$(MAKE) package-dmg", "$(MAKE) -f Harness.mk package-dmg")
            (root / "Makefile").write_text(makefile)
            (root / "Harness.mk").write_text(
                "include Makefile\n"
                "app:\n\t@mkdir -p staged.app\n\t@touch app-ready\n"
                "package-dmg:\n\t@test -f app-ready\n\t@touch packaged\n"
            )
            result = subprocess.run(
                ["make", "-j4", "-f", "Harness.mk", "all", "IDENTITY=-", "AUTODETECTED_IDENTITY=", "SKIP_BUILD=1"],
                cwd=root, capture_output=True, text=True,
            )
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertTrue((root / "packaged").is_file())


class AppIntentsFlagCaptureTests(unittest.TestCase):
    """The compile-command capture must survive a concurrent build compiling the module first."""

    COMPILE_LINE = "swift-frontend -c -module-name Fake -filelist /tmp/fake.filelist -o /tmp/fake.o"
    SWIFT_DRIVER_COMPILE_LINE = (
        "builtin-SwiftDriver -- /Applications/Xcode.app/Contents/Developer/"
        "Toolchains/XcodeDefault.xctoolchain/usr/bin/swiftc "
        "-module-name Fake -O @/tmp/Fake.SwiftFileList -o /tmp/fake.o"
    )

    def run_capture(self, silent_builds, stale_cache=False):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            (root / "Scripts").mkdir()
            for name in ("generate-appintents-metadata.sh", "appintents-capture-flags.py",
                         "appintents-compile-consts.py"):
                (root / "Scripts" / name).write_text((ROOT / "Scripts" / name).read_text())
            sources = root / "Sources" / "Fake"
            sources.mkdir(parents=True)
            (sources / "Fake.swift").write_text("// stub\n")
            developer = root / "Xcode.app" / "Contents" / "Developer"
            developer.mkdir(parents=True)
            bin_dir = root / "bin"
            bin_dir.mkdir()
            counter = root / "swift-calls"
            (root / "scratch").mkdir()  # SwiftPM creates this on a real build
            if stale_cache:
                graph = hashlib.sha256(b"").hexdigest()
                (root / "scratch" / "hisingen-appintents-flags-Fake.txt").write_text(
                    f"graph={graph}\nmodule=Fake\nsources=Sources/Fake\n"
                    "swift-frontend -c -module-name FakeIntents -filelist /tmp/fake.filelist\n"
                )
            stubs = {
                "xcrun": "echo /sdk\n",
                "defaults": "echo 1\n",
                # Prints the module compile command only once `silent_builds` builds have passed,
                # the way SwiftPM stays quiet when another build already compiled the module.
                "swift": (
                    f'echo x >> "{counter}"\n'
                    f'if [ "$(wc -l < "{counter}")" -gt {silent_builds} ]; then\n'
                    f'    echo "{self.COMPILE_LINE}"\nfi\n'
                ),
            }
            for name, body in stubs.items():
                path = bin_dir / name
                path.write_text("#!/bin/sh\n" + body)
                path.chmod(0o755)
            # On macOS /usr/bin/python3 is an xcrun shim that rejects the fake developer directory.
            (bin_dir / "python3").symlink_to(sys.executable)
            env = {
                "PATH": f"{bin_dir}:/usr/bin:/bin",
                "DEVELOPER_DIR": str(developer),
                "TMPDIR": str(root),
            }
            result = subprocess.run(
                ["sh", "Scripts/generate-appintents-metadata.sh", "--output", str(root / "out"),
                 "--module", "Fake", "--source-directory", "Sources/Fake",
                 "--scratch-path", str(root / "scratch")],
                cwd=root, env=env, capture_output=True, text=True,
            )
            builds = len(counter.read_text().splitlines()) if counter.exists() else 0
            cache = root / "scratch" / "hisingen-appintents-flags-Fake.txt"
            cached = cache.read_text() if cache.exists() else ""
            return result, builds, cached

    def test_a_build_that_prints_no_command_is_retried_once(self):
        result, builds, cached = self.run_capture(silent_builds=1)
        self.assertEqual(builds, 2, result.stderr)
        self.assertIn(self.COMPILE_LINE, cached)
        self.assertNotIn("could not read", result.stderr)

    def test_persistent_silence_fails_with_a_hint_and_caches_nothing(self):
        result, builds, cached = self.run_capture(silent_builds=99)
        self.assertEqual(builds, 2, result.stderr)
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(cached, "")
        self.assertIn("could not read the Fake module compile command", result.stderr)
        self.assertIn("another build in this checkout", result.stderr)

    def test_old_flag_cache_is_recaptured(self):
        result, builds, cached = self.run_capture(silent_builds=0, stale_cache=True)
        self.assertEqual(builds, 1, result.stderr)
        self.assertIn("capture=exact-module-v1\n", cached)
        self.assertIn(self.COMPILE_LINE, cached)

    def test_module_name_must_match_exactly(self):
        with tempfile.TemporaryDirectory() as directory:
            log = pathlib.Path(directory) / "build.log"
            dependency = "swiftc -module-name HisingenIntents -O @/tmp/intents.SwiftFileList"
            app = "swiftc -module-name Hisingen -O @/tmp/app.SwiftFileList"
            for lines, expected in (([dependency, app], app), ([dependency], None)):
                with self.subTest(lines=lines):
                    log.write_text("\n".join(lines) + "\n")
                    result = subprocess.run(
                        ["python3", "Scripts/appintents-capture-flags.py",
                         str(log), "Hisingen", "Sources/Hisingen"],
                        cwd=ROOT, capture_output=True, text=True,
                    )
                    if expected:
                        self.assertEqual(result.returncode, 0, result.stderr)
                        self.assertEqual(result.stdout.strip(), expected)
                    else:
                        self.assertNotEqual(result.returncode, 0)
                        self.assertIn("no Hisingen module compile command found", result.stderr)

    def test_swift_driver_log_lines_are_normalized_to_swiftc_commands(self):
        with tempfile.TemporaryDirectory() as directory:
            log = pathlib.Path(directory) / "build.log"
            log.write_text(self.SWIFT_DRIVER_COMPILE_LINE + "\n")

            result = subprocess.run(
                ["python3", "Scripts/appintents-capture-flags.py",
                 str(log), "Fake", "Sources/Fake"],
                cwd=ROOT, capture_output=True, text=True,
            )

            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertTrue(result.stdout.startswith(
                "/Applications/Xcode.app/Contents/Developer/Toolchains/"
                "XcodeDefault.xctoolchain/usr/bin/swiftc "
            ))
            self.assertNotIn("builtin-SwiftDriver", result.stdout)

    def test_compile_replay_drops_the_original_response_file(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            sources = root / "Sources" / "Fake"
            sources.mkdir(parents=True)
            source = sources / "Fake.swift"
            source.write_text("// stub\n")
            compiler = root / "swift-frontend"
            captured_arguments = root / "compiler-arguments.txt"
            compiler.write_text(
                "#!/bin/sh\n"
                'printf "%s\\n" "$@" > "$CAPTURE_ARGS"\n'
                "while [ \"$#\" -gt 0 ]; do\n"
                '  if [ "$1" = "-emit-const-values-path" ]; then shift; : > "$1"; fi\n'
                "  shift\n"
                "done\n"
            )
            compiler.chmod(0o755)
            env = dict(os.environ, CAPTURE_ARGS=str(captured_arguments))
            result = subprocess.run(
                [
                    "python3", "Scripts/appintents-compile-consts.py",
                    "--command",
                    f"{compiler} -module-name Fake -O @/tmp/Fake.SwiftFileList -o /tmp/fake.o",
                    "--protocols", str(root / "protocols.json"),
                    "--const-values", str(root / "constvalues.json"),
                    "--object-output", str(root / "objects"),
                    "--source-list", str(root / "sources.txt"),
                    "--root", str(root),
                    "--source-directory", "Sources/Fake",
                ],
                cwd=ROOT, env=env, capture_output=True, text=True,
            )

            self.assertEqual(result.returncode, 0, result.stderr)
            arguments = captured_arguments.read_text().splitlines()
            self.assertNotIn("@/tmp/Fake.SwiftFileList", arguments)
            self.assertEqual(arguments.count("-filelist"), 1)
            self.assertTrue(source.is_file())

    def test_swift_driver_replay_expands_to_optimized_frontend_command(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            sources = root / "Sources" / "Fake"
            sources.mkdir(parents=True)
            (sources / "Fake.swift").write_text("// stub\n")
            driver = root / "swiftc"
            frontend = root / "swift-frontend"
            driver_arguments = root / "driver-arguments.txt"
            frontend_arguments = root / "frontend-arguments.txt"
            frontend.write_text(
                "#!/bin/sh\n"
                'printf "%s\\n" "$@" > "$FRONTEND_ARGS"\n'
                "while [ \"$#\" -gt 0 ]; do\n"
                '  if [ "$1" = "-emit-const-values-path" ]; then shift; : > "$1"; fi\n'
                "  shift\n"
                "done\n"
            )
            frontend.chmod(0o755)
            driver.write_text(
                "#!/bin/sh\n"
                'printf "%s\\n" "$@" > "$DRIVER_ARGS"\n'
                '[ "$1" = "-###" ] || exit 64\n'
                f'echo "{frontend} -frontend -c -module-name Fake -O '
                '-filelist /tmp/driver.filelist -o /tmp/fake.o"\n'
            )
            driver.chmod(0o755)
            env = dict(
                os.environ,
                DRIVER_ARGS=str(driver_arguments),
                FRONTEND_ARGS=str(frontend_arguments),
            )
            result = subprocess.run(
                [
                    "python3", "Scripts/appintents-compile-consts.py",
                    "--command",
                    f"{driver} -module-name Fake -O @/tmp/Fake.SwiftFileList -o /tmp/fake.o",
                    "--protocols", str(root / "protocols.json"),
                    "--const-values", str(root / "constvalues.json"),
                    "--object-output", str(root / "objects"),
                    "--source-list", str(root / "sources.txt"),
                    "--root", str(root),
                    "--source-directory", "Sources/Fake",
                ],
                cwd=ROOT, env=env, capture_output=True, text=True,
            )

            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(driver_arguments.read_text().splitlines()[0], "-###")
            arguments = frontend_arguments.read_text().splitlines()
            self.assertIn("-O", arguments)
            self.assertNotIn("-Onone", arguments)
            self.assertIn("-const-gather-protocols-file", arguments)
            self.assertIn("-emit-const-values-path", arguments)


if __name__ == "__main__":
    unittest.main()
