#!/bin/sh
# Add the layered app icon to an assembled bundle: compile-app-icon.sh <App.app/Contents>
# actool ships with Xcode only. Without it the bundle keeps Hisingen.icns, which every macOS draws.
set -eu
contents=$1
source=Resources/Hisingen.icon
if ! xcrun --find actool >/dev/null 2>&1; then
	echo "note: actool not found; the app uses Hisingen.icns without the dark, clear and tinted styles" >&2
	exit 0
fi
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
if xcrun actool "$source" --compile "$work" --app-icon Hisingen --platform macosx \
	--minimum-deployment-target 15.0 --output-partial-info-plist "$work/partial.plist" >"$work/log" 2>&1 \
	&& [ -f "$work/Assets.car" ]; then
	# Only the catalog is taken: actool's own icns lacks the hand-tuned small sizes.
	cp "$work/Assets.car" "$contents/Resources/Assets.car"
	plutil -replace CFBundleIconName -string Hisingen "$contents/Info.plist"
else
	cat "$work/log" >&2
	echo "note: this Xcode could not compile $source; the app uses Hisingen.icns" >&2
fi
