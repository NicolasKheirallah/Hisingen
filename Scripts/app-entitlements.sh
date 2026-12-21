#!/bin/sh
# Writes the entitlements the app is signed with.
#
#   app-entitlements.sh <app bundle> <output plist>
#
# Without PROVISIONING_PROFILE this is a copy of Resources/Hisingen.entitlements, and the app keeps
# its secrets in the login keychain. With one, the profile is embedded and the app may use the data
# protection keychain, where only code from this team with this bundle identifier can read them.
# `keychain-access-groups` is restricted: signed in without a profile that allows it, macOS refuses
# to launch the app. A profile that does not fit therefore stops the build here.
set -eu
app=${1:?Usage: app-entitlements.sh APP OUTPUT}
output=${2:?Usage: app-entitlements.sh APP OUTPUT}
cp Resources/Hisingen.entitlements "$output"
[ -n "${PROVISIONING_PROFILE:-}" ] || exit 0
fail() { echo "Provisioning profile: $1" >&2; exit 1; }
test -f "$PROVISIONING_PROFILE" || fail "not found: $PROVISIONING_PROFILE"

work=$(mktemp -d "${TMPDIR:-/tmp}/hisingen-profile.XXXXXX")
trap 'rm -rf "$work"' EXIT HUP INT TERM
security cms -D -i "$PROVISIONING_PROFILE" -o "$work/profile.plist" 2>/dev/null || fail "could not be decoded"
bundle_id=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$app/Contents/Info.plist")
python3 -I - "$work/profile.plist" "$bundle_id" "$output" <<'PY'
import datetime, fnmatch, plistlib, sys

profile_path, bundle_id, output = sys.argv[1:]
with open(profile_path, "rb") as handle:
    profile = plistlib.load(handle)
granted = profile.get("Entitlements", {})
team = (profile.get("TeamIdentifier") or [""])[0]
identifier = f"{team}.{bundle_id}"

def fail(message):
    raise SystemExit(f"Provisioning profile: {message}")

if not team:
    fail("names no team")
expires = profile.get("ExpirationDate")
now = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
if expires is None or expires <= now:
    fail("has expired")
allowed = granted.get("com.apple.application-identifier", "")
if not fnmatch.fnmatchcase(identifier, allowed):
    fail(f"is for {allowed or 'no app'}, not {identifier}")
groups = granted.get("keychain-access-groups") or []
if not any(fnmatch.fnmatchcase(identifier, group) for group in groups):
    fail(f"does not allow the keychain access group {identifier}")

with open(output, "rb") as handle:
    entitlements = plistlib.load(handle)
entitlements["com.apple.application-identifier"] = identifier
entitlements["com.apple.developer.team-identifier"] = team
entitlements["keychain-access-groups"] = [identifier]
with open(output, "wb") as handle:
    plistlib.dump(entitlements, handle)
PY
cp "$PROVISIONING_PROFILE" "$app/Contents/embedded.provisionprofile"
echo "Signing for the data protection keychain with an embedded provisioning profile"
