#!/bin/sh
# Redraw the app icon: Resources/Hisingen.icns, and Resources/Hisingen.icon for the system's dark,
# clear and tinted styles. Run it after changing Scripts/app-icon.swift or the roofline, then run
# Windows/scripts/sync-shell-resources.py so the Windows icon follows.
set -eu
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cp Scripts/app-icon.swift "$work/main.swift"
xcrun swiftc -swift-version 6 -package-name hisingen -o "$work/render" \
	Sources/HisingenGlyphs/GlyphPen.swift Sources/HisingenGlyphs/Roofline.swift "$work/main.swift"
"$work/render" "$work/out"
iconutil -c icns "$work/out/Hisingen.iconset" -o Resources/Hisingen.icns
rm -rf Resources/Hisingen.icon
cp -R "$work/out/Hisingen.icon" Resources/Hisingen.icon
