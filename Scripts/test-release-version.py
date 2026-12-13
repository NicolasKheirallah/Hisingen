#!/usr/bin/env python3
"""Self-tests for Scripts/check-release-version.py."""
import importlib.util
import plistlib
import unittest
from pathlib import Path

SPEC = importlib.util.spec_from_file_location(
    "check_release_version", Path(__file__).with_name("check-release-version.py")
)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


def plist_bytes(version):
    return plistlib.dumps({"CFBundleShortVersionString": version})


class ReleaseVersionTests(unittest.TestCase):
    def test_matching_versions_pass(self):
        changelog = "# Changelog\n\n## [3.1.2] - 2026-12-07\n\n### Added\n"
        self.assertIsNone(MODULE.mismatch(changelog, plist_bytes("3.1.2")))

    def test_prepared_changelog_ahead_of_plist_fails(self):
        changelog = "# Changelog\n\n## [3.1.2] - 2026-12-07\n"
        problem = MODULE.mismatch(changelog, plist_bytes("3.1.1"))
        self.assertIn("3.1.2", problem)
        self.assertIn("3.1.1", problem)

    def test_missing_heading_fails(self):
        self.assertIsNotNone(MODULE.mismatch("# Changelog\n", plist_bytes("3.1.2")))

    def test_missing_plist_version_fails(self):
        changelog = "## [3.1.2] - 2026-12-07\n"
        self.assertIsNotNone(MODULE.mismatch(changelog, plistlib.dumps({})))


if __name__ == "__main__":
    unittest.main()
