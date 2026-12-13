#!/usr/bin/env python3
"""Fail when the prepared CHANGELOG version and Info.plist disagree.

Release preparation once bumped only CHANGELOG.md (the v3.1.2 prepare commit
touched no plist), leaving CFBundleShortVersionString at 3.1.1 under a 3.1.2
heading. Tag/plist validation then rejects a manual release dispatch while the
auto flow silently re-enters preparation, and no portable check noticed. The
rule here: the top dated CHANGELOG section and the bundle short version are
the same version, always.
"""
import pathlib
import plistlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CHANGELOG_RE = re.compile(r"^## \[([0-9]+\.[0-9]+\.[0-9]+)\] - \d{4}-\d{2}-\d{2}\s*$", re.MULTILINE)


def changelog_version(text: str):
    match = CHANGELOG_RE.search(text)
    return match.group(1) if match else None


def plist_version(data: bytes):
    value = plistlib.loads(data).get("CFBundleShortVersionString")
    return value if isinstance(value, str) and value else None


def mismatch(changelog_text: str, plist_data: bytes):
    changelog = changelog_version(changelog_text)
    plist = plist_version(plist_data)
    if changelog is None:
        return "CHANGELOG.md has no dated release heading"
    if plist is None:
        return "Resources/Info.plist has no CFBundleShortVersionString"
    if changelog != plist:
        return f"CHANGELOG.md prepares {changelog} but Info.plist is {plist}"
    return None


def main() -> int:
    changelog_text = (ROOT / "CHANGELOG.md").read_text()
    plist_data = (ROOT / "Resources" / "Info.plist").read_bytes()
    problem = mismatch(changelog_text, plist_data)
    if problem:
        print(f"release-version-mismatch: {problem}", file=sys.stderr)
        return 1
    print(f"release-version-ok: changelog and Info.plist both {changelog_version(changelog_text)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
